using System.Globalization;
using System.Security.Cryptography;

namespace Dinlet.Core.Audio;

/// <summary>
/// Parçalı internet yayınının (HLS) ağ tarafı: liste dosyasını izler, birkaç saniyelik parçaları sırayla indirir ve
/// içlerindeki AAC sesini olduğu gibi verir. Hem çalma hem kayıt bunu kullanır. Çağrılar ağda bekleyebilir.
/// </summary>
internal sealed class HlsSource : IDisposable
{
    private const int MaxSegment = 32 * 1024 * 1024;

    internal sealed record Segment(long Number, Uri Address, double Seconds, Uri? Key, byte[]? Iv, string? Title);
    private sealed record MediaList(List<Segment> Segments, bool Finished, double Target);

    /// <param name="Continuous">Önceki parçanın hemen devamı mı; arada atlanan varsa değildir.</param>
    internal sealed record Part(byte[] Aac, Segment Segment, bool Continuous);

    private readonly CancellationTokenSource _stop;
    private readonly Uri _address;
    private MediaList _list;
    private long _last = -2;                // son verilen parça
    private (Uri Address, byte[] Value)? _key;

    private HlsSource(Uri address, MediaList list, CancellationToken lifetime)
    {
        _address = address;
        _list = list;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        // Canlı yayında sondan üç parça geriden başlanır; hem gecikme az olur hem tampon dolar.
        NextNumber = list.Finished ? list.Segments[0].Number : list.Segments[Math.Max(0, list.Segments.Count - 3)].Number;
    }

    /// <summary>Sırada indirilecek parça.</summary>
    public long NextNumber { get; set; }
    public bool Finished => _list.Finished;
    public IReadOnlyList<Segment> Segments => _list.Segments;

    /// <param name="stop">Yalnızca açılışı keser.</param>
    /// <param name="lifetime">Açıldıktan sonraki indirmeleri keser.</param>
    public static async Task<HlsSource> OpenAsync(Uri address, string text, CancellationToken stop, CancellationToken lifetime = default)
    {
        if (text.Contains("#EXT-X-STREAM-INF"))
        {
            address = PickVariant(text, address) ?? throw new AudioOpenException("Yayında ses bulunamadı");
            text = PlaylistFile.Decode(await Download(address, stop));
        }
        MediaList list = Parse(text, address);
        if (list.Segments.Count == 0) throw new AudioOpenException("Yayın şu anda ses göndermiyor");
        return new HlsSource(address, list, lifetime);
    }

