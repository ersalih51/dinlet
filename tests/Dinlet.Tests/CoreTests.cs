using Dinlet.Core;

namespace Dinlet.Tests;

public class CoreTests
{
    private static Playlist List(params string[] names)
    {
        var p = new Playlist(new Random(1));
        p.Replace(names.Select(n => $@"C:\ses\{n}.mp3"));
        return p;
    }

    [Theory]
    [InlineData("1:20:30", 4830)]
    [InlineData("20:30", 1230)]
    [InlineData("45", 45)]
    [InlineData(" 90:00 ", 5400)]
    [InlineData("1.20.30", 4830)]
    public void Zaman_okunur(string text, int seconds)
    {
        Assert.True(TimeText.TryParse(text, out TimeSpan t));
        Assert.Equal(seconds, t.TotalSeconds);
    }

    [Theory]
    [InlineData("")] [InlineData(null)] [InlineData("abc")] [InlineData("1:75")] [InlineData("1:2:3:4")]
    [InlineData("-5")] [InlineData("1:")] [InlineData("99999999999")]
    public void Gecersiz_zaman_reddedilir(string? text) => Assert.False(TimeText.TryParse(text, out _));

    [Fact]
    public void Zaman_yazilir()
    {
        Assert.Equal("1 saat 5 saniye", TimeText.Spoken(TimeSpan.FromSeconds(3605)));
        Assert.Equal("0 saniye", TimeText.Spoken(TimeSpan.Zero));
        Assert.Equal("1:00:05", TimeText.Clock(TimeSpan.FromSeconds(3605)));
        Assert.Equal("3:05", TimeText.Clock(TimeSpan.FromSeconds(185)));
    }

    /// <summary>Emoji gibi karakterler iki parçalı saklanır; bozuk adlarda tek parçası da kalmış olabilir.</summary>
    [Fact]
    public void Aramada_emojili_ve_bozuk_adlar_hata_vermez()
    {
        var p = List("\U0001F3B5 Yaz şarkısı", "Yarım \uD83C emoji", "Yabancı \uFFFE işaret", "\U0001D400lfa", "Düz");
        Assert.Equal([1, 2], TextSearch.Find(p.Items, "e"));
        Assert.Equal([0], TextSearch.Find(p.Items, "şarkı"));
        Assert.Equal([0], TextSearch.Find(p.Items, "\U0001F3B5"));
        Assert.Equal(["\U0001F3B5 Yaz şarkısı", "Yarım   emoji"], p.Items.Take(2).Select(t => t.Name));
        Assert.Equal([1], TextSearch.Find(p.Items, "emoji"));
        Assert.Equal([2], TextSearch.Find(p.Items, "işaret"));
        Assert.Equal([4], TextSearch.Find(p.Items, "düz"));
        Assert.Equal(5, TextSearch.Find(p.Items, "\uD83C").Count); // yazılmakta olan emojinin ilk yarısı
    }

    [Fact]
    public void Aramada_turkce_harfler_ayridir()
    {
        var p = List("Şarkı İstanbul", "IŞIK", "Bölüm 2");
        Assert.Equal([0], TextSearch.Find(p.Items, "istan şarkı"));
        Assert.Equal([1], TextSearch.Find(p.Items, "ışık"));
        Assert.Equal([2], TextSearch.Find(p.Items, "BÖLÜM"));
        Assert.Equal(3, TextSearch.Find(p.Items, " ").Count);
        Assert.Empty(TextSearch.Find(p.Items, "yok"));
        Assert.Empty(TextSearch.Find(p.Items, "bolum"));
        Assert.Empty(TextSearch.Find(p.Items, "sarki"));
        var q = List("Dağ", "Gel", "Güz", "Uzun", "Cam", "Çam", "Os", "Öş", "ILLUSION", "Kâğıt", "U\u0308c");
        Assert.Equal([1, 2], TextSearch.Find(q.Items, "g"));
        Assert.Equal([0, 9], TextSearch.Find(q.Items, "Ğ"));
        Assert.Equal([2, 10], TextSearch.Find(q.Items, "ü"));
        Assert.Equal([3, 8], TextSearch.Find(q.Items, "u"));
        Assert.Equal([4, 10], TextSearch.Find(q.Items, "c"));
        Assert.Equal([5], TextSearch.Find(q.Items, "ç"));
        Assert.Equal([6, 8], TextSearch.Find(q.Items, "s"));
        Assert.Equal([7], TextSearch.Find(q.Items, "ş"));
        Assert.Equal([8], TextSearch.Find(q.Items, "illusion"));
        Assert.Equal([9], TextSearch.Find(q.Items, "kağıt"));
    }

