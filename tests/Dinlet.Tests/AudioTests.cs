using Dinlet.Core;
using Dinlet.Core.Audio;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Xunit.Abstractions;

namespace Dinlet.Tests;

/// <summary>Zamanı ses olarak taşıyan yapay kayıt: 100 Hz sinüs.</summary>
internal sealed class FakeDecoder(double seconds, bool ramp = false) : IDecoder
{
    private long _frame;
    public int SampleRate => 48000;
    public int Channels => 2;
    public int Seeks { get; private set; }
    public TimeSpan Duration => TimeSpan.FromSeconds(seconds);
    public TimeSpan Position => TimeSpan.FromSeconds((double)_frame / SampleRate);
    public void Seek(TimeSpan position) { Seeks++; _frame = (long)(position.TotalSeconds * SampleRate); }
    public float Value(long frame) => ramp
        ? (float)(frame / (seconds * SampleRate))
        : (float)Math.Sin(2 * Math.PI * 100 * frame / SampleRate);
    public int Read(Span<float> buffer)
    {
        int frames = (int)Math.Min(buffer.Length / 2, (long)(seconds * SampleRate) - _frame);
        for (int i = 0; i < frames; i++, _frame++) buffer[i * 2] = buffer[i * 2 + 1] = Value(_frame);
        return frames * 2;
    }
    public void Dispose() { }
}

public class LoopTests
{
    /// <summary>Başlığında süre yazan ama içinden ses çıkmayan kayıt.</summary>
    private sealed class EmptyDecoder : IDecoder
    {
        public int SampleRate => 48000;
        public int Channels => 2;
        public TimeSpan Duration => TimeSpan.Zero;
        public TimeSpan Position => TimeSpan.Zero;
        public void Seek(TimeSpan position) { }
        public int Read(Span<float> buffer) => 0;
        public void Dispose() { }
    }

    [Fact]
    public void Arka_plan_sesi_bitmeden_ve_cit_etmeden_basa_doner()
    {
        using var loop = new LoopDecoder(new FakeDecoder(8), new FakeDecoder(8));
        var all = new float[48000 * 2 * 30];
        for (int done = 0, read; done < all.Length; done += read)
        {
            read = loop.Read(all.AsSpan(done, Math.Min(960, all.Length - done)));
            Assert.True(read > 0);
        }
        float jump = 0;
        for (int i = 2; i < all.Length; i++) jump = Math.Max(jump, Math.Abs(all[i] - all[i - 2]));
        Assert.InRange(jump, 0.01f, 0.022f); // 100 Hz sinüsün kendi adımı 0,013; iki ses üst üsteyken en çok 1,41 katı
        // Dönüşlerin hiçbirinde ses çökmez.
        for (int i = 0; i + 4800 <= all.Length; i += 4800) Assert.True(all.AsSpan(i, 4800).ToArray().Max() > 0.95f);
    }

    [Fact]
    public void Bos_kayit_sonsuz_donguye_sokmaz()
    {
        using var loop = new LoopDecoder(new EmptyDecoder(), new EmptyDecoder());
        Assert.Equal(0, loop.Read(new float[960]));
    }
}

public class RendererTests
{
    private static float[] Run(Renderer r, double seconds)
    {
        var all = new float[(int)(seconds * 48000) * 2];
        for (int i = 0; i < all.Length; i += 960) r.Render(all.AsSpan(i, Math.Min(960, all.Length - i)));
        return all;
    }

    private static float LargestJump(float[] a)
    {
        float max = 0;
        for (int i = 2; i < a.Length; i++) max = Math.Max(max, Math.Abs(a[i] - a[i - 2]));
        return max;
    }

    [Fact]
    public void Ses_degistirilmeden_gecer()
    {
        var source = new FakeDecoder(10);
        var r = new Renderer(48000, 2, 1);
        r.SetDecoder(source, false, 50);
        float[] a = Run(r, 1);
        for (int i = 0; i < a.Length / 2; i++) Assert.Equal(source.Value(i), a[i * 2]);
    }

