using Dinlet.Core;
using Dinlet.Core.Audio;
using Dinlet.Core.Audio.Effects;
using Xunit.Abstractions;

namespace Dinlet.Tests;

public class EffectTests(ITestOutputHelper log)
{
    private const int Rate = 48000;

    private static float[] Sine(double hz, double seconds, double level = 0.1, bool opposite = false) =>
        [.. Enumerable.Range(0, (int)(Rate * seconds) * 2).Select(i =>
            (float)(level * Math.Sin(2 * Math.PI * hz * (i / 2) / Rate)) * (opposite && i % 2 == 1 ? -1 : 1))];

    private static float[] Noise(double seconds, double level, int seed = 1)
    {
        var random = new Random(seed);
        return [.. Enumerable.Range(0, (int)(Rate * seconds) * 2).Select(_ => (float)(level * (random.NextDouble() * 2 - 1)))];
    }

    private static float[] Run(EffectSettings settings, float[] input)
    {
        var chain = new EffectChain(Rate, 2);
        chain.Apply(settings);
        float[] output = [.. input];
        for (int i = 0; i < output.Length; i += 960) chain.Process(output.AsSpan(i, Math.Min(960, output.Length - i)));
        return output;
    }

    private static double Db(ReadOnlySpan<float> a)
    {
        double sum = 0;
        foreach (float v in a) sum += (double)v * v;
        return 10 * Math.Log10(sum / a.Length + 1e-20);
    }

    /// <summary>Kazanç, ilk saniye sayılmadan.</summary>
    private static double Gain(EffectSettings s, double hz, bool opposite = false)
    {
        float[] input = Sine(hz, 2, 0.05, opposite), output = Run(s, input);
        return Db(output.AsSpan(Rate * 2)) - Db(input.AsSpan(Rate * 2));
    }

    [Fact]
    public void Efektler_kapaliyken_ses_hic_degismez()
    {
        float[] input = Noise(1, 0.9);
        Assert.Equal(input, Run(new EffectSettings(), input));
        Assert.Equal(input, Run(new EffectSettings { Equalizer = "olmayan" }, input));
        Assert.False(new EffectSettings().AnyOn());
        var all = new EffectSettings { Bass = 1, Mono = true, Equalizer = "rock", Echo = 2 };
        Assert.True(all.AnyOn());
        all.TurnOff();
        Assert.Equal(input, Run(all, input));
    }

    [Fact]
    public void Ekolayzer_yalniz_istenen_bandi_degistirir()
    {
        var bands = new int[10];
        bands[5] = -12;
        var s = new EffectSettings { Equalizer = EffectSettings.EqualizerCustom, CustomBands = bands };
        Assert.Equal(-12, Gain(s, 1000), 0.2);
        Assert.Equal(0, Gain(s, 60), 0.2);
        Assert.Equal(0, Gain(s, 12000), 0.2);
        foreach (EqualizerPreset preset in EffectSettings.Presets)
        {
            Assert.Equal(10, preset.Bands.Length);
            double[] gains = [.. EffectSettings.BandFrequencies.Select(f => Gain(new EffectSettings { Equalizer = preset.Id }, f))];
            log.WriteLine($"{preset.Name,-15} {string.Join(' ', gains.Select(g => g.ToString("0.0").PadLeft(6)))}");
            Assert.All(gains, g => Assert.InRange(g, -20, 12));
        }
    }

