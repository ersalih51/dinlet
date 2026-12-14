using System.Buffers.Binary;

namespace Dinlet.Core.Audio;

/// <summary>
/// Yayından gelen baytları tam MP3 ve AAC karelerine ayırır. Kare, sesin tek başına anlamlı en küçük parçasıdır;
/// kayda yalnızca tam kareler yazılınca dosyanın başı, sonu ve kopmalardan sonraki yeri temiz olur.
/// </summary>
internal sealed class AudioFrames
{
    /// <param name="Key">Biçimi anlatan üst bilgi; bir kayıttaki bütün karelerde aynı olmalıdır.</param>
    internal readonly record struct Header(int Length, int Samples, int SampleRate, bool IsAac, int Key);

    private static readonly int[] AacRates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];
    private static readonly int[] Mp3Rates = [44100, 48000, 32000];
    private static readonly int[] Bits1 = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320],
        Bits2 = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];

    private byte[] _data = [];
    private bool _inStep;       // karelerin yeri bulundu; art arda geliyorlar

    /// <summary>Ses karesi sayılamayıp atlanan bayt sayısı.</summary>
    public long Wasted { get; private set; }

    public static Header? Read(ReadOnlySpan<byte> d)
    {
        if (d.Length < 7 || d[0] != 0xff || (d[1] & 0xe0) != 0xe0) return null;
        if ((d[1] & 0xf6) == 0xf0)
        {
            int rate = d[2] >> 2 & 15, size = (d[3] & 3) << 11 | d[4] << 3 | d[5] >> 5;
            return rate >= AacRates.Length || size <= 9 ? null
                : new(size, 1024 * ((d[6] & 3) + 1), AacRates[rate], true, (d[1] & 8) << 13 | (d[2] & 0xfd) << 8 | d[3] & 0xc0);
        }
        int version = d[1] >> 3 & 3, bits = d[2] >> 4, rateIndex = d[2] >> 2 & 3;
        if ((d[1] >> 1 & 3) != 1 || version == 1 || bits is 0 or 15 || rateIndex == 3) return null; // yalnızca Layer 3
        int sampleRate = Mp3Rates[rateIndex] >> (version == 3 ? 0 : version == 2 ? 1 : 2);
        int samples = version == 3 ? 1152 : 576;
        bool mono = d[3] >> 6 == 3;
        return new(samples / 8 * 1000 * (version == 3 ? Bits1 : Bits2)[bits] / sampleRate + (d[2] >> 1 & 1), samples, sampleRate, false,
            version << 8 | rateIndex << 4 | (mono ? 1 : 0));
    }

    /// <summary>Yeni baytları ekler, tamamlanan kareleri verir. Yarım kalan kare sonraki çağrıyı bekler.</summary>
    public List<(Header Header, ReadOnlyMemory<byte> Data)> Push(ReadOnlySpan<byte> bytes)
    {
        byte[] data = [.. _data, .. bytes];
        var found = new List<(Header, ReadOnlyMemory<byte>)>();
        int at = 0;
        while (at + 7 <= data.Length)
        {
            if (Read(data.AsSpan(at)) is not { } h) { _inStep = false; at++; Wasted++; continue; }
            if (!_inStep)
            {
                // Rastlantısal bir bayt dizisini kare sanmamak için art arda üç tutarlı kare aranır.
                int second = at + h.Length;
                if (second + 7 > data.Length) break;
                if (Read(data.AsSpan(second)) is not { } h2 || h2.Key != h.Key || h2.IsAac != h.IsAac) { at++; Wasted++; continue; }
                int third = second + h2.Length;
                if (third + 7 > data.Length) break;
                if (Read(data.AsSpan(third)) is not { } h3 || h3.Key != h.Key || h3.IsAac != h.IsAac) { at++; Wasted++; continue; }
                _inStep = true;
            }
            if (at + h.Length > data.Length) break;
            found.Add((h, data.AsMemory(at, h.Length)));
            at += h.Length;
        }
        _data = data[at..];
        return found;
    }

    /// <summary>Bağlantı koptu: yarım kalan kare atılır, akış yeniden bulunur.</summary>
    public void Reset() => (_data, _inStep) = ([], false);
}

/// <summary>
/// Yalın AAC dosyasını M4A kabına koyar; ses karelerine dokunmaz. Yalın AAC'de içindekiler tablosu olmadığı için
/// uzun kayıtlarda süre ve sarma yaklaşık kalırdı, M4A'da tam doğrudur.
/// </summary>
internal static class M4aFile
{
    private const int PerChunk = 43; // yaklaşık bir saniye