    [Theory]
    [InlineData(20)] [InlineData(50)] [InlineData(300)]
    public void Sarma_duraklatma_ve_kayit_degisiminde_cit_sesi_yok(int fade)
    {
        // 100 Hz sinüsün doğal en büyük adımı 0,0131'dir; kısılma buna çok az ekler. Sert kesinti 1'e yaklaşır.
        var r = new Renderer(48000, 2, 1);
        r.SetDecoder(new FakeDecoder(600), true, fade);
        var all = new List<float>();
        all.AddRange(Run(r, 0.503));
        r.SeekBy(TimeSpan.FromSeconds(5.0037), fade); all.AddRange(Run(r, 1.007));
        r.SeekTo(TimeSpan.FromSeconds(300.0021), fade); all.AddRange(Run(r, 0.011));
        r.SeekBy(TimeSpan.FromSeconds(-60.0013), fade); all.AddRange(Run(r, 1));
        r.FadeOut(fade); all.AddRange(Run(r, 0.5));
        Assert.True(r.WaitSilent(0));
        Assert.Equal(0, all[^1]);
        r.SetDecoder(new FakeDecoder(60), true, fade); all.AddRange(Run(r, 0.5));
        r.SetVolume(0.2f); all.AddRange(Run(r, 0.5));
        Assert.InRange(LargestJump([.. all]), 0.005f, 0.016f);
    }

    [Fact]
    public void Sarmada_ses_kesilmez_eski_ve_yeni_yer_birbirine_karisir()
    {
        // Değeri konumu olan kayıt: 10. saniyeden 50. saniyeye geçişte değer 0,1'den 0,5'e boşluksuz yükselmeli.
        var r = new Renderer(48000, 2, 1);
        r.SetDecoder(new FakeDecoder(100, ramp: true), false, 50);
        r.SeekTo(TimeSpan.FromSeconds(10), 50); Run(r, 0.2);
        r.SeekTo(TimeSpan.FromSeconds(50), 300);
        float[] a = Run(r, 0.4);
        Assert.Equal(0.102f, a[0], 0.002f);
        Assert.Equal(0.3f, a[(int)(0.15 * 48000) * 2], 0.01f);
        Assert.Equal(0.503f, a[(int)(0.31 * 48000) * 2], 0.002f);
        for (int i = 2; i < a.Length; i += 2) Assert.True(a[i] >= a[i - 2]);
        Assert.Equal(50.4, r.Position.TotalSeconds, 2);
    }

    [Fact]
    public void Denge_oteki_yani_kisar_ve_mono_kayitta_da_calisir()
    {
        var r = new Renderer(48000, 2, 1);
        r.SetDecoder(new FakeDecoder(60), false, 50);
        r.SetBalance(0.5f); Run(r, 0.5);
        float[] a = Run(r, 0.1);
        for (int i = 0; i < a.Length; i += 2) Assert.Equal(a[i + 1] * 0.25f, a[i], 4);
        r.SetBalance(-1); Run(r, 0.5);
        a = Run(r, 0.1);
        Assert.All(a.Where((_, i) => i % 2 == 1), v => Assert.Equal(0, v));
        Assert.Contains(a, v => Math.Abs(v) > 0.3);
        r.SetBalance(0); Run(r, 0.5);
        a = Run(r, 0.1);
        for (int i = 0; i < a.Length; i += 2) Assert.Equal(a[i], a[i + 1]);
    }

    [Fact]
    public void Parca_gecisinde_toplam_guc_ayni_kalir()
    {
        Renderer Make()
        {
            var r = new Renderer(48000, 2, 1);
            r.SetDecoder(new FakeDecoder(100, ramp: true), false, 50);
            r.SeekTo(TimeSpan.FromSeconds(50), 1); Run(r, 0.1);     // değeri hep 0,5 dolayında
            return r;
        }
        Renderer old = Make(), next = Make();
        old.FadeOut(1000, equalPower: true);
        next.SetDecoder(new FakeDecoder(100, ramp: true), true, 1000, equalPower: true);
        float[] a = Run(old, 1.1), b = Run(next, 1.1);
        for (int i = 4800; i < 48000; i += 4800)
        {
            double x = a[i * 2] / 0.501, y = b[i * 2] / (i / 48000.0 / 100);
            Assert.Equal(1, x * x + y * y, 1);
        }
        Assert.Equal(0, a[^1]);
        Assert.True(old.WaitSilent(0));
    }

