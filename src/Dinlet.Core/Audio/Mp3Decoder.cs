using System.Runtime.InteropServices;
using NAudio.Dmo;
using NAudio.Wave;

namespace Dinlet.Core.Audio;

/// <summary>
/// MP3 okuyucu. Sesi Windows'un kendi MP3 çözücüsü çözer; burada yalnızca dosyadaki karelerin yeri sayılır.
/// Windows'un hazır dosya okuyucusu, değişken bit hızlı MP3'lerde süreyi ve sarılan yeri tahmin ediyor ve dakikalarca
/// yanılabiliyor. Kareler sayılınca süre, sarma ve yer imleri tam doğru olur.
/// Sayım arka planda sürer, çalma onu beklemeden başlar.
/// </summary>
internal sealed class Mp3Decoder : IDecoder
{
    // MP3 kareleri öncekilerden veri ödünç alır; sarınca birkaç kare önceden çözmeye başlamak gerekir.
    private const int WarmUpFrames = 10;

    private readonly string _path;
    private readonly FileStream _file;
    private readonly List<long> _frames = [];       // kilit: _frames
    private readonly CancellationTokenSource _cancel = new();
    private readonly Task _scan;
    private readonly DmoMp3FrameDecompressor _decompressor;
    private readonly byte[] _pcm = new byte[1152 * 2 * 2 * 4];
    private readonly int _samplesPerFrame;
    private readonly long _firstFrame;
    private readonly long _estimatedFrames;
    private bool _scanned;                          // kilit: _frames
    private int _pcmOffset, _pcmCount;
    private int _nextFrame;
    private long _position;                         // kanal başına örnek
    private long _skip;                             // sarmadan sonra atılacak örnek (kanal başına)

    public Mp3Decoder(string path)
    {
        _path = path;
        _file = Open();
        try
        {
            Mp3Frame first = FindFirstFrame(_file) ?? throw new InvalidDataException("MP3 karesi yok");
            SampleRate = first.SampleRate;
            Channels = first.ChannelMode == ChannelMode.Mono ? 1 : 2;
            _samplesPerFrame = first.SampleCount;
            _firstFrame = first.FileOffset;
            XingHeader? xing = XingHeader.LoadXingHeader(first);
            if (xing is not null) _firstFrame += first.FrameLength; // bilgi karesidir, ses içermez
            _estimatedFrames = xing is { Frames: > 0 } ? xing.Frames : (_file.Length - _firstFrame) / first.FrameLength;
            _decompressor = new DmoMp3FrameDecompressor(
                new Mp3WaveFormat(SampleRate, Channels, first.FrameLength, first.BitRate));
        }
        catch { _file.Dispose(); throw; }
        _scan = Task.Factory.StartNew(Scan, TaskCreationOptions.LongRunning);
    }

    public int SampleRate { get; }
    public int Channels { get; }
    public TimeSpan Position => ToTime(_position);

    public TimeSpan Duration
    {
        get { lock (_frames) return ToTime((_scanned ? _frames.Count : Math.Max(_estimatedFrames, _frames.Count)) * _samplesPerFrame); }
    }

    public void WaitForExactDuration() => _scan.Wait();

    private TimeSpan ToTime(long samples) => TimeSpan.FromSeconds((double)samples / SampleRate);

    public void Seek(TimeSpan position)
    {
        long sample = Math.Max(0, (long)(position.TotalSeconds * SampleRate));
        int frame = (int)(sample / _samplesPerFrame);
        if (!WaitForFrame(frame)) // dosya sanılandan kısaymış: son kareye git
        {
            lock (_frames) frame = Math.Max(0, _frames.Count - 1);
            sample = Math.Min(sample, (long)frame * _samplesPerFrame);
        }
        _nextFrame = Math.Max(0, frame - WarmUpFrames);
        _skip = sample - (long)_nextFrame * _samplesPerFrame;
        _position = sample;
        _pcmCount = 0;
        _decompressor.Reset();
    }

