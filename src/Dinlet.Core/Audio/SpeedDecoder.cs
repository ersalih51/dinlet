using SoundTouch;

namespace Dinlet.Core.Audio;

/// <summary>
/// Sesi inceltmeden ya da kalınlaştırmadan hızlandırır ve yavaşlatır. Hız 1 iken örnekler hiç dokunulmadan geçer.
/// </summary>
internal sealed class SpeedDecoder(IDecoder inner) : IDecoder
{
    private SoundTouchProcessor? _processor;
    private double _speed = 1;
    private float[] _input = [];
    private TimeSpan _origin;       // işleyici başladığında kaydın neresindeydik
    private long _output;           // o zamandan beri verilen kare
    private bool _flushed;

    public int SampleRate => inner.SampleRate;
    public int Channels => inner.Channels;
    public TimeSpan Duration => inner.Duration;
    public bool IsLive => inner.IsLive;
    public string? StreamTitle => inner.StreamTitle;
    public double Speed => _speed;

    public TimeSpan Position
    {
        get
        {
            if (_processor is null) return inner.Position;
            TimeSpan at = _origin + TimeSpan.FromSeconds(_output * _speed / SampleRate);
            return at < Duration ? at : Duration;
        }
    }

    /// <summary>Hızı değiştirir ve verilen yerden sürdürür. Canlı yayın hızlandırılamaz.</summary>
    public void Restart(double speed, TimeSpan position)
    {
        _speed = IsLive ? 1 : speed;
        Seek(position);
    }

    public void Seek(TimeSpan position)
    {
        inner.Seek(position);
        _processor = null;
        if (_speed == 1) return;
        _processor = new SoundTouchProcessor { SampleRate = SampleRate, Channels = Channels, Tempo = _speed };
        _input = new float[2048 * Channels];
        _origin = inner.Position;
        _output = 0;
        _flushed = false;
    }

    public int Read(Span<float> buffer)
    {
        if (_processor is null) return inner.Read(buffer);
        int done = 0, wanted = buffer.Length / Channels;
        while (done < wanted)
        {
            int got = _processor.ReceiveSamples(buffer[(done * Channels)..], wanted - done);
            if (got > 0) { done += got; continue; }
            if (_flushed) break;
            int read = inner.Read(_input) / Channels;
            if (read > 0) _processor.PutSamples(_input.AsSpan(0, read * Channels), read);
            else { _processor.Flush(); _flushed = true; }
        }
        _output += done;
        return done * Channels;
    }

    public void WaitForExactDuration() => inner.WaitForExactDuration();
    public void Dispose() => inner.Dispose();
}