    [Fact]
    public void Gecisin_ortasinda_duraklatilirsa_cit_sesi_olmaz()
    {
        var r = new Renderer(48000, 2, 1);
        r.SetDecoder(new FakeDecoder(60), true, 2000, equalPower: true);
        var all = new List<float>(Run(r, 0.7));
        r.FadeOut(300); all.AddRange(Run(r, 0.1));
        r.FadeOut(1000, equalPower: true); all.AddRange(Run(r, 0.1));
        r.FadeIn(150); all.AddRange(Run(r, 0.5));
        Assert.InRange(LargestJump([.. all]), 0.005f, 0.016f);
    }

    [Fact]
    public void Parcanin_sonuna_yaklasinca_bir_kez_haber_verilir()
    {
        var r = new Renderer(48000, 2, 1);
        int told = 0;
        r.NearEnd += () => told++;
        r.SetDecoder(new FakeDecoder(30), false, 50);
        r.SeekTo(TimeSpan.FromSeconds(25), 5); Run(r, 1); Assert.Equal(0, told);    // ayar kapalı
        r.SetNearEnd(5000); Run(r, 1); Assert.Equal(1, told);
        r.SeekTo(TimeSpan.FromSeconds(10), 5); Run(r, 1); Assert.Equal(1, told);
        r.SeekTo(TimeSpan.FromSeconds(24), 5); Run(r, 0.8); Assert.Equal(1, told);
        Run(r, 1); Assert.Equal(2, told);
        // Kısa parçada geçiş, parçanın üçte birini geçmez.
        told = 0;
        r.SetDecoder(new FakeDecoder(6), false, 50);
        Run(r, 3.8); Assert.Equal(0, told);
        Run(r, 0.4); Assert.Equal(1, told);
    }

    [Fact]
    public void Efektler_calarken_calisir_ve_kayit_bitince_kuyrugu_kisilir()
    {
        var r = new Renderer(48000, 2, 1);
        r.SetEffects(new EffectSettings { Reverb = 4 });
        r.SetDecoder(new FakeDecoder(2), false, 50);
        Run(r, 1.9);
        float[] end = Run(r, 1);                                                // kayıt 0,1. saniyede biter
        float Peak(double from, double to) => end[((int)(from * 48000) * 2)..((int)(to * 48000) * 2)].Max(Math.Abs);
        Assert.InRange(Peak(0.11, 0.2), 0.005f, 0.97f);                         // yankı sürüyor
        Assert.Equal(0, Peak(0.5, 1));                                          // çeyrek saniyede sustu
        Assert.InRange(LargestJump(end), 0, 0.2f);
        // Efekt kapatılınca sonraki kayıt yine bire bir geçer.
        r.SetEffects(new EffectSettings());
        r.SetDecoder(null, false, 50);
        var source = new FakeDecoder(5);
        r.SetDecoder(source, false, 50);
        float[] a = Run(r, 1);
        for (int i = 0; i < a.Length / 2; i++) Assert.Equal(source.Value(i), a[i * 2]);
    }

    [Fact]
    public void Basili_tutulan_tus_birikir()
    {
        var source = new FakeDecoder(600);
        var r = new Renderer(48000, 2, 1);
        r.SetDecoder(source, false, 50);
        Run(r, 1);
        for (int i = 0; i < 4; i++) r.SeekBy(TimeSpan.FromSeconds(5), 50);
        Assert.Equal(21, r.Position.TotalSeconds, 1);
        Run(r, 0.2);
        Assert.Equal(1, source.Seeks);
        Assert.InRange(source.Position.TotalSeconds, 21, 21.3);
    }

