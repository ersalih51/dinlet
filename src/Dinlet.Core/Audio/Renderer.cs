using System.Runtime.InteropServices;
using Dinlet.Core.Audio.Effects;
using NAudio.Wave;

namespace Dinlet.Core.Audio;

/// <summary>
/// Ses kartına giden örnekleri üretir. Yumuşak sarmanın kalbi burasıdır: eski yerin sesi kısılırken yeni yerin sesi
/// açılır, ikisi kısa bir süre üst üste biner. Ses hiç kesilmez, yalnızca hafifçe alçalıp yükselir.
/// Duraklatma, durdurma ve kayıt değişiminde ise ses sessizliğe kadar kısılır.
/// Ses tam açıkken ve geçiş yokken örnekler hiç değiştirilmeden geçer.
/// </summary>
internal sealed class Renderer : IWaveProvider
{
    private readonly Lock _gate = new();
    private readonly int _channels, _sampleRate;
    private readonly ManualResetEventSlim _silent = new(true);

    private readonly EffectChain _effects;
    private float _afterEnd;        // kayıt bittikten sonra efektlerin kalan sesi bununla kısılır
    private SpeedDecoder? _decoder;
    private double _speed = 1;
    private TimeSpan? _seekTarget;
    private int _seekFrames;        // sarma geçişinin uzunluğu
    private float[]? _tail;         // sarmadan önceki yerin, kısılarak bitecek son sesi
    private int _tailPosition;
    private bool _hold;             // sessizliğe inince orada bekle (duraklatma, durdurma, kayıt değişimi)
    private double _envelope;       // 0 = sessiz, 1 = tam ses
    private double _fadeStep;       // her örnekte zarfın değişimi
    private bool _equalPower;       // parçalar üst üste binerken kullanılan eğri
    private int _nearEndMs;         // parçanın bitimine bu kadar kalınca haber verilir; 0 = verilmez
    private bool _nearEndTold;
    private float _volume, _volumeTarget;
    private float _balance, _balanceTarget;  // -1 yalnızca sol, 0 orta, 1 yalnızca sağ
    private long _positionTicks, _durationTicks;

    public Renderer(int sampleRate, int channels, float volume, float balance = 0)
    {
        _sampleRate = sampleRate;
        _channels = channels;
        _volume = _volumeTarget = volume;
        _balance = _balanceTarget = balance;
        _effects = new EffectChain(sampleRate, channels);
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
    }

    public WaveFormat WaveFormat { get; }
    public TimeSpan Position => TimeSpan.FromTicks(Interlocked.Read(ref _positionTicks));
    public TimeSpan Duration => TimeSpan.FromTicks(Interlocked.Read(ref _durationTicks));

    /// <summary>Kayıt bitti; hata yüzünden bittiyse hata da verilir. Ses iş parçacığından gelir.</summary>
    public event Action<IDecoder, Exception?>? Ended;

    /// <summary>Parçanın bitmesine az kaldı; sıradaki parçayla üst üste bindirmek için. Ses iş parçacığından gelir.</summary>
    public event Action? NearEnd;

    public void SetNearEnd(int milliseconds) { lock (_gate) _nearEndMs = milliseconds; }

    /// <summary>Çalınan hıza göre parçanın bitmesine kalan süre.</summary>
    public TimeSpan Remaining { get { lock (_gate) return RemainingLocked(); } }

    private TimeSpan RemainingLocked() =>
        _decoder is null or { IsLive: true } ? TimeSpan.Zero : (_decoder.Duration - _decoder.Position) / _speed;

    public void SetVolume(float volume) { lock (_gate) _volumeTarget = volume; }

    public void SetBalance(float balance) { lock (_gate) _balanceTarget = balance; }
    public string? StreamTitle { get { lock (_gate) return _decoder?.StreamTitle; } }

    public void SetEffects(EffectSettings settings) { lock (_gate) _effects.Apply(settings); }
    public void SetTrackLoudness(double loudness) { lock (_gate) _effects.SetTrackLoudness(loudness); }

