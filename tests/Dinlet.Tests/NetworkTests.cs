using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Dinlet.Core;
using Dinlet.Core.Audio;
using Xunit.Abstractions;

namespace Dinlet.Tests;

/// <summary>Yalnızca bu bilgisayarda çalışan küçük bir deneme sunucusu: dosya, canlı yayın, liste ve HLS.</summary>
public sealed class FakeServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly SampleFiles _files = new();
    private readonly List<(byte[] Data, double Seconds)> _segments = [];
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(16);
    private readonly DateTime _started = DateTime.UtcNow;
    public string Base { get; }
    public static readonly byte[] Installer = [.. Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7))];

    public FakeServer()
    {
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            Base = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}/";
        }
        byte[] adts = ToAdts(File.ReadAllBytes(Path.Combine(_files.Folder, "a.m4a")));
        var frames = MpegStream.AdtsFrames(adts);
        for (int i = 0; i < frames.Count; i += 86)
        {
            int last = Math.Min(i + 86, frames.Count) - 1;
            _segments.Add((adts[frames[i].Start..(frames[last].Start + frames[last].Length)], (last - i + 1) * 1024 / 44100.0));
        }
        _listener.Prefixes.Add(Base);
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                try { HttpListenerContext c = await _listener.GetContextAsync(); _ = Task.Run(() => Answer(c)); }
                catch (Exception) { return; }
            }
        });
    }

    private async Task Answer(HttpListenerContext c)
    {
        string path = c.Request.Url!.AbsolutePath.TrimStart('/');
        HttpListenerResponse r = c.Response;
        try
        {
            void Text(string type, string text) => Bytes(type, Encoding.UTF8.GetBytes(text));
            void Bytes(string type, byte[] data) { r.ContentType = type; r.ContentLength64 = data.Length; r.OutputStream.Write(data); }
            switch (path)
            {
                case "sayfa": Text("text/html", "<html></html>"); break;
                case "radyo-sitesi":
                    Text("text/html", "<html><title>Deneme &amp; Radyo</title><body><a href='/haber/canli-mac'>Haber</a><img src='/logo.png'>"
                        + "<script>var a = {\"streamUrl\":\"" + Base.Replace("/", "\\/") + "canli\"}; var b = 'http:\\/\\/192.168.1.1:8000\\/canli';</script></body></html>");
                    break;
                case "gomulu-site": Text("text/html", "<title>Gömülü</title><iframe width=1 src=\"/oynatici?x=1&amp;y=2\"></iframe>"); break;
                case "oynatici": Text("text/html", "<script src='/js/player.js'></script>"); break;
                case "js/player.js": Text("application/javascript", "new Player({file:'" + Base + "canli'});new Player({hls:'" + Base + "canli.m3u8'})"); break;
                case "dosyali-site": Text("text/html", "<title>Bölüm 5</title><audio controls><source src='a.mp3' type='audio/mpeg'></audio><audio src='yok.mp3'></audio>"); break;
                case "kodlu-site": Text("text/html;", "<div data-data=\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"title\":\"oynatıcı\",\"stream\":\"" + Base.Replace("/", "\\/") + "canli\"}")) + "\"></div>"); break;
                case "surum" or "bozuk-surum":
                    Text("application/json", "{\"tag_name\":\"2099.1\",\"assets\":[{\"name\":\"Dinlet-2099.1-Ozet.txt\",\"browser_download_url\":\"x\"},{\"name\":\"Dinlet-2099.1-Kurulum.exe\",\"browser_download_url\":\""
                        + Base + "kurulum\",\"digest\":\"sha256:" + (path == "surum" ? Convert.ToHexStringLower(SHA256.HashData(Installer)) : new string('0', 64)) + "\"}]}");
                    break;
                case "kurulum": Bytes("application/octet-stream", Installer); break;
                case "yok": r.StatusCode = 404; break;
                case "liste.m3u": Text("audio/x-mpegurl", "#EXTM3U\n#EXTINF:-1,Bir\ncanli\n#EXTINF:-1,İki\na.mp3\nfile:///C:/x.mp3"); break;
                case "liste.pls": Text("audio/x-scpls", $"[playlist]\nFile1={Base}canli\nTitle1=Pls Radyo"); break;
                case "suskun": await Task.Delay(30000); break;
                case "canli" or "kopan":
                    r.ContentType = "audio/mpeg";
                    r.SendChunked = true;
                    r.Headers["icy-name"] = Encoding.Latin1.GetString(Encoding.UTF8.GetBytes("Işık Radyosu"));
                    byte[] mp3 = File.ReadAllBytes(Path.Combine(_files.Folder, "a.mp3"));
                    for (int i = 0; i < (path == "kopan" ? 5 : 1000); i++)
                    {
                        r.OutputStream.Write(mp3, i % 100 * 8000, 8000);
                        r.OutputStream.Flush();
                        await Task.Delay(i < 6 ? 1 : 450);
                    }
                    break;
                case "ana.m3u8":
                    Text("application/vnd.apple.mpegurl", "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=900000,RESOLUTION=640x360,CODECS=\"avc1.4d401e,mp4a.40.2\"\nyok\n"
                        + "#EXT-X-STREAM-INF:BANDWIDTH=64000,CODECS=\"mp4a.40.2\"\nyok\n#EXT-X-STREAM-INF:BANDWIDTH=128000,CODECS=\"mp4a.40.2\"\nkayit-ts.m3u8");
                    break;
                case "kayit-ts.m3u8" or "kayit-aac.m3u8" or "kayit-gizli.m3u8":
                    string kind = path[6..^5];
                    Text("application/vnd.apple.mpegurl", "#EXTM3U\n#EXT-X-TARGETDURATION:2\n" + (kind == "gizli" ? "#EXT-X-KEY:METHOD=AES-128,URI=\"anahtar\"\n" : "")
                        + string.Concat(_segments.Select((s, i) => FormattableString.Invariant($"#EXTINF:{s.Seconds:0.000000},\nparca-{kind}-{i}\n"))) + "#EXT-X-ENDLIST");
                    break;
                case "canli.m3u8":
                    int first = (int)((DateTime.UtcNow - _started).TotalSeconds / 2);
                    Text("application/vnd.apple.mpegurl", $"#EXTM3U\n#EXT-X-TARGETDURATION:2\n#EXT-X-MEDIA-SEQUENCE:{first}\n"
                        + string.Concat(Enumerable.Range(first, 5).Select(i => $"#EXTINF:2,\nparca-ts-{i % _segments.Count}\n")));
                    break;
                case "sarkili":
                    bool wants = c.Request.Headers["Icy-MetaData"] == "1";
                    r.ContentType = "audio/mpeg";
                    r.SendChunked = true;
                    if (wants) r.Headers["icy-metaint"] = "1000";
                    r.OutputStream.Write(new byte[1000]);
                    r.OutputStream.WriteByte(0);            // ilk blok boş
                    r.OutputStream.Write(new byte[1000]);
                    byte[] song = Encoding.UTF8.GetBytes("StreamTitle='Barış Manço - Can'ım';StreamUrl='x';");
                    Array.Resize(ref song, (song.Length + 15) / 16 * 16);
                    r.OutputStream.WriteByte((byte)(song.Length / 16));
                    r.OutputStream.Write(song);
                    r.OutputStream.Flush();
                    await Task.Delay(3000);
                    break;
                case "sarkili.pls": Text("audio/x-scpls", $"[playlist]\nFile1={Base}sarkili"); break;
                case "adli.m3u8":
                    Text("application/vnd.apple.mpegurl", "#EXTM3U\n#EXT-X-TARGETDURATION:2\n"
                        + "#EXTINF:2,title=\"Türkü\",artist=\"Ozan\"\nparca-ts-0\n#EXT-X-ENDLIST");
                    break;
                case "anahtar": Bytes("application/octet-stream", _key); break;
                case var p when p.StartsWith("parca-"):
                    int n = int.Parse(p.Split('-')[2]);
                    byte[] data = _segments[n].Data;
                    if (p.Contains("aac")) data = [.. "ID3"u8, 4, 0, 0, 0, 0, 0, 5, 1, 2, 3, 4, 5, .. data];
                    else data = ToTransportStream(data);
                    if (p.Contains("gizli"))
                    {
                        using var aes = Aes.Create();
                        aes.Key = _key;
                        var iv = new byte[16];
                        BinaryPrimitives.WriteInt64BigEndian(iv.AsSpan(8), n);
                        data = aes.EncryptCbc(data, iv);
                    }
                    Bytes("video/mp2t", data);
                    break;
                default:
                    byte[] file = File.ReadAllBytes(Path.Combine(_files.Folder, path));
                    int from = 0, to = file.Length - 1;
                    r.AddHeader("Accept-Ranges", "bytes");
                    if (c.Request.Headers["Range"] is { } range)
                    {
                        string[] parts = range[6..].Split('-');
                        from = int.Parse(parts[0]);
                        if (parts[1].Length > 0) to = Math.Min(to, int.Parse(parts[1]));
                        r.StatusCode = 206;
                        r.AddHeader("Content-Range", $"bytes {from}-{to}/{file.Length}");
                    }
                    Bytes(path.EndsWith("mp3") ? "audio/mpeg" : "audio/mp4", file[from..(to + 1)]);
                    break;
            }
            r.Close();
        }
        catch (Exception) { try { r.Abort(); } catch (Exception) { } }
    }

    /// <summary>M4A içindeki AAC karelerini yayınlarda kullanılan ADTS biçimine çevirir.</summary>
    private static byte[] ToAdts(byte[] d)
    {
        (int Start, int End) Box(int at, int end, string name)
        {
            while (at + 8 <= end)
            {
                int size = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(at));
                if (Encoding.ASCII.GetString(d, at + 4, 4) == name) return (at + 8, at + size);
                at += size;
            }
            throw new InvalidDataException(name);
        }
        var box = Box(0, d.Length, "moov");
        foreach (string name in new[] { "trak", "mdia", "minf", "stbl" }) box = Box(box.Start, box.End, name);
        int sizes = Box(box.Start, box.End, "stsz").Start, count = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(sizes + 8));
        int from = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(Box(box.Start, box.End, "stco").Start + 8));
        var o = new MemoryStream();
        for (int i = 0; i < count; i++)
        {
            int size = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(sizes + 12 + 4 * i)), t = size + 7;
            o.Write([0xff, 0xf1, 0x50, (byte)(0x80 | t >> 11), (byte)(t >> 3), (byte)((t & 7) << 5 | 0x1f), 0xfc]);
            o.Write(d, from, size);
            from += size;
        }
        return o.ToArray();
    }

    private static byte[] ToTransportStream(byte[] audio)
    {
        var o = new MemoryStream();
        void Packet(int pid, bool begins, ReadOnlySpan<byte> payload)
        {
            var p = new byte[188];
            p.AsSpan().Fill(0xff);
            p[0] = 0x47; p[1] = (byte)((begins ? 0x40 : 0) | pid >> 8); p[2] = (byte)pid;
            int stuffing = 184 - payload.Length;
            p[3] = (byte)(stuffing > 0 ? 0x30 : 0x10);
            if (stuffing > 0) { p[4] = (byte)(stuffing - 1); if (stuffing > 1) p[5] = 0; }
            payload.CopyTo(p.AsSpan(4 + stuffing));
            o.Write(p);
        }
        Packet(0, true, [0, 0, 0xb0, 13, 0, 1, 0xc1, 0, 0, 0, 1, 0xe1, 0x00, 0, 0, 0, 0]);
        Packet(0x100, true, [0, 2, 0xb0, 23, 0, 1, 0xc1, 0, 0, 0xe1, 0x01, 0xf0, 0, 0x1b, 0xe1, 0x02, 0xf0, 0, 0x0f, 0xe1, 0x01, 0xf0, 0, 0, 0, 0, 0]);
        for (int at = 0; at < audio.Length; at += 3000)
        {
            byte[] pes = [0, 0, 1, 0xc0, 0, 0, 0x80, 0x80, 5, 0x21, 0, 1, 0, 1, .. audio[at..Math.Min(audio.Length, at + 3000)]];
            for (int i = 0; i < pes.Length; i += 184) Packet(0x101, i == 0, pes.AsSpan(i, Math.Min(184, pes.Length - i)));
        }
        return o.ToArray();
    }

    public void Dispose() { _listener.Close(); _files.Dispose(); }
}