    public int Read(Span<float> buffer)
    {
        int done = 0;
        while (done < buffer.Length)
        {
            if (_pcmCount == 0 && !DecodeNext()) break;
            ReadOnlySpan<short> pcm = MemoryMarshal.Cast<byte, short>(_pcm.AsSpan(_pcmOffset, _pcmCount));
            if (_skip > 0)
            {
                int drop = (int)Math.Min(_skip, pcm.Length / Channels);
                _skip -= drop;
                _pcmOffset += drop * Channels * 2;
                _pcmCount -= drop * Channels * 2;
                continue;
            }
            int n = Math.Min(pcm.Length, buffer.Length - done);
            for (int i = 0; i < n; i++) buffer[done + i] = pcm[i] / 32768f;
            done += n;
            _pcmOffset += n * 2;
            _pcmCount -= n * 2;
            _position += n / Channels;
        }
        return done;
    }

    /// <summary>Bir kareyi çözer. Bozuk kareler atlanır; kısa bir bozukluk kaydı yarıda kesmez.</summary>
    private bool DecodeNext()
    {
        while (WaitForFrame(_nextFrame))
        {
            lock (_frames) _file.Position = _frames[_nextFrame];
            _nextFrame++;
            try
            {
                Mp3Frame? frame = Mp3Frame.LoadFromStream(_file, true);
                if (frame is null) continue;
                _pcmOffset = 0;
                _pcmCount = _decompressor.DecompressFrame(frame, _pcm.AsSpan());
                if (_pcmCount > 0) return true;
            }
            catch (IOException) { throw; }
            catch (Exception) { _decompressor.Reset(); }
        }
        return false;
    }

    private bool WaitForFrame(int index)
    {
        lock (_frames)
        {
            while (index >= _frames.Count && !_scanned) Monitor.Wait(_frames);
            return index < _frames.Count;
        }
    }

    /// <summary>Bütün karelerin dosyadaki yerini çıkarır.</summary>
    private void Scan()
    {
        var found = new List<long>(512);
        try
        {
            using FileStream file = Open();
            file.Position = _firstFrame;
            while (!_cancel.IsCancellationRequested && Mp3Frame.LoadFromStream(file, false) is { } f)
            {
                if (!Matches(f)) continue;
                found.Add(f.FileOffset);
                if (found.Count == 512) Publish(false);
            }
        }
        catch (Exception) { /* dosyanın okunabilen kısmı çalınır */ }
        Publish(true);

        void Publish(bool last)
        {
            lock (_frames)
            {
                _frames.AddRange(found);
                _scanned = last;
                Monitor.PulseAll(_frames);
            }
            found.Clear();
        }
    }

    private bool Matches(Mp3Frame f) => f.MpegLayer == MpegLayer.Layer3 && f.SampleRate == SampleRate
        && (f.ChannelMode == ChannelMode.Mono ? 1 : 2) == Channels;

    /// <summary>Etiketleri atlar; rastlantısal veriyi ses sanmamak için art arda üç tutarlı kare arar.</summary>
    private static Mp3Frame? FindFirstFrame(FileStream file)
    {
        long position = 0;
        Span<byte> h = stackalloc byte[10];
        while (true)
        {
            file.Position = position;
            if (file.ReadAtLeast(h, 10, false) < 10 || h[0] != 'I' || h[1] != 'D' || h[2] != '3') break;
            position += 10 + ((h[6] & 127) << 21 | (h[7] & 127) << 14 | (h[8] & 127) << 7 | h[9] & 127);
            if ((h[5] & 0x10) != 0) position += 10;
        }

        for (int attempt = 0; attempt < 2000; attempt++)
        {
            file.Position = position;
            if (Mp3Frame.LoadFromStream(file, true) is not { } first) return null;
            bool ok = first.MpegLayer == MpegLayer.Layer3;
            Mp3Frame previous = first;
            for (int i = 0; ok && i < 2; i++)
            {
                Mp3Frame? next = Mp3Frame.LoadFromStream(file, false);
                ok = next is not null && next.SampleRate == first.SampleRate && next.MpegLayer == first.MpegLayer
                    && next.FileOffset == previous.FileOffset + previous.FrameLength;
                if (ok) previous = next!;
            }
            if (ok) return first;
            position = first.FileOffset + 1;
        }
        return null;
    }

    private FileStream Open() => new(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16);

    public void Dispose()
    {
        _cancel.Cancel();
        _decompressor.Dispose();
        _file.Dispose();
    }
}