    [Fact]
    public void Siralama_sayilari_ve_gecerli_kaydi_korur()
    {
        var p = List("Bölüm 10", "Bölüm 2", "Çanta", "Cam");
        p.Sort(ListOrder.Name);
        Assert.Equal(["Bölüm 2", "Bölüm 10", "Cam", "Çanta"], p.Items.Select(t => t.Name));
        Assert.Equal("Bölüm 10", p.Current!.Name);
    }

    [Fact]
    public void Sonraki_onceki_ve_tekrar()
    {
        var p = List("a", "b");
        Assert.Equal(-1, p.FindPrevious());
        Assert.Equal(1, p.FindNext(true));
        p.SetCurrent(1);
        Assert.Equal(-1, p.FindNext(true));
        p.Repeat = RepeatMode.All;
        Assert.Equal(0, p.FindNext(true));
        p.Repeat = RepeatMode.One;
        Assert.Equal(1, p.FindNext(true));
        Assert.Equal(-1, p.FindNext(false));
    }

    [Fact]
    public void Karistirma_her_kaydi_bir_kez_calar_ve_geri_doner()
    {
        var p = List("a", "b", "c", "d", "e");
        p.Shuffle = true;
        p.SetCurrent(0);
        var order = new List<int> { 0 };
        for (int n; (n = p.FindNext(true)) >= 0;) { p.SetCurrent(n); order.Add(n); }
        Assert.Equal([0, 1, 2, 3, 4], order.Order());
        for (int i = order.Count - 2; i >= 0; i--)
        {
            int prev = p.FindPrevious();
            Assert.Equal(order[i], prev);
            p.SetCurrentBackwards(prev);
        }
        Assert.Equal(-1, p.FindPrevious());
        p.Repeat = RepeatMode.All;
        Assert.True(p.FindNext(true) >= 0);
    }

    [Fact]
    public void Karistirma_tek_kayitta_takilmaz()
    {
        var p = List("a");
        p.Shuffle = true;
        Assert.Equal(-1, p.FindNext(true));
        p.Repeat = RepeatMode.All;
        Assert.Equal(0, p.FindNext(true));
    }

    [Fact]
    public void Kaldirma_ve_tasima_gecerli_kaydi_izler()
    {
        var p = List("a", "b", "c");
        p.SetCurrent(2);
        p.Remove([0]);
        Assert.Equal("c", p.Current!.Name);
        Assert.Equal(0, p.Move(1, -1));
        Assert.Equal("c", p.Current!.Name);
        Assert.Equal(-1, p.Move(0, -1));
        p.Remove([0, 1]);
        Assert.Null(p.Current);
        Assert.Equal(-1, p.FindNext(false));
    }

    [Fact]
    public void Klasor_taranir_ve_sirali_gelir()
    {
        string dir = Directory.CreateTempSubdirectory("dinlet").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "alt"));
            foreach (string f in new[] { "10.mp3", "2.MP3", "not.txt", @"alt\1.flac" }) File.WriteAllText(Path.Combine(dir, f), "");
            Assert.Equal(["2.MP3", "10.mp3", "1.flac"], AudioFiles.Expand([dir]).Select(Path.GetFileName));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Ayarlar_ve_liste_saklanir_bozuk_dosya_cokertmez()
    {
        string dir = Directory.CreateTempSubdirectory("dinlet").FullName;
        try
        {
            var s = new Storage(dir);
            s.SaveSettings(new Settings { Volume = 40, Repeat = RepeatMode.All });
            Assert.Equal(40, s.LoadSettings().Volume);
            Assert.Equal(RepeatMode.All, s.LoadSettings().Repeat);
            s.SavePlaylist(new([@"C:\ığüşöç.mp3"], 0));
            Parallel.For(0, 20, i => new Storage(dir).AppendToPlaylist([$"{i}.mp3"]));
            Assert.Equal(21, s.LoadPlaylist().Paths.Count);
            File.WriteAllText(Path.Combine(dir, "ayarlar.json"), "{bozuk");
            File.WriteAllText(Path.Combine(dir, "son-liste.json"), "{}");
            Assert.Equal(100, s.LoadSettings().Volume);
            Assert.Empty(s.LoadPlaylist().Paths);
        }
        finally { Directory.Delete(dir, true); }
    }
}