    public static async Task<byte[]> Download(Uri address, CancellationToken stop)
    {
        try { return await Links.DownloadAsync(address, MaxSegment, stop); }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new IOException("Sunucu yanıt vermiyor"); }
        catch (HttpRequestException e) { throw new IOException("Yayın parçası alınamadı", e); }
    }

    /// <summary>Yeniden bağlanınca, hâlâ listedeyse kalınan parçadan sürdürür.</summary>
    public void ContinueFrom(long number)
    {
        if (number >= _list.Segments[0].Number && number <= _list.Segments[^1].Number + 1) NextNumber = number;
    }

    /// <summary>Sıradaki parça. Canlı yayında yeni parça çıkana kadar bekler; yayın bittiyse null.</summary>
    public Part? Next()
    {
        int failures = 0;
        while (true)
        {
            _stop.Token.ThrowIfCancellationRequested();
            Segment? segment = _list.Segments.FirstOrDefault(s => s.Number >= NextNumber);
            if (segment is null || !_list.Finished && segment.Number > NextNumber && _list.Segments[0].Number > NextNumber + 1000)
            {
                if (_list.Finished) return null;
                // Yayın yeniden başladıysa numaralar geriye dönebilir.
                if (_list.Segments.Count > 0 && _list.Segments[^1].Number < NextNumber - 1) { NextNumber = _list.Segments[0].Number; continue; }
                _stop.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(Math.Clamp(_list.Target / 2, 0.5, 5)));
                try { _list = Parse(PlaylistFile.Decode(Run(Download(_address, _stop.Token))), _address); failures = 0; }
                catch (IOException) when (++failures < 6) { }
                continue;
            }

            try
            {
                byte[] aac = MpegStream.ExtractAac(Decrypt(Run(Download(segment.Address, _stop.Token)), segment));
                bool continuous = segment.Number == _last + 1;
                _last = segment.Number;
                NextNumber = segment.Number + 1;
                return new Part(aac, segment, continuous);
            }
            catch (IOException) when (!_list.Finished && ++failures < 4) { NextNumber = segment.Number + 1; }
        }
    }

    private static T Run<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private byte[] Decrypt(byte[] data, Segment segment)
    {
        if (segment.Key is not { } address) return data;
        if (_key?.Address != address) _key = (address, Run(Download(address, _stop.Token)));
        using var aes = Aes.Create();
        aes.Key = _key.Value.Value;
        var iv = segment.Iv;
        if (iv is null)
        {
            iv = new byte[16];
            System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(iv.AsSpan(8), segment.Number);
        }
        return aes.DecryptCbc(data, iv);
    }

    /// <summary>Ağda bekleyen okumayı da keser.</summary>
    public void Dispose() => _stop.Cancel();

    // ---- Liste dosyası ----

    /// <summary>Yalnızca ses içeren en iyi seçenek; hepsi görüntülüyse ayrı ses izi, o da yoksa en küçük yayın.</summary>
    private static Uri? PickVariant(string text, Uri source)
    {
        var variants = new List<(long Bandwidth, bool AudioOnly, Uri Address)>();
        Uri? audioTrack = null;
        string? info = null;
        foreach (string line in Lines(text))
        {
            if (line.StartsWith("#EXT-X-MEDIA:") && Attribute(line, "TYPE") == "AUDIO" && Attribute(line, "URI") is { } track)
            {
                if ((audioTrack is null || Attribute(line, "DEFAULT") == "YES") && Resolve(source, track) is { } t) audioTrack = t;
            }
            else if (line.StartsWith("#EXT-X-STREAM-INF:")) info = line;
            else if (line[0] != '#' && info is not null)
            {
                string codecs = Attribute(info, "CODECS") ?? "";
                bool video = Attribute(info, "RESOLUTION") is not null || codecs.Split(',').Any(c => c.Trim().Length > 0 && !c.Trim().StartsWith("mp4a"));
                _ = long.TryParse(Attribute(info, "BANDWIDTH"), out long bandwidth);
                if (Resolve(source, line) is { } address) variants.Add((bandwidth, !video, address));
                info = null;
            }
        }
        if (variants.Any(v => v.AudioOnly)) return variants.Where(v => v.AudioOnly).MaxBy(v => v.Bandwidth).Address;
        return audioTrack ?? (variants.Count > 0 ? variants.MinBy(v => v.Bandwidth).Address : null);
    }

    private static MediaList Parse(string text, Uri source)
    {
        var segments = new List<Segment>();
        long number = 0;
        double seconds = 0, target = 6;
        bool finished = false;
        Uri? key = null;
        byte[]? iv = null;
        string? title = null;
        foreach (string line in Lines(text))
        {
            if (line.StartsWith("#EXT-X-MEDIA-SEQUENCE:")) _ = long.TryParse(line[22..], out number);
            else if (line.StartsWith("#EXT-X-TARGETDURATION:")) _ = double.TryParse(line[22..], CultureInfo.InvariantCulture, out target);
            else if (line.StartsWith("#EXTINF:"))
            {
                string[] parts = line[8..].Split(',', 2);
                _ = double.TryParse(parts[0], CultureInfo.InvariantCulture, out seconds);
                title = parts.Length > 1 ? SongTitle(parts[1]) : null;
            }
            else if (line.StartsWith("#EXT-X-ENDLIST")) finished = true;
            else if (line.StartsWith("#EXT-X-MAP")) throw new AudioOpenException("Yayının ses biçimi desteklenmiyor");
            else if (line.StartsWith("#EXT-X-KEY:"))
            {
                string method = Attribute(line, "METHOD") ?? "NONE";
                if (method is not ("NONE" or "AES-128")) throw new AudioOpenException("Yayın şifreli, çalınamıyor");
                key = method == "NONE" ? null : Resolve(source, Attribute(line, "URI") ?? "");
                iv = Attribute(line, "IV") is { Length: 34 } hex ? Convert.FromHexString(hex[2..]) : null;
            }
            else if (line[0] != '#' && Resolve(source, line) is { } address)
                segments.Add(new Segment(number++, address, double.IsFinite(seconds) ? Math.Clamp(seconds, 0, 3600) : 0, key, iv, title));
        }
        return new MediaList(segments, finished, double.IsFinite(target) ? Math.Clamp(target, 1, 30) : 6);
    }

    /// <summary>Parça satırındaki şarkı adı. Kimi yayınlar düz yazar, kimileri title="..." artist="..." biçiminde.</summary>
    private static string? SongTitle(string text)
    {
        if (text.Contains("title=\"", StringComparison.OrdinalIgnoreCase))
            return new Tags(TagReader.CleanText(Quoted("artist")), TagReader.CleanText(Quoted("title")), null).DisplayName;
        return text.Trim().Equals("no desc", StringComparison.OrdinalIgnoreCase) ? null : TagReader.CleanText(text);

        string? Quoted(string key)
        {
            int at = text.IndexOf(key + "=\"", StringComparison.OrdinalIgnoreCase);
            if (at < 0) return null;
            at += key.Length + 2;
            int end = text.IndexOf('"', at);
            return end < 0 ? null : text[at..end];
        }
    }

    private static IEnumerable<string> Lines(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static Uri? Resolve(Uri source, string address) =>
        Uri.TryCreate(source, address, out Uri? uri) && Links.IsWeb(uri) ? uri : null;

    private static string? Attribute(string line, string name)
    {
        for (int at = line.IndexOf(':') + 1; at > 0 && at < line.Length;)
        {
            int equals = line.IndexOf('=', at);
            if (equals < 0) return null;
            bool quoted = equals + 1 < line.Length && line[equals + 1] == '"';
            int end = quoted ? line.IndexOf('"', equals + 2) : line.IndexOf(',', equals);
            if (end < 0) end = line.Length;
            if (line[at..equals].Trim() == name) return line[(equals + (quoted ? 2 : 1))..end];
            at = line.IndexOf(',', end) + 1;
        }
        return null;
    }
}

