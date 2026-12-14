namespace Dinlet.Core.Audio.Effects;

/// <summary>Belirli aralıklarla, her seferinde biraz daha kısık ve boğuk yinelenen yankı.</summary>
internal sealed class Echo : IEffect
{
    private readonly float[] _line;
    private readonly float[] _damped;
    private readonly int _channels;
    private readonly float _feedback, _wet, _tone;
    private int _position;

    public Echo(int rate, int channels, int kind)
    {
        (int ms, _feedback, _wet) = kind switch
        {
            1 => (170, 0.25f, 0.32f),
            2 => (330, 0.35f, 0.36f),
            3 => (600, 0.42f, 0.38f),
            _ => (1000, 0.5f, 0.42f),
        };
        _channels = channels;
        _line = new float[rate * ms / 1000 * channels];
        _damped = new float[channels];
        _tone = (float)(1 - Math.Exp(-2 * Math.PI * 4000 / rate));
    }

    public void Process(Span<float> samples)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            int c = i % _channels;
            _damped[c] += (_line[_position] - _damped[c]) * _tone;
            if (Math.Abs(_damped[c]) < 1e-15f) _damped[c] = 0;
            float echo = _damped[c];
            _line[_position] = samples[i] + echo * _feedback;
            samples[i] += echo * _wet;
            if (++_position == _line.Length) _position = 0;
        }
    }
}

/// <summary>
/// Kapalı mekân yankılanması (Schroeder ve Moorer yapısı): birbirinden farklı uzunlukta sekiz geri beslemeli gecikme
/// duvarlardan dönen sesi, ardındaki dört süzgeç yoğunluğu verir. İki kulak için uzunluklar azıcık farklıdır.
/// </summary>
internal sealed class Reverb : IEffect
{
    private static readonly int[] CombLengths = [1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617], DiffuserLengths = [556, 441, 341, 225];
    private readonly int _channels;
    private readonly float[] _before;
    private readonly Comb[][] _combs;
    private readonly Diffuser[][] _diffusers;
    private readonly float _wet, _dry;
    private int _position;

    public Reverb(int rate, int channels, int room)
    {
        (float feedback, float damping, _wet, int beforeMs) = room switch
        {
            1 => (0.72f, 0.45f, 0.22f, 5),
            2 => (0.82f, 0.35f, 0.26f, 15),
            3 => (0.89f, 0.28f, 0.30f, 28),
            _ => (0.945f, 0.2f, 0.36f, 40),
        };
        _dry = 1 - _wet * 0.4f;
        _channels = channels;
        _before = new float[Math.Max(1, rate * beforeMs / 1000)];
        int Scale(int samples, int channel) => (int)((samples + channel * 23L) * rate / 44100);
        _combs = [.. Enumerable.Range(0, channels).Select(c => CombLengths.Select(l => new Comb(Scale(l, c), feedback, damping)).ToArray())];
        _diffusers = [.. Enumerable.Range(0, channels).Select(c => DiffuserLengths.Select(l => new Diffuser(Scale(l, c))).ToArray())];
    }

    public void Process(Span<float> samples)
    {
        for (int i = 0; i < samples.Length; i += _channels)
        {
            float input = 0;
            for (int c = 0; c < _channels; c++) input += samples[i + c];
            (input, _before[_position]) = (_before[_position], input / _channels * 0.12f);
            if (++_position == _before.Length) _position = 0;
            for (int c = 0; c < _channels; c++)
            {
                float sum = 0;
                foreach (Comb comb in _combs[c]) sum += comb.Next(input);
                foreach (Diffuser diffuser in _diffusers[c]) sum = diffuser.Next(sum);
                samples[i + c] = samples[i + c] * _dry + sum * _wet;
            }
        }
    }

    private sealed class Comb(int length, float feedback, float damping)
    {
        private readonly float[] _line = new float[length];
        private int _position;
        private float _low;

        public float Next(float input)
        {
            float output = _line[_position];
            _low = output * (1 - damping) + _low * damping;
            if (Math.Abs(_low) < 1e-15f) _low = 0;
            _line[_position] = input + _low * feedback;
            if (++_position == _line.Length) _position = 0;
            return output;
        }
    }

    private sealed class Diffuser(int length)
    {
        private readonly float[] _line = new float[length];
        private int _position;

        public float Next(float input)
        {
            float delayed = _line[_position], stored = input + delayed * 0.5f;
            _line[_position] = Math.Abs(stored) < 1e-15f ? 0 : stored;
            if (++_position == _line.Length) _position = 0;
            return delayed - input;
        }
    }
}