    [Fact]
    public void Sinirlarin_disina_sarilmaz_ve_bitis_bir_kez_bildirilir()
    {
        var r = new Renderer(48000, 2, 1);
        int ended = 0;
        r.Ended += (_, e) => { Assert.Null(e); ended++; };
        r.SetDecoder(new FakeDecoder(10), false, 50);
        r.SeekBy(TimeSpan.FromMinutes(-5), 50); Run(r, 0.2);
        Assert.InRange(r.Position.TotalSeconds, 0, 0.3);
        r.SeekBy(TimeSpan.FromMinutes(5), 50); Run(r, 0.2);
        Assert.Equal(0, ended);
        Run(r, 2);
        Assert.Equal(1, ended);
    }

    [Fact]
    public void Duraklatilmisken_sarilir()
    {
        var source = new FakeDecoder(100);
        var r = new Renderer(48000, 2, 1);
        r.SetDecoder(source, false, 50); Run(r, 0.1);
        r.FadeOut(50); Run(r, 0.2);
        r.SeekTo(TimeSpan.FromSeconds(40), 50);
        Assert.Equal(40, r.Position.TotalSeconds);
        r.FadeIn(50); Run(r, 0.2);
        Assert.InRange(source.Position.TotalSeconds, 40.1, 40.3);
    }
}

public sealed class SampleFiles : IDisposable
{
    public string Folder { get; } = Directory.CreateTempSubdirectory("dinletses").FullName;
    /// <summary>60 saniye; her saniyesi farklı frekansta (200 + 20 x saniye), böylece konum sesten ölçülebilir.</summary>
    public string Wav => Path.Combine(Folder, "kayıt şğı.wav");

    public SampleFiles()
    {
        using (var w = new WaveFileWriter(Wav, new WaveFormat(44100, 16, 2)))
        {
            double phase = 0;
            for (int i = 0; i < 44100 * 60; i++)
            {
                phase += 2 * Math.PI * (200 + 20 * (i / 44100)) / 44100;
                float v = (float)Math.Sin(phase) * 0.5f;
                w.WriteSample(v); w.WriteSample(v);
            }
        }
        Encode("a.mp3", (r, f) => MediaFoundationEncoder.EncodeToMp3(r, f, 128000));
        Encode("a.m4a", (r, f) => MediaFoundationEncoder.EncodeToAac(r, f, 128000));
        Encode("a.wma", (r, f) => MediaFoundationEncoder.EncodeToWma(r, f, 128000));
        // Başlıksız, bit hızı ortada değişen MP3: ilk yarısı 64, ikinci yarısı 320 kbit
        Encode("64.mp3", (r, f) => MediaFoundationEncoder.EncodeToMp3(r, f, 64000));
        Encode("320.mp3", (r, f) => MediaFoundationEncoder.EncodeToMp3(r, f, 320000));
        byte[] low = File.ReadAllBytes(Path.Combine(Folder, "64.mp3")), high = File.ReadAllBytes(Path.Combine(Folder, "320.mp3"));
        File.WriteAllBytes(Path.Combine(Folder, "vbr.mp3"), [.. low[..(low.Length / 2)], .. high[(high.Length / 2)..]]);
        File.Copy(Path.Combine(Folder, "a.m4a"), Path.Combine(Folder, "a.m4b"));
        File.Copy(Path.Combine(Folder, "a.m4a"), Path.Combine(Folder, "a.m4r"));
        using (var r = new WaveFileReader(Wav)) AiffFileWriter.CreateAiffFile(Path.Combine(Folder, "a.aiff"), r);
        var tone = new float[48000 * 60];
        double angle = 0;
        for (int i = 0; i < tone.Length; i++) tone[i] = (float)Math.Sin(angle += 2 * Math.PI * (200 + 20 * (i / 48000)) / 48000) * 0.5f;
        OpusWriter.Write(Path.Combine(Folder, "a.opus"), tone, 2);
        OpusWriter.Write(Path.Combine(Folder, "mono.ogg"), tone, 1);
        OpusWriter.Write(Path.Combine(Folder, "yayin.opus"), tone, 2, startFrame: 4_800_000);
        File.WriteAllBytes(Path.Combine(Folder, "bozuk.opus"), File.ReadAllBytes(Path.Combine(Folder, "a.opus"))[..60]);
        File.WriteAllBytes(Path.Combine(Folder, "bozuk.mp3"), Enumerable.Range(0, 5000).Select(i => (byte)(i * 37)).ToArray());
        File.WriteAllBytes(Path.Combine(Folder, "bozuk.ogg"), new byte[500]);
        File.WriteAllBytes(Path.Combine(Folder, "bos.flac"), []);
        File.WriteAllBytes(Path.Combine(Folder, "yarim.mp3"), File.ReadAllBytes(Path.Combine(Folder, "a.mp3"))[..200000]);
    }