    public static void FromAac(string source, string target)
    {
        using FileStream input = new(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        using FileStream output = new(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
        var sizes = new List<uint>();
        var chunks = new List<uint>();
        uint rate = 0;
        byte[] config = [];
        var head = new byte[7];

        output.Write(Box("ftyp", [.. "M4A "u8, 0, 0, 2, 0, .. "M4A mp42isom"u8]));
        long mdat = output.Position;
        output.Write([0, 0, 0, 0, .. "mdat"u8]);
        while (input.ReadAtLeast(head, 7, false) == 7)
        {
            if (AudioFrames.Read(head) is not { IsAac: true, Samples: 1024 } h) throw new InvalidDataException("AAC karesi bozuk");
            if (sizes.Count == 0)
            {
                rate = (uint)h.SampleRate;
                int type = (head[2] >> 6) + 1, rateIndex = head[2] >> 2 & 15, channels = (head[2] & 1) << 2 | head[3] >> 6;
                config = [(byte)(type << 3 | rateIndex >> 1), (byte)((rateIndex & 1) << 7 | channels << 3)];
            }
            int skip = (head[1] & 1) == 0 ? 2 : 0; // isteğe bağlı sağlama toplamı
            input.Seek(skip, SeekOrigin.Current);
            var body = new byte[h.Length - 7 - skip];
            if (input.ReadAtLeast(body, body.Length, false) < body.Length) break;
            if (sizes.Count % PerChunk == 0) chunks.Add(checked((uint)output.Position));
            output.Write(body);
            sizes.Add((uint)body.Length);
        }
        if (sizes.Count == 0) throw new InvalidDataException("Kayıt boş");
        long end = output.Position;
        output.Write(Contents(sizes, chunks, rate, config));
        output.Position = mdat;
        output.Write(U32(checked((uint)(end - mdat))));
    }

    /// <summary>İçindekiler bölümü: biçim, süre ve her karenin yeri.</summary>
    private static byte[] Contents(List<uint> sizes, List<uint> chunks, uint rate, byte[] config)
    {
        byte[] zero = U32(0);
        uint count = (uint)sizes.Count, duration = checked(count * 1024), full = count / PerChunk, rest = count % PerChunk;
        byte[] matrix = [.. U32(0x10000), .. zero, .. zero, .. zero, .. U32(0x10000), .. zero, .. zero, .. zero, .. U32(0x40000000)];

        byte[] decoder = Descriptor(4, [0x40, 0x15, 0, 0, 0, .. zero, .. zero, .. Descriptor(5, config)]);
        byte[] esds = Box("esds", [.. zero, .. Descriptor(3, [0, 0, 0, .. decoder, .. Descriptor(6, [2])])]);
        byte[] entry = Box("mp4a", [0, 0, 0, 0, 0, 0, 0, 1, .. new byte[8], 0, (byte)Math.Max(1, config[1] >> 3 & 15), 0, 16, .. zero, .. U32(rate << 16), .. esds]);
        byte[] runs = full > 0 && rest > 0
            ? [.. U32(2), .. U32(1), .. U32(PerChunk), .. U32(1), .. U32(full + 1), .. U32(rest), .. U32(1)]
            : [.. U32(1), .. U32(1), .. U32(full > 0 ? PerChunk : rest), .. U32(1)];
        byte[] table = Box("stbl", [
            .. Box("stsd", [.. zero, .. U32(1), .. entry]),
            .. Box("stts", [.. zero, .. U32(1), .. U32(count), .. U32(1024)]),
            .. Box("stsc", [.. zero, .. runs]),
            .. Box("stsz", [.. zero, .. zero, .. U32(count), .. Numbers(sizes)]),
            .. Box("stco", [.. zero, .. U32((uint)chunks.Count), .. Numbers(chunks)])]);
        byte[] dataInfo = Box("dinf", Box("dref", [.. zero, .. U32(1), .. Box("url ", [0, 0, 0, 1])]));
        byte[] media = Box("mdia", [
            .. Box("mdhd", [.. zero, .. zero, .. zero, .. U32(rate), .. U32(duration), 0x55, 0xc4, 0, 0]),
            .. Box("hdlr", [.. zero, .. zero, .. "soun"u8, .. new byte[12], 0]),
            .. Box("minf", [.. Box("smhd", new byte[8]), .. dataInfo, .. table])]);
        byte[] track = Box("trak", [
            .. Box("tkhd", [0, 0, 0, 7, .. zero, .. zero, .. U32(1), .. zero, .. U32(duration), .. new byte[12], 1, 0, 0, 0, .. matrix, .. zero, .. zero]),
            .. media]);
        return Box("moov", [
            .. Box("mvhd", [.. zero, .. zero, .. zero, .. U32(rate), .. U32(duration), .. U32(0x10000), 1, 0, .. new byte[10], .. matrix, .. new byte[24], .. U32(2)]),
            .. track]);
    }

    private static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Box(string name, byte[] body) => [.. U32((uint)body.Length + 8), .. System.Text.Encoding.ASCII.GetBytes(name), .. body];
    private static byte[] Descriptor(byte tag, byte[] body) => [tag, (byte)body.Length, .. body];

    private static byte[] Numbers(List<uint> values)
    {
        var bytes = new byte[values.Count * 4];
        for (int i = 0; i < values.Count; i++) BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(i * 4), values[i]);
        return bytes;
    }
}
