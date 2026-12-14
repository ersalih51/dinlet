using System.Text;
using Dinlet.Core;
using Dinlet.Core.Audio;
using Xunit.Abstractions;

namespace Dinlet.Tests;

public class FileIdentityTests
{
    [Fact]
    public void Dosya_tasininca_ayni_iz_bulunur_baska_dosyada_bulunmaz()
    {
        string dir = Directory.CreateTempSubdirectory("dinletiz").FullName;
        try
        {
            string a = Path.Combine(dir, "a.mp3"), b = Path.Combine(dir, "yeni ad.mp3"), c = Path.Combine(dir, "c.mp3");
            var data = new byte[300_000];
            new Random(1).NextBytes(data);
            File.WriteAllBytes(a, data);
            string id = FileIdentity.Of(a)!;
            File.Move(a, b);
            Assert.Equal(id, FileIdentity.Of(b));
            Assert.True(FileIdentity.HasSize(id, 300_000));
            Assert.False(FileIdentity.HasSize(id, 30_000));
            data[150_000] ^= 1;
            File.WriteAllBytes(c, data);
            Assert.NotEqual(id, FileIdentity.Of(c));
            Assert.Null(FileIdentity.Of(a));

            var marks = new Bookmarks([new Bookmark(a, "a", "bir", 5), new Bookmark(c, "c", "iki", 6)]);
            Assert.True(marks.Identify(a, id));
            Assert.False(marks.Identify(a, id));
            marks.Relink(a, b, "yeni ad");
            Bookmark moved = Assert.Single(marks.Of(b));
            Assert.Equal((id, "yeni ad", "bir"), (moved.FileId, moved.Track, moved.Name));
            Assert.Single(marks.Of(c));
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class ListeningTests(ITestOutputHelper log)
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    [Fact]
    public void Kalinan_yer_uzun_kayitta_hatirlanir_kisada_hatirlanmaz()
    {
        var p = new Positions();
        p.Store(@"C:\a.mp3", S(600), S(3600), 10);
        Assert.Equal(600, p.Find(@"c:\A.MP3")!.Seconds);
        p.Store("sarki", S(60), S(200), 10);
        Assert.Null(p.Find("sarki"));
        p.Store("sarki", S(60), S(200), 10, closing: true);
        Assert.True(p.Find("sarki")!.Once);
        p.Store(@"C:\a.mp3", S(3595), S(3600), 10);     // bitmek üzere
        Assert.Null(p.Find(@"C:\a.mp3"));
        p.Store("kapalı", S(600), S(3600), -1);
        Assert.Null(p.Find("kapalı"));
        for (int i = 0; i < 2100; i++) p.Store("k" + i, S(600), S(3600), 0);
        Assert.Equal(2000, p.Items.Count);
    }

    [Fact]
    public void Kalinan_yer_kendiliginden_kapalidir_eski_surumun_degeri_sayilmaz()
    {
        string dir = Directory.CreateTempSubdirectory("dinletayar").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "ayarlar.json"), "{\"Volume\":40,\"RememberMinutes\":10}");
            var storage = new Storage(dir);
            Settings settings = storage.LoadSettings();
            Assert.Equal((40, -1, true), (settings.Volume, settings.RememberMinutes, settings.AnnounceNumber));
            settings.RememberMinutes = 10;
            storage.SaveSettings(settings);
            Assert.Equal(10, storage.LoadSettings().RememberMinutes);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Yer_imleri_sirali_durur_gezilir_ve_saklanir()
    {
        string dir = Directory.CreateTempSubdirectory("dinletyer").FullName;
        try
        {
            var storage = new Storage(dir);
            Bookmarks b = storage.LoadBookmarks();
            b.Add(new("B", "Bölüm 10", "son", 5));
            b.Add(new("A", "Bölüm 2", "iki", 200));
            b.Add(new("A", "Bölüm 2", "Yer imi 1", 100));
            Assert.Equal(["Yer imi 1", "iki", "son"], b.Items.Select(i => i.Name));
            Assert.Equal("Yer imi 2", b.SuggestName("a"));
            Assert.Equal("iki", b.Next("A", S(100))!.Name);
            Assert.Null(b.Next("A", S(200)));
            Assert.Equal("Yer imi 1", b.Previous("A", S(201))!.Name);
            Assert.Equal("iki", b.Previous("A", S(210))!.Name);
            b.Rename(b.Items[0], "giriş");
            storage.SaveBookmarks(b);
            Assert.Equal(["giriş", "iki", "son"], storage.LoadBookmarks().Items.Select(i => i.Name));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Liste_dosyalarindan_yalnizca_ses_adresleri_alinir()
    {
        string dir = Directory.CreateTempSubdirectory("dinletliste").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "alt"));
            string song = Path.Combine(dir, "alt", "şarkı ğüİ.mp3"), list = Path.Combine(dir, "liste.m3u");
            File.WriteAllText(song, "x");
            File.WriteAllText(Path.Combine(dir, "zarar.exe"), "x");
            string[] lines = ["#EXTM3U", "#EXTINF:12,Görünen ad", @"alt\şarkı ğüİ.mp3", "zarar.exe", "yok.mp3", @"\\yabanci\paylasim\a.mp3",
                "javascript:alert(1)", "ftp://a/b.mp3", "#EXTINF:-1,Güzel Radyo", "https://radyo.example/canli", "file:///" + song.Replace('\\', '/')];
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            foreach (Encoding encoding in new[] { new UTF8Encoding(true), Encoding.GetEncoding(1254) })
            {
                File.WriteAllText(list, string.Join("\r\n", lines), encoding);
                PlaylistFile.Result r = PlaylistFile.Load(list);
                Assert.Equal(["şarkı ğüİ", "Güzel Radyo", "şarkı ğüİ"], r.Tracks.Select(t => t.Name));
                Assert.Equal(5, r.Skipped);
            }
            File.WriteAllText(list, "[playlist]\nFile2=https://b.example/iki\nTitle2=İki\nFile1=http://a.example:8000/\nNumberOfEntries=2");
            Assert.Equal(["a.example", "İki"], PlaylistFile.Load(list).Tracks.Select(t => t.Name));

            // İnternetten gelen liste bilgisayardaki dosyaları gösteremez.
            PlaylistFile.Result remote = PlaylistFile.ParseRemote("file:///C:/a.mp3\nC:\\a.mp3\n\\\\x\\y.mp3\nb.mp3", new Uri("https://s.example/l/a.m3u"));
            Assert.All(remote.Tracks, t => Assert.StartsWith("https://s.example/", t.Path));
            Assert.Contains(remote.Tracks, t => t.Path == "https://s.example/l/b.mp3");

            string saved = Path.Combine(dir, "kayıt.m3u8");
            PlaylistFile.Save(saved, [new Track(song), new Track("https://radyo.example/canli", "Güzel Radyo")]);
            PlaylistFile.Result again = PlaylistFile.Load(saved);
            Assert.Equal([song, "https://radyo.example/canli"], again.Tracks.Select(t => t.Path));
            Assert.Equal("Güzel Radyo", again.Tracks[1].Name);

            // Kapanıp açılınca bağlantının adı da korunur.
            var storage = new Storage(Path.Combine(dir, "veri"));
            var p = new Playlist();
            p.Replace(again.Tracks, 1);
            storage.SavePlaylist(SavedPlaylist.From(p));
            Assert.Equal("Güzel Radyo", storage.LoadPlaylist().Tracks().Last().Name);
        }
        finally { Directory.Delete(dir, true); }
    }