    private void Encode(string name, Action<WaveFileReader, string> encode)
    {
        using var r = new WaveFileReader(Wav);
        encode(r, Path.Combine(Folder, name));
    }

    public void Dispose() { try { Directory.Delete(Folder, true); } catch (IOException) { } }
}

public class FileTests(SampleFiles files, ITestOutputHelper log) : IClassFixture<SampleFiles>
{
    private static double Frequency(IDecoder d)
    {
        // Yarım saniyedeki sıfır geçişlerinden frekans
        var b = new float[d.SampleRate / 2 * d.Channels];
        int n = 0, r;
        while (n < b.Length && (r = d.Read(b.AsSpan(n))) > 0) n += r;
        int crossings = 0;
        for (int i = d.Channels; i < n; i += d.Channels) if (b[i - d.Channels] < 0 != b[i] < 0) crossings++;
        return crossings / 2.0 / (n / (double)d.Channels / d.SampleRate);
    }

    [Theory]
    [InlineData("kayıt şğı.wav")] [InlineData("a.mp3")] [InlineData("vbr.mp3")] [InlineData("a.m4a")] [InlineData("a.m4b")] [InlineData("a.m4r")]
    [InlineData("a.wma")] [InlineData("a.aiff")] [InlineData("a.opus")] [InlineData("mono.ogg")] [InlineData("yayin.opus")]
    public void Bicimler_acilir_ve_dogru_yere_sarilir(string name)
    {
        using IDecoder d = Decoders.Open(Path.Combine(files.Folder, name));
        Assert.True(SpinWait.SpinUntil(() => Math.Abs(d.Duration.TotalSeconds - 60) < 0.3, 3000), $"süre {d.Duration}");
        foreach (int s in new[] { 40, 10, 55, 0 })
        {
            d.Seek(TimeSpan.FromSeconds(s + 0.25));
            double f = Frequency(d);
            log.WriteLine($"{name} {s}: {f:0.0} Hz, konum {d.Position}");
            Assert.Equal(200 + 20 * s, f, 8.0);
            Assert.Equal(s + 0.75, d.Position.TotalSeconds, 0.15);
        }
    }

    [Theory]
    [InlineData("bozuk.mp3")] [InlineData("bozuk.ogg")] [InlineData("bozuk.opus")] [InlineData("bos.flac")] [InlineData("yok.mp3")]
    public void Bozuk_dosya_anlasilir_hata_verir(string name)
    {
        var e = Assert.Throws<AudioOpenException>(() => Decoders.Open(Path.Combine(files.Folder, name)));
        log.WriteLine($"{name}: {e.Message}");
    }

