namespace Dinlet.Core.Audio;

/// <summary>
/// İnternetten gelen sesi önden okuyup biriktirir. Ağ yavaşlayınca ses kartı bekletilmez: sessizlik verilir,
/// yeterince ses birikince çalma kendiliğinden sürer.
/// </summary>
internal sealed class BufferedDecoder : IDecoder
{
    private const int AheadSeconds = 12, BehindSeconds = 1, StartSeconds = 1, GiveUpSeconds = 25;

    private readonly IDecoder _inner;
    private readonly object _gate = new();
    private readonly float[] _ring;
    private readonly long _behind;
    private long _read, _written, _oldest;  // halkadaki yerler, kare olarak sürekli artar
    private TimeSpan _origin;               // _read = 0 iken kaydın neresindeydik
    private TimeSpan? _seek;
    private bool _waiting = true, _ended, _stop;
    private Exception? _error;
    private long _silentFrames;
    private bool _fadeIn;                   // sessizlikten sonra ses yumuşak açılsın

    public BufferedDecoder(IDecoder inner)
    {
        _inner = inner;
        SampleRate = inner.SampleRate;
        Channels = inner.Channels;
        Duration = inner.Duration;
        _origin = inner.Position;
        _behind = BehindSeconds * SampleRate;
        _ring = new float[(AheadSeconds + BehindSeconds) * SampleRate * Channels];
        new Thread(Fill) { IsBackground = true, Name = "Dinlet ağ tamponu" }.Start();
    }

    public int SampleRate { get; }
    public int Channels { get; }
    public TimeSpan Duration { get; }
    public bool IsLive => Duration <= TimeSpan.Zero;
    public string? StreamTitle => _inner.StreamTitle;
    public TimeSpan Position { get { lock (_gate) return _seek ?? _origin + Time(_read); } }

    private TimeSpan Time(long frames) => TimeSpan.FromSeconds((double)frames / SampleRate);
    private long Capacity => _ring.Length / Channels;

    public void Seek(TimeSpan position)
    {
        if (IsLive) return;
        lock (_gate)
        {
            // Gidilecek yer zaten bellekteyse ağa hiç gidilmez.
            long frame = (long)((position - _origin).TotalSeconds * SampleRate);
            if (_seek is null && frame >= _oldest && frame <= _written)
            {
                _read = frame;
                _waiting = false;
            }
            else
            {
                _seek = position;
                _read = _written = _oldest = 0;
                _waiting = true;
                _ended = false;
                _error = null;
            }
            _silentFrames = 0;
            Monitor.PulseAll(_gate);
        }
    }

    public int Read(Span<float> buffer)
    {
        int wanted = buffer.Length / Channels;
        lock (_gate)
        {
            long ready = _written - _read;
            if (_ended && ready == 0) return _error is null ? 0 : throw new IOException("Bağlantı kesildi", _error);
            if (_waiting && (ready >= StartSeconds * SampleRate || _ended)) _waiting = false;
            int frames = _waiting ? 0 : (int)Math.Min(wanted, ready);
            for (int done = 0; done < frames;)
            {
                int at = (int)(_read % Capacity), part = (int)Math.Min(frames - done, Capacity - at);
                _ring.AsSpan(at * Channels, part * Channels).CopyTo(buffer[(done * Channels)..]);
                _read += part;
                done += part;
            }
            _oldest = Math.Max(_oldest, _read - _behind);
            if (_fadeIn && frames > 0) { Ramp(buffer[..(frames * Channels)], up: true); _fadeIn = false; }
            Monitor.PulseAll(_gate);
            if (frames == wanted || _ended) { _silentFrames = 0; return frames * Channels; }

            // Ses yetişmedi. Uzun süre hiç gelmezse bağlantı kopmuş sayılır.
            _waiting = true;
            _silentFrames += wanted - frames;
            if (_silentFrames > (long)GiveUpSeconds * SampleRate) throw new IOException("Yayın kesildi");
            // Ağ yetişmeyince de çıt sesi olmasın: eldeki son ses kısılarak biter.
            Ramp(buffer[..(frames * Channels)], up: false);
            _fadeIn = true;
            buffer[(frames * Channels)..(wanted * Channels)].Clear();
            return wanted * Channels;
        }
    }

    /// <summary>Parçanın başını ya da sonunu (en çok 10 ms) yumuşatır.</summary>
    private void Ramp(Span<float> part, bool up)
    {
        int frames = part.Length / Channels, length = Math.Min(frames, SampleRate / 100);
        for (int i = 0; i < length; i++)
        {
            int frame = up ? i : frames - 1 - i;
            for (int c = 0; c < Channels; c++) part[frame * Channels + c] *= (float)i / length;
        }
    }

    private void Fill()
    {
        var chunk = new float[SampleRate / 10 * Channels];
        try
        {
            while (true)
            {
                TimeSpan? seek;
                lock (_gate)
                {
                    while (!_stop && _seek is null && (_ended || _written - _oldest + chunk.Length / Channels > Capacity)) Monitor.Wait(_gate);
                    if (_stop) return;
                    seek = _seek;
                }
                int read = 0;
                Exception? error = null;
                try
                {
                    if (seek is { } target) _inner.Seek(target);
                    read = _inner.Read(chunk) / Channels;
                }
                catch (Exception e) { error = e; }
                lock (_gate)
                {
                    if (_seek != seek) continue;    // bu arada başka yere sarıldı: okunan artık geçersiz
                    if (seek is { } reached) { _origin = reached; _seek = null; }
                    if (read <= 0) { _ended = true; _error = error; continue; }
                    for (int done = 0; done < read;)
                    {
                        int at = (int)(_written % Capacity), part = (int)Math.Min(read - done, Capacity - at);
                        chunk.AsSpan(done * Channels, part * Channels).CopyTo(_ring.AsSpan(at * Channels));
                        _written += part;
                        done += part;
                    }
                }
            }
        }
        finally { try { _inner.Dispose(); } catch (Exception) { /* bağlantı zaten kopmuş olabilir */ } }
    }

    /// <summary>Beklemeden döner: ağdan okuma sürüyorsa kaynak, okuma bitince kendi iş parçacığında kapatılır.</summary>
    public void Dispose()
    {
        lock (_gate) { _stop = true; Monitor.PulseAll(_gate); }
        (_inner as HlsDecoder)?.Cancel();
    }
}
