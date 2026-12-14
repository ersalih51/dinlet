using System.Diagnostics;
using Dinlet.Core;
using Dinlet.Core.Audio;

namespace Dinlet.Tests;

/// <summary>Büyük arşivler ve bozuk dosyalar: hız, doğruluk ve dayanıklılık.</summary>
public sealed class ArchiveTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dinletarsiv").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static Playlist List(int count)
    {
        var p = new Playlist(new Random(1));
        p.Replace(Enumerable.Range(0, count).Select(i => $@"C:\arşiv\{i % 700}\Şarkı {i}.mp3"));
        return p;
    }

    /// <summary>Sınır geniştir; amaç süresi kayıt sayısının karesiyle artan bir işin sızmasını yakalamak.</summary>
    [Fact]
    public void Otuz_bes_bin_parca_bekletmez()
    {
        const int n = 35_000;
        Playlist p = List(n);
        p.Shuffle = true;
        var clock = Stopwatch.StartNew();
        Assert.Equal(n, p.Enqueue(Enumerable.Range(0, n)));
        p.SetCurrent(20_000);
        p.Remove(Enumerable.Range(0, n - 1));
        Assert.Equal(1, p.Count);
        Assert.Single(p.Queue);
        Playlist q = List(n);
        Assert.Single(TextSearch.Find(q.Items, "şarkı 34999"));
        q.Sort(ListOrder.Path);
        Assert.True(clock.ElapsedMilliseconds < 3000, $"{clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Klasorun_kendi_dosyalari_alt_klasorlerinden_once_gelir()
    {
        string[] sorted = [@"C:\a.mp3", @"C:\M\2.mp3", @"C:\M\10.mp3", @"C:\M\Alt 2\1.mp3", @"C:\M\Alt 10\1.mp3", @"C:\M 2\1.mp3", @"C:\Ş\1.mp3", "https://x/y"];
        string[] mixed = [.. sorted];
        new Random(3).Shuffle(mixed);
        Assert.Equal(sorted, NaturalComparer.SortByPath(mixed, p => p));
    }

    [Fact]
    public void Toplu_silme_teker_teker_silmeyle_ayni_sonucu_verir()
    {
        var random = new Random(5);
        for (int round = 0; round < 300; round++)
        {
            Playlist a = List(12), b = List(12);
            int current = random.Next(12), queued = random.Next(12);
            int[] gone = Enumerable.Range(0, 12).Where(_ => random.Next(3) == 0).ToArray();
            foreach (Playlist p in new[] { a, b }) { p.SetCurrent(current); p.ToggleQueue(queued); if (round % 2 == 0) p.SetCurrent(queued); }
            a.Remove(gone);
            foreach (int i in gone.OrderDescending()) b.Remove([i]);
            Assert.Equal(b.Items.Select(t => t.Path), a.Items.Select(t => t.Path));
            Assert.Equal(b.CurrentIndex, a.CurrentIndex);
            Assert.Equal(b.Queue.Select(t => t.Path), a.Queue.Select(t => t.Path));
            Assert.Equal(b.FindNext(false), a.FindNext(false));
        }
    }

    [Fact]
    public void Kendine_donen_klasor_kisayolu_dosyalari_cogaltmaz()
    {
        string other = Directory.CreateDirectory(Path.Combine(_dir, "asıl", "alt")).FullName;
        File.WriteAllBytes(Path.Combine(_dir, "asıl", "a.mp3"), [1]);
        File.WriteAllBytes(Path.Combine(other, "b.mp3"), [1]);
        string elsewhere = Directory.CreateDirectory(Path.Combine(_dir, "başka")).FullName;
        File.WriteAllBytes(Path.Combine(elsewhere, "c.mp3"), [1]);
        foreach ((string link, string target) in new[] { ("dongu", Path.Combine(_dir, "asıl")), ("kısayol", elsewhere) })
            Process.Start(new ProcessStartInfo("cmd", $"/c mklink /J \"{Path.Combine(other, link)}\" \"{target}\"") { CreateNoWindow = true })!.WaitForExit();
        try
        {
            Assert.Equal(["a", "b", "c"], AudioFiles.Expand([Path.Combine(_dir, "asıl")]).Select(Path.GetFileNameWithoutExtension));
        }
        finally { Directory.Delete(Path.Combine(other, "dongu")); Directory.Delete(Path.Combine(other, "kısayol")); }
    }

    [Fact]
    public void Adlar_saklanir_dosya_degisince_yeniden_okunur()
    {
        string file = Path.Combine(_dir, "x.mp3");
        WriteTagged(file, "Eski");
        var storage = new Storage(Path.Combine(_dir, "veri"));
        TagCache cache = storage.LoadTags();
        Assert.Null(cache.Peek(file));
        Assert.Equal("Eski", cache.NameOf(file));
        storage.SaveTags(cache.TakeChanges()!);
        Assert.Null(cache.TakeChanges());

        cache = storage.LoadTags();
        Assert.Equal("Eski", cache.Peek(file));
        Assert.Equal("Eski", cache.NameOf(file));
        Assert.Null(cache.TakeChanges()); // değişmemiş dosya okunmadı
        WriteTagged(file, "Yepyeni");
        Assert.Equal("Yepyeni", cache.NameOf(file));
        File.Delete(file);
        Assert.Equal("Yepyeni", cache.NameOf(file)); // disk takılı değilken ad kaybolmasın

        WriteTagged(file, "Kilitli ad");
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) _ = cache.NameOf(file);
        Assert.Equal("Kilitli ad", cache.NameOf(file)); // kilitliyken okunamaması kalıcı sayılmadı
    }

    private static void WriteTagged(string file, string title)
    {
        byte[] text = [3, .. System.Text.Encoding.UTF8.GetBytes(title)];
        File.WriteAllBytes(file, [.. "ID3"u8, 4, 0, 0, 0, 0, 0, (byte)(10 + text.Length), .. "TIT2"u8, 0, 0, 0, (byte)text.Length, 0, 0, .. text, .. new byte[200]]);
    }

    /// <summary>İçi rastgele bozulmuş dosyalar anlaşılır bir hata vermeli; başka bir hata ya da donma olmamalı.</summary>
    [Fact]
    public void Bozulmus_dosyalar_programi_dusurmez()
    {
        using var samples = new SampleFiles();
        int rounds = int.TryParse(Environment.GetEnvironmentVariable("DINLET_BOZMA"), out int r) ? r : 4;
        var random = new Random(rounds);
        var buffer = new float[16384];
        foreach (string source in Directory.GetFiles(samples.Folder).Where(f => new FileInfo(f).Length > 1000))
        {
            byte[] original = File.ReadAllBytes(source);
            for (int i = 0; i < rounds; i++)
            {
                byte[] data = original[..(i % 3 == 0 ? random.Next(1, original.Length) : original.Length)];
                int area = i % 2 == 0 ? Math.Min(data.Length, 4096) : data.Length;
                for (int k = random.Next(1, 200); k > 0; k--) data[random.Next(area)] = (byte)random.Next(256);
                string file = Path.Combine(_dir, $"bozuk{i}{Path.GetExtension(source)}");
                File.WriteAllBytes(file, data);
                string what = $"{Path.GetFileName(source)} tur {i}";
                var clock = Stopwatch.StartNew();
                TagReader.Read(file);
                bool opened = false;
                try
                {
                    using IDecoder decoder = Decoders.Open(file); // yalnızca AudioOpenException verebilir
                    opened = true;
                    for (int n = 0; n < 20 && decoder.Read(buffer) > 0; n++) { }
                    decoder.Seek(TimeSpan.FromSeconds(30));
                    for (int n = 0; n < 20 && decoder.Read(buffer) > 0; n++) { }
                }
                catch (AudioOpenException) { }
                catch (Exception e) { Assert.True(opened, $"{what}: {e}"); } // okurken çıkan hatayı ses motoru karşılar
                Assert.True(clock.ElapsedMilliseconds < 5000, $"{what}: {clock.ElapsedMilliseconds} ms");
                File.Delete(file); // açık kalmış olsaydı silinemezdi
            }
        }
    }
}