public class NetworkTests(FakeServer server, ITestOutputHelper log) : IClassFixture<FakeServer>
{
    [Fact]
    public async Task Guncelleme_bulunur_indirilir_ve_dogrulanir()
    {
        var updates = new Updates(server.Base + "surum", server.Base);
        Release release = await updates.LatestAsync();
        Assert.Equal("2099.1", release.Name);
        var steps = new List<int>();
        string file = await updates.DownloadAsync(release, steps.Add);
        Assert.Equal(FakeServer.Installer, File.ReadAllBytes(file));
        Assert.Equal(100, steps[^1]);

        // Özeti tutmayan dosya kalmaz.
        Release wrong = await new Updates(server.Base + "bozuk-surum", server.Base).LatestAsync();
        await Assert.ThrowsAsync<UpdateException>(() => updates.DownloadAsync(wrong));
        Assert.False(File.Exists(file));
        Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "Dinlet-guncelleme-*"));

        // Başka bir siteyi gösteren adres kabul edilmez.
        Release foreign = await new Updates(server.Base + "surum").LatestAsync();
        Assert.Null(foreign.Installer);
        await Assert.ThrowsAsync<UpdateException>(() => updates.DownloadAsync(foreign));
        await Assert.ThrowsAsync<UpdateException>(() => new Updates(server.Base + "yok").LatestAsync());
        await Assert.ThrowsAsync<UpdateException>(() => new Updates(server.Base + "sayfa").LatestAsync());
        await Assert.ThrowsAsync<UpdateException>(() => new Updates("http://localhost:1/").LatestAsync());
    }

    [Theory]
    [InlineData("2026.12.1", "2026.12", true)]
    [InlineData("2027.1", "2026.12.3", true)]
    [InlineData("2026.12", "2026.12", false)]
    [InlineData("2026.12.0", "2026.12", false)]
    [InlineData("2026.9", "2026.12", false)]
    [InlineData(null, "2026.12", false)]
    public void Surumler_dogru_karsilastirilir(string? found, string installed, bool newer) => Assert.Equal(newer, Updates.IsNewer(found, installed));

    private static Task<IDecoder> Open(string url) => RemoteSource.OpenAsync(url, CancellationToken.None);

    /// <summary>Ses kartı gibi, gerçek zamanlıya yakın aralıklarla okur; sessizlikte bekler.</summary>
    private static float[] Read(IDecoder d, double seconds)
    {
        var all = new float[(int)(seconds * d.SampleRate) * d.Channels];
        var part = new float[d.SampleRate / 20 * d.Channels];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int n = 0;
        while (n < all.Length && clock.ElapsedMilliseconds < 15000)
        {
            int r = d.Read(part);
            if (r == 0) break;
            if (part.All(v => v == 0)) { Thread.Sleep(5); continue; }
            Thread.Sleep(1);
            r = Math.Min(r, all.Length - n);
            part.AsSpan(0, r).CopyTo(all.AsSpan(n));
            n += r;
        }
        return all[..n];
    }

    private static double Frequency(float[] a, IDecoder d)
    {
        int n = 0;
        for (int i = d.Channels; i < a.Length; i += d.Channels) if (a[i - d.Channels] < 0 != a[i] < 0) n++;
        return n / 2.0 / ((double)a.Length / d.Channels / d.SampleRate);
    }

    [Fact]
    public async Task Calan_sarkinin_adi_ogrenilir()
    {
        Assert.Equal("Barış Manço - Can'ım", await Links.StreamTitleAsync(server.Base + "sarkili"));
        Assert.Equal("Barış Manço - Can'ım", await Links.StreamTitleAsync(server.Base + "sarkili.pls"));
        Assert.Null(await Links.StreamTitleAsync(server.Base + "canli"));
        Assert.Null(await Links.StreamTitleAsync(server.Base + "yok"));
        Assert.Null(await Links.StreamTitleAsync("http://localhost:1/"));
        using IDecoder hls = await Open(server.Base + "adli.m3u8");
        Assert.Equal("Ozan - Türkü", hls.StreamTitle);

        // Eski sunucu: yanıt "HTTP" ile başlamaz.
        using var old = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        old.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                using var client = await old.AcceptTcpClientAsync();
                var s = client.GetStream();
                _ = await s.ReadAtLeastAsync(new byte[2000], 1);
                await s.WriteAsync(Encoding.Latin1.GetBytes("ICY 200 OK\r\nicy-name:x\r\nicy-metaint:10\r\n\r\n0123456789\x02StreamTitle='Eski ad';".PadRight(200, '\0')));
                await Task.Delay(200);
            }
        });
        Assert.Equal("Eski ad", await Links.StreamTitleAsync($"http://127.0.0.1:{((IPEndPoint)old.LocalEndpoint).Port}/"));
    }

    /// <summary>Kaydı başlatır, istenen süre dolunca bitirir.</summary>
    private static async Task<(StreamRecorder Recorder, string? Error)> Record(string link, string folder, double seconds, TimeSpan? giveUp = null)
    {
        var recorder = new StreamRecorder(link, "Işık: Radyosu?", folder, giveUp);
        string? error = null;
        int started = 0;
        recorder.Failed += e => error = e;
        recorder.Started += () => started++;
        recorder.Start();
        for (int i = 0; i < 300 && error is null && recorder.Length.TotalSeconds < seconds; i++) await Task.Delay(50);
        recorder.Stop();
        await recorder.Finished.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(recorder.HasStarted ? 1 : 0, started);
        return (recorder, error);
    }

    [Theory]
    [InlineData("canli", ".mp3")]
    [InlineData("canli.m3u8", ".m4a")]
    [InlineData("kopan", ".mp3")]        // bağlantı her birkaç karede bir kopar, kayıt aynı dosyada sürer
    public async Task Yayin_kaydedilir(string path, string extension)
    {
        using var server = new FakeServer();
        string folder = Directory.CreateTempSubdirectory("dinlet").FullName;
        try
        {
            var (recorder, error) = await Record(server.Base + path, Path.Combine(folder, "yeni"), 4);
            Assert.Null(error);
            string file = Assert.Single(Directory.GetFiles(Path.Combine(folder, "yeni")));
            Assert.Equal((recorder.FilePath, extension), (file, Path.GetExtension(file)));
            Assert.StartsWith("Işık Radyosu, ", Path.GetFileName(file));

            using IDecoder d = Decoders.Open(file);
            d.WaitForExactDuration();
            Assert.InRange(recorder.Length.TotalSeconds, 4, 12);
            Assert.Equal(recorder.Length.TotalSeconds, d.Duration.TotalSeconds, 0.1);
            d.Seek(TimeSpan.FromSeconds(1));
            var buffer = new float[d.SampleRate * d.Channels];
            long count = 0;
            float peak = 0;
            for (int n; (n = d.Read(buffer)) > 0; count += n) peak = Math.Max(peak, buffer[..n].Max());
            Assert.Equal(d.Duration.TotalSeconds - 1, (double)count / buffer.Length, 0.15);
            Assert.True(peak > 0.05);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Kaydedilemeyen_yayin_dosya_birakmaz()
    {
        using var server = new FakeServer();
        string folder = Directory.CreateTempSubdirectory("dinlet").FullName;
        try
        {
            Assert.Equal("Yayına ulaşılamadı", (await Record(server.Base + "yok", folder, 1)).Error);
            Assert.Empty(Directory.GetFiles(folder));
            string notFolder = Path.Combine(folder, "dosya");
            File.WriteAllText(notFolder, "");
            Assert.Equal("Kayıt dosyası yazılamadı", (await Record(server.Base + "canli", notFolder, 1)).Error);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void Kayit_adi_ve_ses_kareleri()
    {
        Assert.Equal("A B C, 5 Ocak 2026, 09.07", StreamRecorder.FileName("A/B: C", new DateTime(2026, 1, 5, 9, 7, 0)));
        Assert.StartsWith("Radyo, ", StreamRecorder.FileName("???", DateTime.Now));

        using var files = new SampleFiles();
        byte[] mp3 = File.ReadAllBytes(Path.Combine(files.Folder, "a.mp3"));
        // Baytlar rastgele boyda gelir, araya çöp karışır; kareler yine eksiksiz bulunur.
        byte[] dirty = [1, 0xff, 0xfb, 3, .. mp3[700..20000], 9, 9, 9, .. mp3[20000..60000]];
        List<int> Split(byte[] data, int step)
        {
            var frames = new AudioFrames();
            var lengths = new List<int>();
            for (int i = 0; i < data.Length; i += step) lengths.AddRange(frames.Push(data.AsSpan(i, Math.Min(step, data.Length - i))).Select(f => f.Data.Length));
            return lengths;
        }
        List<int> whole = Split(dirty, dirty.Length);
        Assert.True(whole.Count > 50);
        Assert.Equal(whole, Split(dirty, 37));
        Assert.Equal(whole, Split(dirty, 5000));
    }

    [Fact]
    public async Task Sayfadaki_yayin_bulunur()
    {
        bool searching = false;
        Links.Resolved found = await Links.ResolveAsync(server.Base + "radyo-sitesi", CancellationToken.None, () => searching = true);
        Assert.True(searching && found.From == Links.Source.PageStreams);
        Track only = Assert.Single(found.Tracks);
        Assert.Equal((server.Base + "canli", "Işık Radyosu"), (only.Path, only.Name));

        found = await Links.ResolveAsync(server.Base + "gomulu-site", CancellationToken.None);
        Assert.Equal([server.Base + "canli", server.Base + "canli.m3u8"], found.Tracks.Select(t => t.Path).Order());

        // Canlı yayın yoksa sayfadaki ses dosyaları; açılmayanlar elenir. Adı sayfadan gelir.
        found = await Links.ResolveAsync(server.Base + "dosyali-site", CancellationToken.None);
        only = Assert.Single(found.Tracks);
        Assert.Equal((server.Base + "a.mp3", "Bölüm 5", Links.Source.PageFiles), (only.Path, only.Name, found.From));
        Assert.Equal("http://localhost", (await Links.ResolveAsync(server.Base + "kodlu-site", CancellationToken.None)).Tracks[0].Path[..16]);
        Assert.Equal("https://playerservices.streamtheworld.com/api/livestream-redirect/METRO_FM.mp3", StreamFinder.Examine(new Uri("https://a.com/"),
            "<script src='//sdk.listenlive.co/td-sdk.min.js'></script>{\"mount\":\"METRO_FM\"}").Streams.Keys.Single().AbsoluteUri);
        Assert.Equal(["kralfm", "show slow", "a.example"], new[] { "https://x.example/kralfm/playlist.m3u8", "https://x.example/hls/play/show_slow.m3u8", "https://a.example/;" }
            .Select(a => StreamFinder.NameOf(new Uri(a))));
        await Assert.ThrowsAsync<AudioOpenException>(() => Links.ResolveAsync(server.Base + "sayfa", CancellationToken.None));
    }

    [Theory]
    [InlineData("http://192.168.1.1/a.mp3", false)] [InlineData("http://10.0.0.5:8000/", false)] [InlineData("http://localhost/a.mp3", false)]
    [InlineData("http://modem/a.mp3", false)] [InlineData("http://[::1]/a", false)] [InlineData("http://yazici.local/a", false)] [InlineData("http://172.20.1.1/", false)]
    [InlineData("http://93.184.216.34:8000/", true)] [InlineData("https://yayin.example.org/a", true)] [InlineData("https://radyo.example.com/a", true)]
    public void Sayfa_yerel_aga_yonlendiremez(string address, bool allowed) =>
        Assert.Equal(allowed, StreamFinder.IsAllowed(new Uri("https://radyo.example.com/"), new Uri(address)));

    [Fact]
    public void Sayfadan_yalnizca_yayin_olabilecek_adresler_secilir()
    {
        StreamFinder.Clues clues = StreamFinder.Examine(new Uri("https://www.radyo.com.tr/"), """
            <link href="https://www.radyo.com.tr/tema.css"><script src="https://cdn.radyo.com.tr/player.min.js"></script>
            <a href="https://www.facebook.com/radyo">f</a><a href="/canli-dinle">Canlı Dinle</a><a href="https://baska.com/canli">x</a>
            <img src="https://www.radyo.com.tr/stream/logo.png"><a href="http://5.5.5.5:9000/;">dinle</a>
            <script>play("https:\/\/yayin.radyo.com.tr\/canli.m3u8?a=1&b=2"); x="/ses/radyo.aac"; y="?u=https%3A%2F%2Fs1.baska.net%3A8443%2Fana";</script>
            """);
        Assert.Equal(["http://5.5.5.5:9000/;", "https://baska.com/canli", "https://s1.baska.net:8443/ana", "https://www.radyo.com.tr/ses/radyo.aac", "https://yayin.radyo.com.tr/canli.m3u8?a=1&b=2"],
            clues.Streams.Keys.Select(u => u.AbsoluteUri).Order(StringComparer.Ordinal));
        Assert.Equal(["https://cdn.radyo.com.tr/player.min.js", "https://www.radyo.com.tr/canli-dinle"],
            clues.Pages.Keys.Where(u => u.Host != "5.5.5.5").Select(u => u.AbsoluteUri).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Adresler_dogru_anlasilir()
    {
        async Task<List<Track>> Resolve(string s) => (await Links.ResolveAsync(s, CancellationToken.None)).Tracks;
        Track live = Assert.Single(await Resolve(server.Base + "canli"));
        Assert.Equal("Işık Radyosu", live.Name);
        Assert.Equal(server.Base + "canli", live.Path);
        Assert.Equal(["Bir", "İki"], (await Resolve(server.Base + "liste.m3u")).Select(t => t.Name));
        Assert.Equal(["Pls Radyo"], (await Resolve(server.Base + "liste.pls")).Select(t => t.Name));
        Assert.Single(await Resolve(server.Base + "ana.m3u8"));
        Assert.Single(await Resolve(server.Base["http://".Length..] + "canli")); // başı yazılmamış adres: https olmaz, http bulunur
        foreach (string bad in new[] { "sayfa", "yok" }) await Fails(server.Base + bad);
        foreach (string bad in new[] { "", "merhaba", "file:///C:/Windows/a.mp3", "ftp://a.example/b.mp3", "http://localhost:1/", "https://boyle-bir-yer.invalid/" }) await Fails(bad);

        async Task Fails(string s)
        {
            var e = await Assert.ThrowsAsync<AudioOpenException>(() => Resolve(s));
            log.WriteLine($"{s}: {e.Message}");
        }
    }

    [Fact]
    public async Task Internetteki_dosya_calinir_ve_sarilir()
    {
        using IDecoder d = await Open(server.Base + "a.mp3");
        Assert.False(d.IsLive);
        Assert.Equal(60, d.Duration.TotalSeconds, 0.5);
        Read(d, 0.2); // MP3 kodlayıcısının baştaki boşluğu
        Assert.Equal(200, Frequency(Read(d, 0.5), d), 8.0);
        foreach (int s in new[] { 40, 5, 42 })
        {
            d.Seek(TimeSpan.FromSeconds(s + 0.25));
            Assert.Equal(200 + 20 * s, Frequency(Read(d, 0.5), d), 25.0); // Windows, internetteki MP3'te yaklaşık sarar
            Assert.Equal(s + 0.75, d.Position.TotalSeconds, 0.1);
        }
        // Bellekteki yere sarma ağı beklemez.
        d.Seek(TimeSpan.FromSeconds(42.3));
        var part = new float[882];
        Assert.Equal(882, d.Read(part));
        Assert.Contains(part, v => v != 0);
    }

    [Fact]
    public async Task Canli_yayin_calar_ve_kopunca_bildirilir()
    {
        using IDecoder d = await Open(server.Base + "canli");
        Assert.True(d.IsLive);
        Read(d, 0.2);
        Assert.Equal(200, Frequency(Read(d, 0.6), d), 8.0);
        d.Seek(TimeSpan.FromSeconds(30));
        Assert.InRange(d.Position.TotalSeconds, 0.5, 1.5);
    }

    [Theory]
    [InlineData("ana.m3u8")] [InlineData("kayit-aac.m3u8")] [InlineData("kayit-gizli.m3u8")]
    public async Task Parcali_yayin_kusursuz_birlesir_ve_sarilir(string name)
    {
        using IDecoder d = await Open(server.Base + name);
        Assert.Equal(60, d.Duration.TotalSeconds, 0.3);
        float[] a = Read(d, 9);
        Assert.Equal(9 * d.SampleRate * d.Channels, a.Length);
        float jump = 0;
        for (int i = 4000; i < a.Length; i++) jump = Math.Max(jump, Math.Abs(a[i] - a[i - d.Channels]));
        log.WriteLine($"{name}: parça sınırlarında en büyük adım {jump:0.0000}");
        Assert.InRange(jump, 0.01f, 0.06f); // 360 Hz sinüsün doğal adımı 0,027
        d.Seek(TimeSpan.FromSeconds(31.25));
        Assert.Equal(200 + 20 * 31, Frequency(Read(d, 0.5), d), 10.0);
    }

    [Fact]
    public async Task Canli_parcali_yayin_surer()
    {
        using IDecoder d = await Open(server.Base + "canli.m3u8");
        Assert.True(d.IsLive);
        Assert.Equal(7.0, Read(d, 7).Length / (double)d.Channels / d.SampleRate, 1);
    }

    [Fact]
    public void Motor_baglanir_vazgecer_ve_bekletmez()
    {
        using var engine = new AudioEngine();
        engine.SetVolume(0);
        var results = new System.Collections.Concurrent.BlockingCollection<string>();
        engine.Play(server.Base + "suskun", e => results.Add("suskun " + e?.Message));
        Assert.True(engine.IsConnecting);
        Thread.Sleep(200);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        engine.Play(server.Base + "canli", e => results.Add("canli " + e?.Message));
        Assert.True(results.TryTake(out string? first, 8000));
        log.WriteLine($"{first}, {clock.ElapsedMilliseconds} ms");
        Assert.Equal("canli ", first);
        Assert.True(engine.IsLive);
        Assert.False(engine.IsConnecting);
        Assert.True(SpinWait.SpinUntil(() => engine.Position.TotalSeconds > 0.5, 5000));
        engine.SetSpeed(2);
        engine.Stop();
        Assert.Equal(PlayState.Stopped, engine.State);
        Assert.False(engine.IsLive);

        var ended = new ManualResetEventSlim();
        engine.TrackEnded += _ => ended.Set();
        engine.Play(server.Base + "kopan", e => results.Add("kopan " + e?.Message));
        Assert.True(results.TryTake(out string? second, 8000));
        Assert.Equal("kopan ", second);
        clock.Restart();
        Assert.True(ended.Wait(45000));
        log.WriteLine($"kopan yayın {clock.ElapsedMilliseconds} ms sonra bildirildi");
    }
}
