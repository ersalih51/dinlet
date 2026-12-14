namespace Dinlet.Core.Audio.Effects;

/// <summary>
/// Kulağın duyduğu ses yüksekliğini ölçer (ITU-R BS.1770 yöntemi, LUFS): 400 ms'lik parçalar, kulağın duyarlılığına göre
/// süzülmüş enerji. Sessiz parçalar ortalamaya katılmaz.
/// </summary>
internal sealed class LoudnessMeter
{
    public const double Silence = -70;
    private readonly int _channels, _hop;
    private readonly Biquad _shelf, _high;
    private readonly double[] _recent = new double[4];      // son dört 100 ms'nin enerjisi
    private readonly int[] _histogram = new int[160];       // yarım desibel aralıklarla -70..+10
    private double _energy;
    private int _frames, _hops;

    public LoudnessMeter(int rate, int channels)
    {
        _channels = channels;
        _hop = rate / 10;
        _shelf = Biquad.Shelf(rate, channels, Math.Min(1500, rate * 0.2), 4, low: false);
        _high = Biquad.HighPass(rate, channels, 38);
    }

    /// <summary>Son 400 ms'nin yüksekliği.</summary>
    public double Momentary { get; private set; } = Silence;

    /// <summary>Bir kare ekler; yeni bir ölçüm çıktıysa true döner.</summary>
    public bool Add(ReadOnlySpan<float> frame)
    {
        for (int c = 0; c < _channels; c++)
        {
            double v = _high.Next(_shelf.Next(frame[c], c), c);
            _energy += v * v;
        }
        if (++_frames < _hop) return false;
        _recent[_hops++ % 4] = _energy / _hop * (_channels == 1 ? 2 : 1); // tek kanallı kayıt iki hoparlörden duyulur
        _energy = 0;
        _frames = 0;
        if (_hops < 4) return false;
        Momentary = Math.Max(Silence, -0.691 + 10 * Math.Log10(_recent.Average() + 1e-12));
        if (Momentary > Silence) _histogram[Math.Clamp((int)((Momentary - Silence) * 2), 0, _histogram.Length - 1)]++;
        return true;
    }

    /// <summary>Şimdiye kadarki bütün kaydın yüksekliği; henüz ses yoksa null.</summary>
    public double? Integrated => Mean(0) is { } first ? Mean((int)Math.Max(0, (first - 10 - Silence) * 2)) : null;

    private double? Mean(int from)
    {
        double sum = 0;
        long count = 0;
        for (int i = from; i < _histogram.Length; i++)
        {
            sum += _histogram[i] * Math.Pow(10, (Silence + (i + 0.5) / 2) / 10);
            count += _histogram[i];
        }
        return count == 0 ? null : 10 * Math.Log10(sum / count);
    }

    /// <summary>
    /// Dosyanın farklı yerlerinden kısa parçalar okuyarak kaydın yüksekliğini tahmin eder. Çalan sesi bekletmez;
    /// dosyayı kendi ayrı çözücüsüyle açar.
    /// </summary>
    public static double? Estimate(string path, Func<bool> cancelled)
    {
        const int parts = 16;
        using IDecoder decoder = StereoDecoder.Wrap(Decoders.Open(path)); // çalarken de mono iki kanaldır
        var meter = new LoudnessMeter(decoder.SampleRate, decoder.Channels);
        var buffer = new float[decoder.SampleRate / 10 * decoder.Channels];
        double duration = decoder.Duration.TotalSeconds, length = Math.Min(2, duration / parts);
        for (int i = 0; i < parts; i++)
        {
            if (cancelled()) return null;
            decoder.Seek(TimeSpan.FromSeconds(duration * (i + 0.5) / parts - length / 2));
            for (int left = (int)(length * 10) + 1; left > 0; left--)
            {
                int read = decoder.Read(buffer);
                if (read <= 0) break;
                for (int f = 0; f + decoder.Channels <= read; f += decoder.Channels) meter.Add(buffer.AsSpan(f, decoder.Channels));
            }
        }
        return meter.Integrated;
    }
}

/// <summary>
/// Ses dengeleme. Kayıtlar arasında: bütün kayda tek ve sabit bir düzey uygulanır, kaydın kendi iniş çıkışları bozulmaz.
/// Kayıt içinde de: kısık konuşan da yüksek konuşan da benzer düzeyde duyulur.
/// </summary>
internal sealed class Leveler(int rate, int channels, bool within) : IEffect
{
    public const double Target = -16;
    private const double MaxBoost = 15, MaxCut = -15;
    private LoudnessMeter _meter = new(rate, channels);
    private double? _known;
    private double _wanted, _gain, _shortTerm = LoudnessMeter.Silence, _seconds;

    public void SetTrackLoudness(double loudness) { _known = loudness; Aim(); }

    public void NewTrack()
    {
        _meter = new LoudnessMeter(rate, channels);
        _known = null;
        _seconds = 0;
        _shortTerm = LoudnessMeter.Silence;
    }

    public void Process(Span<float> samples)
    {
        // Yeni kayda hızlı uyum, sonra fark edilmeyecek kadar yavaş değişim.
        bool settling = _seconds < 3;
        double up = settling ? 20 : within ? 4 : 1, down = settling ? 40 : within ? 12 : 3;
        for (int i = 0; i < samples.Length; i += channels)
        {
            if (_meter.Add(samples.Slice(i, channels))) Aim();
            _gain += Math.Clamp(_wanted - _gain, -down / rate, up / rate);
            float gain = (float)Math.Exp(_gain * 0.11512925464970228); // desibelden çarpana
            for (int c = 0; c < channels; c++) samples[i + c] *= gain;
        }
        _seconds += (double)samples.Length / channels / rate;
    }

    private void Aim()
    {
        if ((_known ?? _meter.Integrated) is not { } track || track < -60) return;
        double wanted = Target - track;
        if (within)
        {
            // Sözlerin arasındaki boşluk yükseltilmez; yoksa fon gürültüsü kabarır.
            double now = _meter.Momentary;
            if (now > Math.Max(-55, track - 22))
                _shortTerm = _shortTerm <= LoudnessMeter.Silence ? now : _shortTerm + (now - _shortTerm) * (now > _shortTerm ? 0.35 : 0.07);
            if (_shortTerm > LoudnessMeter.Silence) wanted = Target - _shortTerm;
        }
        _wanted = Math.Clamp(wanted, MaxCut, MaxBoost);
    }
}