    /// <summary>Yeni kaydı takar, eskisini kapatır.</summary>
    public void SetDecoder(IDecoder? decoder, bool fadeIn, int fadeMs, bool equalPower = false)
    {
        IDecoder? old;
        lock (_gate)
        {
            old = _decoder;
            _decoder = decoder is null ? null : new SpeedDecoder(decoder);
            if (_speed != 1) _decoder?.Restart(_speed, _decoder.Position);
            if (decoder is null) _effects.Reset(); else _effects.NewTrack();
            _afterEnd = 0;
            _seekTarget = null;
            _tail = null;
            _hold = false;
            _envelope = fadeIn ? 0 : 1;
            _nearEndTold = false;
            SetFade(fadeMs, equalPower);
            StorePosition(decoder?.Position ?? TimeSpan.Zero);
        }
        old?.Dispose();
    }

    /// <summary>Çalma hızı. Yeni hıza, sarmadaki gibi kısa bir geçişle aynı noktadan geçilir; çıt sesi olmaz.</summary>
    public void SetSpeed(double speed)
    {
        lock (_gate)
        {
            _speed = speed;
            if (_decoder is null || _decoder.IsLive || _decoder.Speed == speed) return;
            if (_seekTarget is null) SeekLocked(_decoder.Position, 60);
        }
    }

    public bool IsLive { get { lock (_gate) return _decoder?.IsLive == true; } }

    /// <summary>Bulunulan noktaya göre sarar. Tuş basılı tutulunca istekler birikir, her biri için ayrı atlanmaz.</summary>
    public void SeekBy(TimeSpan offset, int fadeMs)
    {
        lock (_gate) if (_decoder is { IsLive: false }) SeekLocked((_seekTarget ?? _decoder.Position) + offset, fadeMs);
    }

    public void SeekTo(TimeSpan position, int fadeMs)
    {
        lock (_gate) if (_decoder is { IsLive: false }) SeekLocked(position, fadeMs);
    }

    private void SeekLocked(TimeSpan target, int fadeMs)
    {
        // Sona sararken kayıt birdenbire bitmesin, son saniyesi duyulsun.
        TimeSpan last = _decoder!.Duration - TimeSpan.FromSeconds(1);
        if (target > last) target = last;
        if (target < TimeSpan.Zero) target = TimeSpan.Zero;
        _seekTarget = target;
        _seekFrames = Math.Max(1, (int)((long)_sampleRate * fadeMs / 1000));
        StorePosition(target);
    }

    /// <summary>Sesi kısar ve sessizlikte bekler.</summary>
    public void FadeOut(int fadeMs, bool equalPower = false)
    {
        lock (_gate)
        {
            SetFade(fadeMs, equalPower);
            _hold = true;
            if (_envelope > 0 && _decoder is not null) _silent.Reset(); else _silent.Set();
        }
    }

    public void FadeIn(int fadeMs)
    {
        lock (_gate) { SetFade(fadeMs); _hold = false; }
    }

    public bool WaitSilent(int milliseconds) => _silent.Wait(milliseconds);

    private void SetFade(int ms, bool equalPower = false)
    {
        _fadeStep = 1.0 / Math.Max(1, _sampleRate * (long)ms / 1000);
        if (_equalPower == equalPower) return;
        // Kısılma yarıdayken eğri değişirse ses sıçramasın: yeni eğride aynı yüksekliğe denk gelen yer bulunur.
        double gain = Gain(_envelope);
        _equalPower = equalPower;
        if (_envelope is > 0 and < 1)
            _envelope = equalPower ? Math.Asin(gain) * 2 / Math.PI : 0.5 - Math.Sin(Math.Asin(1 - 2 * gain) / 3);
    }

