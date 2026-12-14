using System.Buffers.Binary;
using Concentus;
using Concentus.Structs;

namespace Dinlet.Core.Audio;

/// <summary>
/// OGG içindeki Opus kayıtları (WhatsApp ve Telegram sesli mesajları gibi). Windows bunları her bilgisayarda açamadığı için
/// ses Concentus ile çözülür; sayfaları okuma ve tam yere sarma burada yapılır. Opus'ta zaman hep 48000 Hz ile sayılır.
/// </summary>
internal sealed class OpusFileDecoder : IDecoder
{
    private const int Rate = 48000, MaxPacketFrames = 5760, MaxPacketBytes = 1 << 20;
    private const int PreRoll = 3840;   // sarınca çözücünün oturması için önceden çözülen 80 ms
    private const int PageHeader = 27;

    private readonly Stream _file;
    private readonly IOpusDecoder? _single;
    private readonly IOpusMultiStreamDecoder? _multi;
    private readonly uint _serial;
    private readonly float _gain;
    private readonly long _audioOffset;     // ses sayfalarının dosyada başladığı yer
    private readonly long _origin;          // ilk ses paketinin sayaçtaki yeri; başındaki birkaç ms duyurulmaz
    private readonly long _firstFrame;      // kaydın duyulan ilk karesinin sayfa sayacındaki değeri
    private readonly long _lastFrame;

    private readonly Queue<byte[]> _packets = new();
    private readonly MemoryStream _partial = new();
    private readonly float[] _pcm;
    private int _pcmStart, _pcmEnd;         // _pcm içinde henüz verilmemiş kareler
    private long _frame;                    // çözülecek sıradaki karenin sayaç değeri
    private long _skipUntil;                // bundan önceki kareler çözülür ama duyurulmaz
    private long _offset;                   // sıradaki sayfanın dosyadaki yeri

    private readonly record struct Page(long Offset, long Next, byte Flags, long Granule, uint Serial, byte[] Lacing, byte[] Data)
    {
        public bool Continued => (Flags & 1) != 0;
    }

    /// <summary>Dosyanın ilk paketine bakarak OGG içinde Opus mu olduğunu söyler.</summary>
    public static bool IsOpus(string path)
    {
        Span<byte> start = stackalloc byte[512];
        using FileStream file = File.OpenRead(path);
        int read = file.ReadAtLeast(start, start.Length, false);
        return start[..read].StartsWith("OggS"u8) && start[..read].IndexOf("OpusHead"u8) is > 0 and < 300;
    }

    // Bilgisayarda rastgele bulunan bir opus.dll yüklenmesin; çözücü Dinlet'in içindekidir.
    static OpusFileDecoder() => OpusCodecFactory.AttemptToUseNativeLibrary = false;