/// <summary>Yayın parçalarının içinden AAC sesini ayıklar.</summary>
internal static class MpegStream
{
    public static byte[] ExtractAac(byte[] data)
    {
        if (data.Length >= 188 * 2 && data[0] == 0x47 && data[188] == 0x47) return FromTransportStream(data);
        int start = 0;
        // Yalın ses parçalarının başında zaman bilgisi taşıyan ID3 etiketleri bulunur.
        while (start + 10 < data.Length && data[start] == 'I' && data[start + 1] == 'D' && data[start + 2] == '3')
            start += 10 + (data[start + 6] << 21 | data[start + 7] << 14 | data[start + 8] << 7 | data[start + 9]);
        return start < data.Length ? data[start..] : [];
    }

    private static byte[] FromTransportStream(byte[] data)
    {
        int mapPid = -1, audioPid = -1;
        bool other = false, started = false;
        var audio = new MemoryStream();
        for (int p = 0; p + 188 <= data.Length; p += 188)
        {
            if (data[p] != 0x47) break;
            bool begins = (data[p + 1] & 0x40) != 0;
            int pid = (data[p + 1] & 0x1f) << 8 | data[p + 2], control = data[p + 3] >> 4 & 3, at = p + 4, end = p + 188;
            if ((control & 2) != 0) at += 1 + data[at];
            if ((control & 1) == 0 || at >= end) continue;

            if (pid == 0 && begins && mapPid < 0)
            {
                at += 1 + data[at] + 8;
                for (; at + 4 <= end; at += 4)
                    if ((data[at] << 8 | data[at + 1]) != 0) { mapPid = (data[at + 2] & 0x1f) << 8 | data[at + 3]; break; }
            }
            else if (pid == mapPid && begins && audioPid < 0)
            {
                at += 1 + data[at];
                if (at + 12 > end) continue;
                int stop = Math.Min(end, at + 3 + ((data[at + 1] & 0x0f) << 8 | data[at + 2]) - 4);
                at += 12 + ((data[at + 10] & 0x0f) << 8 | data[at + 11]);
                while (at + 5 <= stop)
                {
                    if (data[at] == 0x0f) { audioPid = (data[at + 1] & 0x1f) << 8 | data[at + 2]; break; }
                    other |= data[at] is 0x03 or 0x04 or 0x81 or 0x11;
                    at += 5 + ((data[at + 3] & 0x0f) << 8 | data[at + 4]);
                }
            }
            else if (pid == audioPid)
            {
                if (begins)
                {
                    if (at + 9 > end) continue;
                    at += 9 + data[at + 8];
                    started = true;
                }
                if (started && at < end) audio.Write(data, at, end - at);
            }
        }
        if (audioPid < 0 && other) throw new AudioOpenException("Yayının ses biçimi desteklenmiyor");
        return audio.ToArray();
    }

    /// <summary>ADTS karelerinin yerleri; aradaki bozuk baytlar atlanır, sondaki yarım kare alınmaz.</summary>
    public static List<(int Start, int Length)> AdtsFrames(byte[] data)
    {
        var frames = new List<(int, int)>();
        for (int at = 0; at + 7 <= data.Length;)
        {
            int length = (data[at + 3] & 3) << 11 | data[at + 4] << 3 | data[at + 5] >> 5;
            if (data[at] != 0xff || (data[at + 1] & 0xf6) != 0xf0 || length < 7) { at++; continue; }
            if (at + length > data.Length) break;
            frames.Add((at, length));
            at += length;
        }
        return frames;
    }
}