    /// <summary>
    /// Zarfın sese etkisi. Olağan kısılmalar S biçimlidir, başlangıcı ve bitişi yumuşaktır. İki parça üst üste binerken
    /// ise eşit güç eğrisi kullanılır: ikisinin toplam gücü hep aynı kalır, geçişin ortasında ses çökmez.
    /// </summary>
    private double Gain(double envelope) => _equalPower
        ? Math.Sin(envelope * Math.PI / 2)
        : envelope * envelope * (3 - 2 * envelope);

    /// <summary>Konumu ve süreyi, pencere kilit beklemeden okuyabilsin diye kenara yazar.</summary>
    private void StorePosition(TimeSpan t)
    {
        Interlocked.Exchange(ref _positionTicks, t.Ticks);
        Interlocked.Exchange(ref _durationTicks, _decoder?.Duration.Ticks ?? 0);
    }

    int IWaveProvider.Read(Span<byte> buffer) => Render(MemoryMarshal.Cast<byte, float>(buffer)) * sizeof(float);

    /// <summary>İstenen kadar örnek üretir; kayıt yoksa ya da bittiyse kalanı sessizlikle doldurur.</summary>
    internal int Render(Span<float> output)
    {
        IDecoder? ended = null;
        Exception? error = null;
        bool nearEnd = false;
        int done = 0;
        lock (_gate)
        {
            try
            {
                while (done < output.Length && _decoder is not null)
                {
                    if (_envelope <= 0)
                    {
                        if (_seekTarget is { } target)
                        {
                            // Zaten sessiz: geçişe gerek yok, doğrudan atla.
                            Jump(target);
                            _tail = null;
                        }
                        if (_hold) { _silent.Set(); break; }
                    }
                    else if (_seekTarget is { } target && !_hold && (_tail is null || _tailPosition >= _tail.Length / 2))
                        BeginCrossfade(target);

                    double goal = _hold ? 0 : 1;
                    int frames = (output.Length - done) / _channels;
                    if (frames == 0) break;
                    if (_envelope != goal)
                        frames = Math.Min(frames, Math.Max(1, (int)Math.Ceiling(Math.Abs(goal - _envelope) / _fadeStep)));

                    Span<float> part = output.Slice(done, frames * _channels);
                    int read = ReadMixed(part);
                    if (read <= 0)
                    {
                        // Tam sona gelindiğinde geri sarma istenmişse bitirme, sar.
                        if (_seekTarget is not null && _envelope > 0) { _envelope = 0; continue; }
                        ended = _decoder;
                        break;
                    }
                    _effects.Process(part[..read]);
                    ApplyGain(part[..read], goal);
                    done += read;
                }
            }
            catch (Exception e) { ended = _decoder; error = e; }

            if (ended is not null)
            {
                _decoder = null;
                _tail = null;
                _envelope = 0;
                _afterEnd = 1;
                _silent.Set();
            }
            else if (_decoder is not null && _seekTarget is null)
            {
                StorePosition(_decoder.Position);
                nearEnd = IsNearEnd();
            }
            output[done..].Clear();
            if (_decoder is null && _afterEnd > 0) FadeEffects(output[done..]);
        }
        if (nearEnd) NearEnd?.Invoke();
        if (ended is not null) Ended?.Invoke(ended, error);
        return output.Length;
    }

    /// <summary>Her parçada bir kez doğru olur; geri sarılıp yeniden yaklaşılırsa bir kez daha.</summary>
    private bool IsNearEnd()
    {
        if (_nearEndMs == 0 || _hold || _decoder!.IsLive) return false;
        // Kısa parçaların en çok üçte biri geçişe gitsin.
        double limit = Math.Min(_nearEndMs, _decoder.Duration.TotalMilliseconds / _speed / 3);
        bool near = RemainingLocked().TotalMilliseconds <= limit;
        bool first = near && !_nearEndTold;
        _nearEndTold = near;
        return first;
    }

