namespace Dinlet.Core.Audio.Effects;

/// <summary>İkinci derece süzgeç (RBJ formülleri). Her kanal için ayrı bellek tutar.</summary>
internal sealed class Biquad
{
    private readonly double _b0, _b1, _b2, _a1, _a2;
    private readonly double[] _z1, _z2;

    private Biquad(int channels, double b0, double b1, double b2, double a0, double a1, double a2)
    {
        (_b0, _b1, _b2, _a1, _a2) = (b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0);
        _z1 = new double[channels];
        _z2 = new double[channels];
    }

    /// <summary>Verilen frekansın çevresini yükseltir ya da alçaltır.</summary>
    public static Biquad Peak(int rate, int channels, double frequency, double q, double decibels)
    {
        double a = Math.Pow(10, decibels / 40), w = 2 * Math.PI * frequency / rate, alpha = Math.Sin(w) / (2 * q), cos = Math.Cos(w);
        return new(channels, 1 + alpha * a, -2 * cos, 1 - alpha * a, 1 + alpha / a, -2 * cos, 1 - alpha / a);
    }

    /// <summary>Frekansın altını (low) ya da üstünü yükseltir.</summary>
    public static Biquad Shelf(int rate, int channels, double frequency, double decibels, bool low)
    {
        double a = Math.Pow(10, decibels / 40), w = 2 * Math.PI * frequency / rate, cos = Math.Cos(w);
        double beta = 2 * Math.Sqrt(a) * Math.Sin(w) / Math.Sqrt(2), s = low ? 1 : -1;
        return new(channels,
            a * (a + 1 - s * (a - 1) * cos + beta), s * 2 * a * (a - 1 - s * (a + 1) * cos), a * (a + 1 - s * (a - 1) * cos - beta),
            a + 1 + s * (a - 1) * cos + beta, -s * 2 * (a - 1 + s * (a + 1) * cos), a + 1 + s * (a - 1) * cos - beta);
    }

    public static Biquad HighPass(int rate, int channels, double frequency)
    {
        double w = 2 * Math.PI * frequency / rate, alpha = Math.Sin(w) / Math.Sqrt(2), cos = Math.Cos(w);
        return new(channels, (1 + cos) / 2, -(1 + cos), (1 + cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
    }

    public double Next(double x, int channel)
    {
        double y = _b0 * x + _z1[channel];
        _z1[channel] = _b1 * x - _a1 * y + _z2[channel] + 1e-30; // çok küçük sayılar işlemciyi yavaşlatmasın
        _z2[channel] = _b2 * x - _a2 * y;
        return y;
    }
}

internal sealed class Mono(int channels) : IEffect
{
    public void Process(Span<float> samples)
    {
        for (int i = 0; i < samples.Length; i += channels)
        {
            float sum = 0;
            for (int c = 0; c < channels; c++) sum += samples[i + c];
            samples.Slice(i, channels).Fill(sum / channels);
        }
    }
}

/// <summary>On bantlı ekolayzer. Yükseltilen bant sesi taşırmasın diye genel düzey yükseltmenin yarısı kadar kısılır.</summary>
internal sealed class Equalizer : IEffect
{
    private readonly Biquad[] _filters;
    private readonly int _channels;
    private readonly double _gain;

    public Equalizer(int rate, int channels, int[] bands)
    {
        _channels = channels;
        _gain = Math.Pow(10, -Math.Max(0, bands.Max()) / 40.0);
        _filters = [.. bands.Select((db, i) => (Db: db, Frequency: EffectSettings.BandFrequencies[i]))
            .Where(b => b.Db != 0 && b.Frequency < rate * 0.45)
            .Select(b => Biquad.Peak(rate, channels, b.Frequency, 1.2, b.Db))];
    }

    public void Process(Span<float> samples)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            double v = samples[i] * _gain;
            foreach (Biquad filter in _filters) v = filter.Next(v, i % _channels);
            samples[i] = (float)v;
        }
    }
}