    [Fact]
    public void Bas_stereo_ve_mono_dogru_calisir()
    {
        double[] low = [.. new[] { 1, 2, 3 }.Select(b => Gain(new EffectSettings { Bass = b }, 50) - Gain(new EffectSettings { Bass = b }, 3000))];
        log.WriteLine("bas farkı " + string.Join(" / ", low.Select(v => v.ToString("0.0"))));
        Assert.True(low[0] > 3 && low[1] > low[0] + 2 && low[2] > low[1] + 2);

        Assert.Equal(0, Gain(new EffectSettings { Width = 3 }, 1000), 0.01);                    // ortadaki ses değişmez
        Assert.InRange(Gain(new EffectSettings { Width = 2 }, 2000, opposite: true), 5, 7);     // yanlar açılır
        Assert.InRange(Gain(new EffectSettings { Width = 3 }, 40, opposite: true), -1, 2);      // bas yerinde kalır

        Assert.True(Db(Run(new EffectSettings { Mono = true }, Sine(500, 1, 0.5, opposite: true))) < -100);
        float[] left = Sine(500, 1);
        for (int i = 1; i < left.Length; i += 2) left[i] = 0;
        float[] mono = Run(new EffectSettings { Mono = true }, left);
        for (int i = 0; i < mono.Length; i += 2) Assert.Equal(mono[i], mono[i + 1]);
    }

    [Fact]
    public void Ses_hicbir_zaman_tasmaz()
    {
        // En yüksek sesli kayıt, bütün efektler sonuna kadar açık.
        var s = new EffectSettings { Equalizer = "ozel", CustomBands = [.. Enumerable.Repeat(12, 10)], Bass = 3, Width = 3, Echo = 4, Reverb = 4, Leveling = 2 };
        float[] output = Run(s, [.. Noise(3, 1), .. Sine(60, 2, 1), .. new float[Rate], .. Noise(2, 1)]);
        log.WriteLine($"en yüksek tepe {output.Max(Math.Abs):0.0000}");
        Assert.True(output.Max(Math.Abs) <= 0.9701);
        Assert.True(Db(output.AsSpan(0, Rate * 4)) > -12);
    }

    [Theory]
    [InlineData(0, 1)] [InlineData(0, 2)] [InlineData(0, 3)] [InlineData(0, 4)]
    [InlineData(1, 0)] [InlineData(2, 0)] [InlineData(3, 0)] [InlineData(4, 0)]
    public void Yanki_ve_ortam_kuyrugu_soner(int echo, int reverb)
    {
        float[] input = new float[Rate * 2 * 12];
        Noise(0.1, 0.5).CopyTo(input, 0);
        float[] output = Run(new EffectSettings { Echo = echo, Reverb = reverb }, input);
        double At(double second) => Db(output.AsSpan((int)(second * Rate) * 2, Rate / 5 * 2));
        double fall = Enumerable.Range(2, 110).Select(i => i / 10.0).First(t => At(t) < -70);
        log.WriteLine($"yankı {echo} ortam {reverb}: ses sırasında {At(0):0}, 0,3 sn sonra {At(0.3):0} dB, {fall:0.0} saniyede söndü");
        Assert.InRange(At(echo > 0 ? new[] { 0, 0.17, 0.33, 0.6, 1.0 }[echo] : 0.15), -45, -12);
        Assert.True(At(11.5) < -90);
    }

    [Fact]
    public void Efekt_acilip_kapanirken_cit_sesi_olmaz()
    {
        var chain = new EffectChain(Rate, 2);
        EffectSettings[] steps = [new() { Equalizer = "bas" }, new() { Equalizer = "tiz" }, new() { Equalizer = "tiz", Reverb = 3 }, new() { Reverb = 3, Mono = true },
            new() { Noise = 2 }, new() { Noise = 2, Leveling = 1 }, new(), new() { Echo = 2, Width = 3, Bass = 3 }, new()];
        float[] a = Sine(200, 0.4 * (steps.Length + 1), 0.3);
        int block = 480 * 2, per = (int)(0.4 * Rate) * 2 / block;
        for (int i = 0; i * block < a.Length; i++)
        {
            if (i % per == 0 && i > 0 && i / per <= steps.Length) chain.Apply(steps[i / per - 1]);
            chain.Process(a.AsSpan(i * block, Math.Min(block, a.Length - i * block)));
        }
        float jump = 0;
        for (int i = 2; i < a.Length; i++) jump = Math.Max(jump, Math.Abs(a[i] - a[i - 2]));
        log.WriteLine($"en büyük adım {jump:0.0000}; 200 Hz sinüsün kendi adımı {0.3 * 2 * Math.PI * 200 / Rate:0.0000}");
        Assert.InRange(jump, 0.005f, 0.035f);
        Assert.False(chain.Active);
    }