    private static float[] Run(Renderer r, double seconds)
    {
        var all = new float[(int)(seconds * 48000) * 2];
        for (int i = 0; i < all.Length; i += 960) r.Render(all.AsSpan(i, Math.Min(960, all.Length - i)));
        return all;
    }

    private static double Frequency(float[] a)
    {
        int n = 0;
        for (int i = 2; i < a.Length; i += 2) if (a[i - 2] < 0 != a[i] < 0) n++;
        return n / 2.0 / (a.Length / 2 / 48000.0);
    }

    [Theory]
    [InlineData(0.5)] [InlineData(0.75)] [InlineData(1.5)] [InlineData(3)]
    public void Hiz_degisince_ses_incelmez_konum_dogru_ilerler(double speed)
    {
        var r = new Renderer(48000, 2, 1);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        r.SetDecoder(new FakeDecoder(600), false, 50);
        Run(r, 1);
        r.SetSpeed(speed);
        Run(r, 0.5);
        double start = r.Position.TotalSeconds;
        float[] a = Run(r, 10);
        double moved = r.Position.TotalSeconds - start;
        log.WriteLine($"{speed}: {Frequency(a):0.0} Hz, 10 saniyede {moved:0.00} sn, işlem {clock.ElapsedMilliseconds} ms");
        Assert.Equal(100, Frequency(a), 2.0);
        Assert.Equal(10 * speed, moved, 0.1);

        // Normal hıza dönünce ses yeniden dosyanın kendisidir.
        r.SetSpeed(1);
        Run(r, 0.5);
        var plain = new FakeDecoder(600);
        long frame = (long)Math.Round(r.Position.TotalSeconds * 48000);
        float[] b = Run(r, 0.1);
        for (int i = 0; i < b.Length / 2; i++) Assert.Equal(plain.Value(frame + i), b[i * 2]);
    }

    [Fact]
    public void Hiz_degisiminde_cit_sesi_yok_ve_kayit_sonunda_biter()
    {
        var r = new Renderer(48000, 2, 1);
        int ended = 0;
        r.Ended += (_, e) => { Assert.Null(e); ended++; };
        r.SetDecoder(new FakeDecoder(20), false, 50);
        var all = new List<float>(Run(r, 1));
        foreach (double s in new[] { 1.1, 1.2, 2, 0.5, 1, 3 }) { r.SetSpeed(s); all.AddRange(Run(r, 0.37)); }
        float jump = 0;
        for (int i = 2; i < all.Count; i++) jump = Math.Max(jump, Math.Abs(all[i] - all[i - 2]));
        log.WriteLine($"en büyük adım {jump:0.0000}");
        Assert.InRange(jump, 0.005f, 0.03f);
        Run(r, 10);
        Assert.Equal(1, ended);
    }
}