internal sealed class BassBoost(int rate, int channels, int level) : IEffect
{
    private static readonly double[] Decibels = [0, 4, 7, 10];
    private readonly Biquad _shelf = Biquad.Shelf(rate, channels, 110, Decibels[level], low: true);
    private readonly Biquad _rumble = Biquad.HighPass(rate, channels, 25); // duyulmayan titreşim hoparlörü zorlamasın
    private readonly double _gain = Math.Pow(10, -Decibels[level] / 60);

    public void Process(Span<float> samples)
    {
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (float)(_rumble.Next(_shelf.Next(samples[i], i % channels), i % channels) * _gain);
    }
}

/// <summary>Sol ve sağ kanalın farkını büyütür. Bas ortada kalır; iki kanalı aynı olan kayıt değişmez.</summary>
internal sealed class StereoWidener(int rate, int level) : IEffect
{
    private readonly Biquad _high = Biquad.HighPass(rate, 1, 200);
    private readonly double _amount = level switch { 1 => 0.5, 2 => 1, _ => 1.7 };

    public void Process(Span<float> samples)
    {
        for (int i = 0; i + 1 < samples.Length; i += 2)
        {
            double side = (samples[i] - samples[i + 1]) / 2.0, extra = _high.Next(side, 0) * _amount;
            samples[i] += (float)extra;
            samples[i + 1] -= (float)extra;
        }
    }
}

/// <summary>
/// Taşmayı önler. Sesi çok kısa bir süre geciktirip gelecek tepeyi önceden görür ve kazancı yumuşakça indirir;
/// çıkış hiçbir zaman sınırı aşmaz, ses cızırdamaz.
/// </summary>
internal sealed class Limiter : IEffect
{
    private const float Ceiling = 0.97f;
    private readonly int _channels, _window;
    private readonly float[] _delay;
    private readonly double[] _minima, _smooth;     // son penceredeki kazançlar (halka)
    private readonly long[] _minimaTime;
    private readonly double _release;
    private int _head, _count;
    private long _time;
    private double _envelope = 1, _sum;

    public Limiter(int rate, int channels)
    {
        _channels = channels;
        _window = Math.Max(8, rate * 5 / 1000);
        _delay = new float[_window * channels];
        _minima = new double[_window + 1];
        _minimaTime = new long[_window + 1];
        _smooth = new double[_window];
        Array.Fill(_smooth, 1.0);
        _sum = _window;
        _release = 1 - Math.Exp(-1.0 / (rate * 0.15));
    }

    public int Latency => _window - 1;

    public void Process(Span<float> samples)
    {
        for (int i = 0; i < samples.Length; i += _channels, _time++)
        {
            float peak = 0;
            for (int c = 0; c < _channels; c++) peak = Math.Max(peak, Math.Abs(samples[i + c]));
            double wanted = peak > Ceiling ? Ceiling / peak : 1;

            // Penceredeki en küçük kazanç: sırası gelmeyen büyükler kuyruktan atılır.
            int size = _minima.Length;
            while (_count > 0 && _minima[(_head + _count - 1) % size] >= wanted) _count--;
            _minima[(_head + _count) % size] = wanted;
            _minimaTime[(_head + _count++) % size] = _time;
            if (_minimaTime[_head] <= _time - _window) { _head = (_head + 1) % size; _count--; }

            _envelope = Math.Min(_minima[_head], _envelope + (1 - _envelope) * _release);
            if (_envelope > 0.999999) _envelope = _minima[_head];
            int slot = (int)(_time % _window);
            _sum += _envelope - _smooth[slot];
            _smooth[slot] = _envelope;
            float gain = (float)Math.Min(1, _sum / _window);

            int oldest = (int)((_time + 1) % _window) * _channels, now = slot * _channels;
            for (int c = 0; c < _channels; c++)
            {
                _delay[now + c] = samples[i + c];
                samples[i + c] = _delay[oldest + c] * gain;
            }
        }
    }
}