    public OpusFileDecoder(string path)
    {
        _file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        try
        {
            Page first = ReadPage(0) ?? throw new InvalidDataException("OGG sayfası yok");
            _serial = first.Serial;
            byte[] head = first.Data;
            if (head.Length < 19 || !head.AsSpan().StartsWith("OpusHead"u8)) throw new InvalidDataException("Opus başlığı yok");
            Channels = head[9];
            int preSkip = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(10));
            _gain = (float)Math.Pow(10, BinaryPrimitives.ReadInt16LittleEndian(head.AsSpan(16)) / 256.0 / 20);
            if (head[18] == 0)
            {
                if (Channels is not (1 or 2)) throw new InvalidDataException("Kanal sayısı geçersiz");
                _single = OpusCodecFactory.CreateDecoder(Rate, Channels);
            }
            else
            {
                if (Channels is < 1 or > 8 || head.Length < 21 + Channels) throw new InvalidDataException("Kanal düzeni geçersiz");
                _multi = OpusCodecFactory.CreateMultiStreamDecoder(Rate, Channels, head[19], head[20], head.AsSpan(21, Channels).ToArray());
            }
            _pcm = new float[MaxPacketFrames * Channels];

            // İkinci paket etiketlerdir; kapak resmi yüzünden birçok sayfa sürebilir.
            _offset = first.Next;
            while (_packets.Count == 0) if (!LoadPage()) throw new InvalidDataException("Ses verisi yok");
            _packets.Clear();
            _partial.SetLength(0);
            _audioOffset = _offset;

            // Canlı yayından kesilmiş kayıtlarda sayaç sıfırdan başlamaz.
            Page audio = NextPage(_audioOffset, _file.Length) ?? throw new InvalidDataException("Ses verisi yok");
            while (_packets.Count == 0) if (!LoadPage()) throw new InvalidDataException("Ses verisi yok");
            long frames = _packets.Sum(p => (long)Math.Max(0, OpusPacketInfo.GetNumSamples(p, Rate)));
            _origin = audio.Granule > frames ? audio.Granule - frames : 0;
            _firstFrame = _origin + preSkip;
            _lastFrame = FindLastGranule();
            if (_lastFrame <= _firstFrame) throw new InvalidDataException("Parça boş");
            Restart();
        }
        catch { _file.Dispose(); throw; }
    }

    public int SampleRate => Rate;
    public int Channels { get; }
    public TimeSpan Duration => ToTime(_lastFrame - _firstFrame);
    public TimeSpan Position => ToTime(Math.Max(0, Math.Max(_skipUntil, _frame - (_pcmEnd - _pcmStart)) - _firstFrame));

    private static TimeSpan ToTime(long frames) => TimeSpan.FromSeconds((double)frames / Rate);

    private void Restart()
    {
        _packets.Clear();
        _partial.SetLength(0);
        _offset = _audioOffset;
        _frame = _origin;
        _skipUntil = _firstFrame;
        ResetDecoder();
    }

    private void ResetDecoder()
    {
        _pcmStart = _pcmEnd = 0;
        _single?.ResetState();
        _multi?.ResetState();
    }

    public int Read(Span<float> buffer)
    {
        int written = 0;
        while (written + Channels <= buffer.Length)
        {
            if (_pcmStart == _pcmEnd && !DecodePacket()) break;
            int frames = Math.Min((buffer.Length - written) / Channels, _pcmEnd - _pcmStart);
            Span<float> source = _pcm.AsSpan(_pcmStart * Channels, frames * Channels), target = buffer.Slice(written, source.Length);
            if (_gain == 1) source.CopyTo(target);
            else for (int i = 0; i < source.Length; i++) target[i] = source[i] * _gain;
            _pcmStart += frames;
            written += source.Length;
        }
        return written;
    }

    /// <summary>Duyulacak en az bir kare bulunana kadar paket çözer.</summary>
    private bool DecodePacket()
    {
        while (_frame < _lastFrame)
        {
            while (_packets.Count == 0) if (!LoadPage()) return false;
            byte[] packet = _packets.Dequeue();
            int frames;
            try
            {
                frames = _single?.Decode(packet, _pcm, MaxPacketFrames, false)
                    ?? _multi!.DecodeMultistream(packet, _pcm, MaxPacketFrames, false);
            }
            catch (OpusException)
            {
                // Bozuk tek bir paket kaydı bitirmesin: süresi kadar sessizlik ver.
                frames = Math.Clamp(packet.Length == 0 ? 0 : OpusPacketInfo.GetNumSamples(packet, Rate), 0, MaxPacketFrames);
                Array.Clear(_pcm);
            }
            long start = _frame;
            _frame += frames;
            _pcmStart = (int)Math.Clamp(_skipUntil - start, 0, frames);
            _pcmEnd = frames - (int)Math.Clamp(_frame - _lastFrame, 0, frames);
            if (_pcmStart < _pcmEnd) { _skipUntil = 0; return true; }
            _pcmStart = _pcmEnd = 0;
        }
        return false;
    }

    public void Seek(TimeSpan position)
    {
        long target = _firstFrame + Math.Clamp((long)(position.TotalSeconds * Rate), 0, _lastFrame - _firstFrame);
        long wanted = target - PreRoll;

        // Sayacı istenen yerden önce biten son sayfayı ikiye bölerek ara.
        long low = _audioOffset, high = _file.Length;
        Page? best = null;
        while (low < high)
        {
            long middle = low + (high - low) / 2;
            Page? page = NextPage(middle, high);
            if (page is not { } p || p.Granule > wanted) { high = middle; continue; }
            best = p;
            low = p.Next;
        }

        if (best is { } found)
        {
            _packets.Clear();
            _partial.SetLength(0);
            _offset = found.Offset;
            LoadPage();             // sonraki sayfaya taşan yarım paket burada başlar
            _packets.Clear();
            _frame = found.Granule;
            ResetDecoder();
        }
        else Restart();
        _skipUntil = target;
    }

    public void Dispose()
    {
        _file.Dispose();
        _single?.Dispose();
        _multi?.Dispose();
    }

    // ---- OGG sayfaları ----

    /// <summary>Sıradaki sayfanın paketlerini kuyruğa koyar; sayfaya sığmayan paketin başını saklar.</summary>
    private bool LoadPage()
    {
        if (ReadPageFrom(_offset, _file.Length) is not { } page) return false;
        _offset = page.Next;
        int at = 0;
        bool dropFirst = page.Continued && _partial.Length == 0;    // başı bizde olmayan paket
        if (!page.Continued) _partial.SetLength(0);
        foreach (byte size in page.Lacing)
        {
            if (_partial.Length < MaxPacketBytes) _partial.Write(page.Data, at, size);
            at += size;
            if (size == 255) continue;
            if (!dropFirst) _packets.Enqueue(_partial.ToArray());
            dropFirst = false;
            _partial.SetLength(0);
        }
        return true;
    }

    /// <summary>Verilen yerden sonra, içinde biten paket olan ilk sayfa.</summary>
    private Page? NextPage(long from, long limit)
    {
        while (ReadPageFrom(from, limit) is { } page)
        {
            if (page.Granule >= 0) return page;
            from = page.Next;
        }
        return null;
    }

    /// <summary>Verilen yerden başlayarak bu kayda ait ilk sayfayı bulur; aradaki bozuk baytları atlar.</summary>
    private Page? ReadPageFrom(long from, long limit)
    {
        var block = new byte[1 << 14];
        while (from < limit)
        {
            _file.Position = from;
            int read = _file.ReadAtLeast(block, block.Length, false);
            if (read < PageHeader) return null;
            int at = block.AsSpan(0, read).IndexOf("OggS"u8);
            if (at < 0) { from += read - 3; continue; }
            if (from + at >= limit) return null;
            if (ReadPage(from + at) is { } page && page.Serial == _serial) return page;
            from += at + 4;
        }
        return null;
    }

    private Page? ReadPage(long offset)
    {
        Span<byte> header = stackalloc byte[PageHeader];
        _file.Position = offset;
        if (_file.ReadAtLeast(header, PageHeader, false) < PageHeader || !header.StartsWith("OggS"u8) || header[4] != 0) return null;
        var lacing = new byte[header[26]];
        if (_file.ReadAtLeast(lacing, lacing.Length, false) < lacing.Length) return null;
        var data = new byte[lacing.Sum(b => b)];
        if (_file.ReadAtLeast(data, data.Length, false) < data.Length) return null;
        return new Page(offset, offset + PageHeader + lacing.Length + data.Length, header[5],
            BinaryPrimitives.ReadInt64LittleEndian(header[6..]), BinaryPrimitives.ReadUInt32LittleEndian(header[14..]), lacing, data);
    }

    private long FindLastGranule()
    {
        // Sondan geriye giderek büyüyen bir parçada son sayfayı ara.
        for (long size = 1 << 16; ; size *= 4)
        {
            long from = Math.Max(_audioOffset, _file.Length - size), last = -1;
            for (long at = from; NextPage(at, _file.Length) is { } page; at = page.Next) last = page.Granule;
            if (last >= 0 || from == _audioOffset) return last;
        }
    }
}