    [Fact]
    public void Dengeleme_kisik_ve_yuksek_kayitlari_esitler()
    {
        double Level(double input, int mode)
        {
            float[] output = Run(new EffectSettings { Leveling = mode }, Noise(8, input));
            var meter = new LoudnessMeter(Rate, 2);
            for (int i = Rate * 10; i < output.Length; i += 2) meter.Add(output.AsSpan(i, 2));
            return meter.Integrated!.Value;
        }
        foreach (int mode in new[] { 1, 2 })
        {
            double quiet = Level(0.05, mode), loud = Level(0.6, mode);
            log.WriteLine($"kip {mode}: kısık {quiet:0.0}, yüksek {loud:0.0} LUFS");
            Assert.Equal(Leveler.Target, quiet, 1.0);
            Assert.Equal(Leveler.Target, loud, 1.0);
        }
        // Tek kayıtta kısık ve yüksek bölüm: 1. kip farkı korur, 2. kip azaltır.
        float[] mixed = [.. Noise(10, 0.4), .. Noise(10, 0.06)];
        double Difference(int mode)
        {
            float[] o = Run(new EffectSettings { Leveling = mode }, mixed);
            return Db(o.AsSpan(Rate * 12, Rate * 6)) - Db(o.AsSpan(Rate * 32, Rate * 6));
        }
        log.WriteLine($"bölümler arası fark: kapalı {Difference(0):0.0}, parçalar arası {Difference(1):0.0}, parça içinde {Difference(2):0.0} dB");
        Assert.InRange(Difference(1), 13, 17);
        Assert.True(Difference(2) < 4);
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void Gurultu_azalir_konusma_kalir(int level)
    {
        // Konuşma gibi aralıklı ses: 0,35 sn ses, 0,25 sn boşluk; üstünde sürekli hışırtı.
        float[] hiss = Noise(12, 0.02), voice = new float[hiss.Length];
        for (int i = 0; i < voice.Length; i++)
        {
            double t = i / 2 / (double)Rate, cycle = t % 0.6;
            if (cycle > 0.35) continue;
            double shape = Math.Sin(Math.PI * cycle / 0.35);
            for (int h = 1; h <= 12; h++) voice[i] += (float)(0.12 / h * shape * Math.Sin(2 * Math.PI * 140 * h * t));
        }
        float[] output = Run(new EffectSettings { Noise = level }, [.. hiss.Zip(voice, (a, b) => a + b)]);
        const int delay = 2048;
        double gapBefore = 0, gapAfter = 0, kept = 0, original = 0;
        for (int i = Rate * 8; i < voice.Length - delay * 2; i++)
        {
            double cycle = i / 2 / (double)Rate % 0.6;
            float o = output[i + delay * 2];
            if (cycle is > 0.42 and < 0.55) { gapBefore += hiss[i] * hiss[i]; gapAfter += o * o; }
            if (cycle < 0.35) { kept += o * voice[i]; original += voice[i] * voice[i]; }
        }
        double reduced = 10 * Math.Log10(gapBefore / gapAfter), speech = 20 * Math.Log10(kept / original);
        log.WriteLine($"düzey {level}: gürültü {reduced:0.0} dB azaldı, konuşma {speech:0.0} dB değişti");
        Assert.InRange(reduced, level * 5, 30);
        Assert.InRange(speech, -1.5, 0.5);
    }

    [Fact]
    public void Butun_efektler_islemciyi_yormaz()
    {
        var s = new EffectSettings { Equalizer = "rock", Bass = 3, Width = 3, Echo = 4, Reverb = 4, Noise = 3, Leveling = 2 };
        Run(s, Noise(1, 0.3));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Run(s, Noise(20, 0.3));
        log.WriteLine($"20 saniyelik ses {clock.ElapsedMilliseconds} ms'de işlendi");
        Assert.True(clock.ElapsedMilliseconds < 8000);
    }
}