    /// <summary>Kayıt yankının ortasında bitince ses bıçakla kesilmiş gibi susmasın: kalanı çeyrek saniyede kısılır.</summary>
    private void FadeEffects(Span<float> rest)
    {
        if (!_effects.Active) { _afterEnd = 0; return; }
        _effects.Process(rest);
        for (int i = 0; i < rest.Length; i += _channels)
        {
            _afterEnd = Math.Max(0, _afterEnd - 4f / _sampleRate);
            for (int c = 0; c < _channels; c++) rest[i + c] *= _afterEnd * _volume * Side(c);
        }
    }

    /// <summary>
    /// Duyulmakta olan sesin devamını kenara alır, sonra yeni yere atlar. Geçişin ortasında yeni bir sarma gelirse
    /// kenara alınan ses o anki karışımdır; tuş basılı tutulurken de çıt sesi olmaz.
    /// </summary>
    private void BeginCrossfade(TimeSpan target)
    {
        var tail = new float[_seekFrames * _channels];
        int filled = 0, read;
        while (filled < tail.Length && (read = ReadMixed(tail.AsSpan(filled))) > 0) filled += read;
        Jump(target);
        _tail = tail;
        _tailPosition = 0;
    }

    private void Jump(TimeSpan target)
    {
        if (_decoder!.Speed != _speed) _decoder.Restart(_speed, target); else _decoder.Seek(target);
        _seekTarget = null;
    }

    /// <summary>Çözücüden okur; sarma geçişi sürüyorsa eski yerin kısılan sesini üstüne ekler.</summary>
    private int ReadMixed(Span<float> output)
    {
        int read = _decoder!.Read(output);
        read -= read % _channels;
        if (_tail is null || read <= 0) return Math.Max(0, read);
        int count = Math.Min(read, _tail.Length - _tailPosition);
        for (int i = 0; i < count; i += _channels)
        {
            double t = (double)(_tailPosition + _channels) / _tail.Length;
            float fresh = (float)(t * t * (3 - 2 * t));
            for (int c = 0; c < _channels; c++)
                output[i + c] = output[i + c] * fresh + _tail[_tailPosition + c] * (1 - fresh);
            _tailPosition += _channels;
        }
        if (_tailPosition >= _tail.Length) _tail = null;
        return read;
    }

    private void ApplyGain(Span<float> samples, double goal)
    {
        // Hiçbir işlem gerekmiyorsa örneklere dokunma: duyulan, dosyanın kendisidir.
        if (_envelope == 1 && goal == 1 && _volume == 1 && _volumeTarget == 1 && _balance == 0 && _balanceTarget == 0) return;

        float volumeStep = 1f / (_sampleRate * 0.03f); // ses düzeyi de basamaksız değişsin
        for (int i = 0; i < samples.Length; i += _channels)
        {
            if (_envelope < goal) _envelope = Math.Min(goal, _envelope + _fadeStep);
            else if (_envelope > goal) _envelope = Math.Max(goal, _envelope - _fadeStep);
            if (_volume < _volumeTarget) _volume = Math.Min(_volumeTarget, _volume + volumeStep);
            else if (_volume > _volumeTarget) _volume = Math.Max(_volumeTarget, _volume - volumeStep);

            if (_balance < _balanceTarget) _balance = Math.Min(_balanceTarget, _balance + volumeStep);
            else if (_balance > _balanceTarget) _balance = Math.Max(_balanceTarget, _balance - volumeStep);

            float gain = (float)Gain(_envelope) * _volume;
            if (_balance == 0) for (int c = 0; c < _channels; c++) samples[i + c] *= gain;
            else for (int c = 0; c < _channels; c++) samples[i + c] *= gain * Side(c);
        }
    }

    /// <summary>Denge bir yana kaydıkça öteki yan kısılır; yaklaşılan yan hiç yükseltilmez, böylece ses taşmaz.</summary>
    private float Side(int channel)
    {
        // Çok kanallı kayıtta ortadaki ve bas hoparlörü iki yana da ait değildir.
        if (_balance == 0 || _channels < 2 || _channels > 4 && channel is 2 or 3) return 1;
        float away = channel % 2 == 0 ? _balance : -_balance;
        return away <= 0 ? 1 : (1 - away) * (1 - away);
    }
}
