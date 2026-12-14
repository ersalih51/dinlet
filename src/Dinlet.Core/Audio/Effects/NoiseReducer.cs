namespace Dinlet.Core.Audio.Effects;

/// <summary>
/// Gürültü azaltma. Ses kısa parçalar halinde frekanslarına ayrılır; her frekansta son birkaç saniyenin en sessiz anı
/// sürekli gürültü (hışırtı, uğultu) sayılır ve gürültüye yakın olan yerler kısılır. Konuşma kayıtları içindir.
/// </summary>
internal sealed class NoiseReducer : IEffect
{
    private const int Subwindows = 8;
    private readonly int _channels, _size, _hop;
    private readonly float[] _window, _input, _output;
    private readonly float[][] _re, _im;
    private readonly double[] _power, _smooth, _previous, _gain, _currentMin;
    private readonly double[][] _minima;
    private readonly double _floor, _over;
    private readonly int _subwindowHops;
    private readonly Fft _fft;
    private int _filled, _hops;

    public NoiseReducer(int rate, int channels, int level)
    {
        _channels = channels;
        _size = rate <= 24000 ? 1024 : rate <= 50000 ? 2048 : rate <= 100000 ? 4096 : 8192;
        _hop = _size / 4;
        (double decibels, _over) = level switch { 1 => (9, 1.0), 2 => (16, 1.5), _ => (26, 2.2) };
        _floor = Math.Pow(10, -decibels / 20);
        _fft = new Fft(_size);
        _window = [.. Enumerable.Range(0, _size).Select(i => (float)Math.Sqrt(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / _size)))];
        _input = new float[_size * channels];
        _output = new float[_size * channels];
        int pairs = (channels + 1) / 2, bins = _size / 2 + 1;
        _re = [.. Enumerable.Range(0, pairs).Select(_ => new float[_size])];
        _im = [.. Enumerable.Range(0, pairs).Select(_ => new float[_size])];
        _power = new double[bins]; _smooth = new double[bins]; _previous = new double[bins];
        _gain = new double[bins]; _currentMin = new double[bins];
        _minima = [.. Enumerable.Range(0, Subwindows).Select(_ => new double[bins])];
        _subwindowHops = Math.Max(1, (int)(3.0 * rate / _hop / Subwindows)); // en sessiz an üç saniye içinde aranır
        NewTrack();
    }

    public int Latency => _size;

    public void NewTrack()
    {
        _hops = 0;
        Array.Fill(_currentMin, double.MaxValue);
        foreach (double[] m in _minima) Array.Fill(m, double.MaxValue);
        Array.Clear(_previous);
    }

    public void Process(Span<float> samples)
    {
        int start = (_size - _hop) * _channels;
        for (int i = 0; i < samples.Length; i++)
        {
            _input[start + _filled] = samples[i];
            samples[i] = _output[_filled];
            if (++_filled < _hop * _channels) continue;
            _filled = 0;
            Transform();
        }
    }

    private void Transform()
    {
        // Önceki çıkış okundu; kuyruğu kaydır, yeni parçayı üstüne ekle.
        Array.Copy(_output, _hop * _channels, _output, 0, _output.Length - _hop * _channels);
        Array.Clear(_output, _output.Length - _hop * _channels, _hop * _channels);

        // İki kanal tek dönüşüme sığar: biri gerçel, öteki sanal kısımda. Kazanç ikisine de aynı uygulanır.
        Array.Clear(_power);
        for (int p = 0; p < _re.Length; p++)
        {
            float[] re = _re[p], im = _im[p];
            bool pair = 2 * p + 1 < _channels;
            for (int i = 0; i < _size; i++)
            {
                re[i] = _input[i * _channels + 2 * p] * _window[i];
                im[i] = pair ? _input[i * _channels + 2 * p + 1] * _window[i] : 0;
            }
            _fft.Run(re, im, inverse: false);
            for (int k = 0; k < _power.Length; k++)
            {
                int mirror = (_size - k) % _size;
                _power[k] += ((double)re[k] * re[k] + (double)im[k] * im[k] + (double)re[mirror] * re[mirror] + (double)im[mirror] * im[mirror]) / 2;
            }
        }
        Array.Copy(_input, _hop * _channels, _input, 0, _input.Length - _hop * _channels);

        UpdateGain();
        for (int p = 0; p < _re.Length; p++)
        {
            float[] re = _re[p], im = _im[p];
            for (int k = 0; k < _size; k++)
            {
                float g = (float)_gain[k <= _size / 2 ? k : _size - k];
                re[k] *= g;
                im[k] *= g;
            }
            _fft.Run(re, im, inverse: true);
            for (int i = 0; i < _size; i++)
            {
                float w = _window[i] * 0.5f; // dörtte bir adımla üst üste binen pencerelerin toplamı ikidir
                _output[i * _channels + 2 * p] += re[i] * w;
                if (2 * p + 1 < _channels) _output[i * _channels + 2 * p + 1] += im[i] * w;
            }
        }
    }

    private void UpdateGain()
    {
        bool first = _hops == 0, rotate = ++_hops % _subwindowHops == 0;
        int slot = _hops / _subwindowHops % Subwindows;
        double trust = Math.Clamp((_hops - 4) / 24.0, 0, 1); // ilk anlarda ölçüm yetersiz; efekt yavaşça devreye girer
        for (int k = 0; k < _power.Length; k++)
        {
            double power = _power[k] + 1e-12;
            _smooth[k] = first ? power : _smooth[k] * 0.85 + power * 0.15;
            _currentMin[k] = Math.Min(_currentMin[k], _smooth[k]);
            double minimum = _currentMin[k];
            for (int m = 0; m < Subwindows; m++) minimum = Math.Min(minimum, _minima[m][k]);
            if (rotate) { _minima[slot][k] = _currentMin[k]; _currentMin[k] = _smooth[k]; }

            double noise = minimum * 1.9 * _over; // en sessiz an, ortalama gürültüden hep düşüktür
            double instant = Math.Max(0, power / noise - 1);
            double expected = first ? instant : 0.96 * _previous[k] / noise + 0.04 * instant;
            double gain = expected / (1 + expected);
            _previous[k] = gain * gain * power;
            _gain[k] = 1 + (Math.Max(_floor, gain) - 1) * trust;
        }
        // Yan yana frekansları yumuşatmak, tek tek kalan cıvıltıları ("müzikal gürültü") azaltır.
        double left = _gain[0];
        for (int k = 1; k < _gain.Length - 1; k++)
        {
            double middle = _gain[k];
            _gain[k] = (left + 2 * middle + _gain[k + 1]) / 4;
            left = middle;
        }
    }
}