    [Fact]
    public void Opus_tam_ornegine_sarilir_ve_tam_yerinde_biter()
    {
        using IDecoder whole = Decoders.Open(Path.Combine(files.Folder, "a.opus")), other = Decoders.Open(Path.Combine(files.Folder, "a.opus"));
        Assert.Equal(60, whole.Duration.TotalSeconds, 4);
        var all = new float[48000 * 2 * 61];
        int n = 0, r;
        while ((r = whole.Read(all.AsSpan(n))) > 0) n += r;
        Assert.Equal(48000 * 2 * 60, n);
        foreach (double s in new[] { 0, 0.03, 12.3456, 59.9, 31 })
        {
            other.Seek(TimeSpan.FromSeconds(s));
            Assert.Equal(s, other.Position.TotalSeconds, 3);
            var part = new float[4800];
            Assert.Equal(4800, other.Read(part));
            int at = (int)(s * 48000) * 2;
            double error = part.Select((v, i) => Math.Abs(v - all[at + i])).Max();
            log.WriteLine($"{s}: en büyük fark {error:0.0000}");
            Assert.InRange(error, 0, 0.02);
        }
    }

    [Fact]
    public void Sarma_ses_kartini_bekletmeyecek_kadar_hizli()
    {
        // Sarma ses iş parçacığında yapılır; 80 ms'lik tampon boşalmadan bitmelidir.
        foreach (string name in new[] { "a.mp3", "a.m4a", "a.wma", "a.opus", "kayıt şğı.wav" })
        {
            using IDecoder d = Decoders.Open(Path.Combine(files.Folder, name));
            var b = new float[d.SampleRate * 3 / 10 * d.Channels];
            double worst = 0;
            foreach (int s in new[] { 5, 50, 20, 40, 10, 30 })
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                d.Read(b); d.Seek(TimeSpan.FromSeconds(s)); d.Read(b.AsSpan(0, b.Length / 30 / d.Channels * d.Channels));
                if (s != 5) worst = Math.Max(worst, clock.Elapsed.TotalMilliseconds);
            }
            log.WriteLine($"{name}: en yavaş sarma {worst:0.0} ms");
            Assert.InRange(worst, 0, 60);
        }
    }

    [Fact]
    public void Arka_plan_sesi_parcayla_birlikte_durur_ve_surer()
    {
        using var engine = new AudioEngine();
        engine.SetVolume(0);
        bool Wait(bool sounding) => SpinWait.SpinUntil(() => engine.IsAmbienceSounding == sounding, 4000);
        PlayError? Ambience(string name)
        {
            PlayError? result = new("zaman aşımı", false);
            using var done = new ManualResetEventSlim();
            engine.StartAmbience(Path.Combine(files.Folder, name), e => { result = e; done.Set(); });
            done.Wait(5000);
            return result;
        }
        void Play(string name)
        {
            using var done = new ManualResetEventSlim();
            engine.Play(Path.Combine(files.Folder, name), _ => done.Set());
            Assert.True(done.Wait(5000));
        }

        Play("a.mp3");
        Assert.False(engine.IsAmbienceSounding);
        Assert.Null(Ambience("a.m4a"));
        Assert.True(Wait(true));
        engine.Pause(); Assert.True(Wait(false));
        engine.Resume(); Assert.True(Wait(true));
        Play("kayıt şğı.wav"); Assert.True(engine.IsAmbienceSounding); // parça değişince sürer
        engine.Stop(); Assert.True(Wait(false));
        Play("a.mp3"); Thread.Sleep(400);
        Assert.False(engine.IsAmbienceSounding);                        // durdurulunca kapanmıştı, kendiliğinden gelmez

        Assert.Null(Ambience("a.m4a")); Assert.True(Wait(true));
        engine.Stop(keepAmbience: true); Play("a.mp3"); Assert.True(Wait(true));
        Assert.NotNull(Ambience("bozuk.mp3")); Assert.True(Wait(false)); // yeni seçilen bozuksa eskisi de çalmaz
        Assert.Equal(PlayState.Playing, engine.State);                   // parça bundan etkilenmez
    }

    [Fact]
    public void Motor_gercek_aygitta_calar()
    {
        // Ses düzeyi sıfır: test sırasında hoparlörden ses çıkmaz.
        using var engine = new AudioEngine();
        engine.SetVolume(0);
        string? Open(string name)
        {
            string? result = "zaman aşımı";
            using var done = new ManualResetEventSlim();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            engine.Play(Path.Combine(files.Folder, name), e => { result = e?.Message; done.Set(); });
            done.Wait(5000);
            log.WriteLine($"{name} açılış {clock.ElapsedMilliseconds} ms: {result ?? "tamam"}");
            return result;
        }

        Assert.Null(Open("a.mp3"));
        Thread.Sleep(700);
        Assert.InRange(engine.Position.TotalSeconds, 0.4, 1.2);
        engine.SeekBy(TimeSpan.FromSeconds(30)); Thread.Sleep(400);
        Assert.InRange(engine.Position.TotalSeconds, 30.5, 31.8);
        engine.Pause(); Thread.Sleep(800);
        TimeSpan paused = engine.Position;
        Thread.Sleep(300);
        Assert.Equal(PlayState.Paused, engine.State);
        Assert.Equal(paused, engine.Position);
        engine.Resume(); Thread.Sleep(400);
        Assert.True(engine.Position > paused);

        // Kısılma sürerken gelen komut uzun uzun beklemez, en son istenen geçerli olur.
        engine.Pause(); engine.Resume(); engine.Pause(); engine.Resume(); Thread.Sleep(900);
        Assert.Equal(PlayState.Playing, engine.State);
        TimeSpan running = engine.Position; Thread.Sleep(300);
        Assert.True(engine.Position > running);
        engine.Stop(); Thread.Sleep(700);
        Assert.Equal(PlayState.Stopped, engine.State);
        Assert.Null(Open("a.m4a"));
        Assert.Null(Open("kayıt şğı.wav"));
        Assert.NotNull(Open("bozuk.mp3"));
        Assert.Equal(PlayState.Stopped, engine.State);

        // Kayıt sonu bildirimi
        using var ended = new ManualResetEventSlim();
        engine.TrackEnded += _ => ended.Set();
        Assert.Null(Open("a.mp3"));
        engine.SeekTo(TimeSpan.FromHours(1));
        Assert.True(ended.Wait(4000));

        // Geçiş: biten parçanın üstüne, örnekleme hızı başka bile olsa sıradaki gelir; eskisinin bitişi ayrıca bildirilmez.
        engine.SetCrossfade(2000);
        int ends = 0;
        engine.TrackEnded += _ => ends++;
        using var ending = new ManualResetEventSlim();
        engine.TrackEnding += ending.Set;
        Assert.Null(Open("a.mp3"));
        engine.SeekTo(TimeSpan.FromHours(1));
        Assert.True(ending.Wait(4000));
        using (var opened = new ManualResetEventSlim())
        {
            engine.Play(Path.Combine(files.Folder, "a.m4a"), _ => opened.Set(), default, overlap: true);
            Assert.True(opened.Wait(4000));
        }
        Assert.Equal(PlayState.Playing, engine.State);
        Thread.Sleep(2000);
        Assert.Equal(0, ends);
        Assert.InRange(engine.Position.TotalSeconds, 1.5, 2.6);

        // Geçişin ortasında duraklatma, sürdürme ve durdurma
        engine.SeekTo(TimeSpan.FromHours(1)); ending.Reset();
        Assert.True(ending.Wait(4000));
        engine.Play(Path.Combine(files.Folder, "a.mp3"), _ => { }, default, overlap: true);
        Thread.Sleep(200); engine.Pause(); Thread.Sleep(700);
        Assert.Equal(PlayState.Paused, engine.State);
        TimeSpan held = engine.Position; engine.Resume(); Thread.Sleep(400);
        Assert.True(engine.Position > held);
        // Sıradaki dosya bozuksa çalan parça sürer.
        engine.Play(Path.Combine(files.Folder, "bozuk.mp3"), _ => { }, default, overlap: true); Thread.Sleep(300);
        Assert.Equal(PlayState.Playing, engine.State);
        engine.Stop(); Thread.Sleep(600);
        Assert.Equal(PlayState.Stopped, engine.State);
    }
}