/// <summary>Hızlı Fourier dönüşümü; uzunluk ikinin kuvvetidir.</summary>
internal sealed class Fft
{
    private readonly int _size;
    private readonly int[] _order;
    private readonly float[] _cos, _sin;

    public Fft(int size)
    {
        _size = size;
        int bits = System.Numerics.BitOperations.Log2((uint)size);
        _order = new int[size];
        for (int i = 0; i < size; i++)
            for (int b = 0; b < bits; b++) _order[i] |= (i >> b & 1) << (bits - 1 - b);
        _cos = [.. Enumerable.Range(0, size / 2).Select(i => (float)Math.Cos(2 * Math.PI * i / size))];
        _sin = [.. Enumerable.Range(0, size / 2).Select(i => (float)Math.Sin(2 * Math.PI * i / size))];
    }

    /// <summary>Yerinde dönüştürür. Ters dönüşüm sonucu uzunluğa böler.</summary>
    public void Run(float[] re, float[] im, bool inverse)
    {
        for (int i = 0; i < _size; i++)
        {
            int j = _order[i];
            if (j > i) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        float sign = inverse ? 1 : -1;
        for (int half = 1; half < _size; half *= 2)
        {
            int step = _size / (2 * half);
            for (int block = 0; block < _size; block += 2 * half)
                for (int i = 0, t = 0; i < half; i++, t += step)
                {
                    int a = block + i, b = a + half;
                    float wr = _cos[t], wi = sign * _sin[t];
                    float xr = re[b] * wr - im[b] * wi, xi = re[b] * wi + im[b] * wr;
                    re[b] = re[a] - xr; im[b] = im[a] - xi;
                    re[a] += xr; im[a] += xi;
                }
        }
        if (!inverse) return;
        float scale = 1f / _size;
        for (int i = 0; i < _size; i++) { re[i] *= scale; im[i] *= scale; }
    }
}
