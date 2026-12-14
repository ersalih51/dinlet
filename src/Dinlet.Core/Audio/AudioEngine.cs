using System.Collections.Concurrent;
using System.Diagnostics;
using Dinlet.Core.Audio.Effects;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Dinlet.Core.Audio;

public enum PlayState { Stopped, Playing, Paused }

/// <summary>Çalma hatası. Sorun dosyadaysa sıradaki kayda geçilebilir, aygıttaysa geçmenin anlamı yoktur.</summary>
public sealed record PlayError(string Message, bool IsFileProblem);

/// <summary>
/// Ses motoru. Bütün işler kendi iş parçacığında yapılır; böylece yavaş bir disk ya da bozuk bir dosya
/// pencereyi ve klavyeyi dondurmaz. Olaylar da bu iş parçacığından gelir.
/// </summary>
public sealed partial class AudioEngine : IDisposable
{
    private const int LatencyMs = 80;
    private const int FadeMs = 100;     // kayıt değişimi ve beklemeden bitmesi gereken kısılmalar
    private const int StopFadeMs = 300; // duraklatma ve durdurmada sesin sessizliğe inmesi
    private const int SeekFadeMs = 300; // sararken eski ve yeni yerin üst üste binmesi

    private readonly BlockingCollection<Action> _work = [];
    private readonly Thread _thread;
    private WasapiPlayer? _output;
    private volatile Renderer? _renderer;
    /// <summary>Sıradaki parça başlamışken kısılarak biten eski parçalar. Her biri kendi çıkışında çalar, Windows ikisini karıştırır.</summary>
    private readonly List<(WasapiPlayer Output, Renderer Renderer)> _leaving = [];
    private int _crossfadeMs;
    private int _sampleRate, _channels;
    private int _openRequest;
    private float _gain = 1, _balance;
    private string? _device;
    private volatile PlayState _state;
    private volatile bool _stopRequested;   // durdurma sıradayken dışarıya hemen "durdu" denir
    private double _speed = 1;
    private EffectSettings _effects = new();
    private string? _file;              // çalan dosya; bağlantılarda null
    private int _loudnessRequest;
    private CancellationTokenSource? _connecting;    // internet bağlantısı açılırken dolu
    private long _lastRecovery;

    public AudioEngine()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Dinlet ses motoru" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public PlayState State => _stopRequested ? PlayState.Stopped : _state;
    public TimeSpan Position => State == PlayState.Stopped ? TimeSpan.Zero : _renderer?.Position ?? TimeSpan.Zero;
    public TimeSpan Duration => State == PlayState.Stopped ? TimeSpan.Zero : _renderer?.Duration ?? TimeSpan.Zero;
    public bool IsLive => State != PlayState.Stopped && _renderer?.IsLive == true;
    /// <summary>İnternet bağlantısı kuruluyor; henüz ses yok.</summary>
    public bool IsConnecting => Volatile.Read(ref _connecting) is not null;
    /// <summary>Yayının kendisiyle gelen şarkı adı (yalnızca parçalı yayınlarda).</summary>
    public string? StreamTitle => State != PlayState.Stopped ? _renderer?.StreamTitle : null;
    public int SampleRate => _sampleRate;
    public int Channels => _channels;

    /// <summary>Kayıt kendiliğinden bitti. Metin doluysa bir hata yüzünden yarıda kesildi.</summary>
    public event Action<string?>? TrackEnded;
    /// <summary>Geçiş açıkken parçanın bitmesine geçiş süresi kadar kaldı; sıradaki parça şimdi başlatılabilir.</summary>
    public event Action? TrackEnding;
    /// <summary>Ses aygıtı kullanılamıyor; çalma duraklatıldı.</summary>
    public event Action<string>? OutputFailed;

    /// <summary>0-100. Kulak sese logaritmik tepki verdiği için karesi alınır; 100'de ses hiç değişmez.</summary>
    public void SetVolume(int percent)
    {
        float v = Math.Clamp(percent, 0, 100) / 100f;
        Post(() =>
        {
            _gain = v * v;
            _renderer?.SetVolume(_gain);
            foreach (var old in _leaving) old.Renderer.SetVolume(_gain);
            _ambience?.SetVolume(_gain * _ambienceGain);
        });
    }

    /// <param name="percent">-100 yalnızca sol, 0 orta, 100 yalnızca sağ.</param>
    public void SetBalance(int percent)
    {
        float b = Math.Clamp(percent, -100, 100) / 100f;
        Post(() =>
        {
            _balance = b;
            _renderer?.SetBalance(b);
            foreach (var old in _leaving) old.Renderer.SetBalance(b);
            _ambience?.SetBalance(b);
        });
    }

    /// <summary>Ses çıkışını seçer; null ise Windows'un varsayılan aygıtı. Çalarken değişirse ses yeni aygıtta sürer.</summary>
    public void SetDevice(string? id) => Post(() =>
    {
        if (_device == id) return;
        _device = id;
        if (_output is null || _renderer is null) { DisposeAmbienceOutput(); return; }
        try
        {
            FadeToSilence(FadeMs);
            DisposeOutput();
            DisposeAmbienceOutput();
            DropLeaving();
            CreateOutput(_renderer);
            if (_state != PlayState.Playing) return;
            _renderer.FadeIn(FadeMs);
            _output!.Play();
            PlayAmbience(FadeMs);
        }
        catch (Exception)
        {
            DisposeOutput();
            DisposeAmbienceOutput();
            if (_state == PlayState.Playing) _state = PlayState.Paused;
            OutputFailed?.Invoke("Ses aygıtı açılamadı");
        }
    });

    /// <summary>Parçaların üst üste bineceği süre; 0 = kapalı.</summary>
    public void SetCrossfade(int milliseconds) => Post(() => { _crossfadeMs = milliseconds; _renderer?.SetNearEnd(milliseconds); });

    /// <summary>
    /// Kaydı açıp çalar. Art arda istek gelirse yalnızca sonuncusu açılır.
    /// <paramref name="opened"/>: hata yoksa null alır; geçersiz kalan istek için çağrılmaz.
    /// </summary>
    /// <param name="start">Kaydın çalmaya başlanacağı yer.</param>
    /// <param name="overlap">Çalan parça kısılırken yenisi onun üstüne açılarak gelsin.</param>
    public void Play(string path, Action<PlayError?> opened, TimeSpan start = default, bool overlap = false)
    {
        CancelConnecting();
        if (Links.IsLink(path)) { Connect(path, opened, start); return; }
        int request = Interlocked.Increment(ref _openRequest);
        _stopRequested = false;
        Post(() =>
        {
            if (request != Volatile.Read(ref _openRequest)) return;
            PlayError? error = null;
            try { PlayCore(Decoders.Open(path), start, path, overlap); } // yeni dosya, eskisi çalarken açılır; arada boşluk kalmaz
            catch (AudioOpenException e)
            {
                error = new(e.Message, true);
                if (!overlap) StopCore(FadeMs); // geçişte sıradaki dosya bozuk çıktıysa çalan parça yarıda kalmasın
            }
            catch (Exception e)
            {
                Trace.WriteLine(e);
                error = new("Ses aygıtı açılamadı", false);
                StopCore(FadeMs);
            }
            if (request == Volatile.Read(ref _openRequest)) opened(error);
        });
    }

    /// <summary>
    /// İnternet bağlantısını açar. Sunucu geç yanıt verebilir; bu yüzden motor beklemez, bağlantı ayrı kurulur.
    /// Bu arada başka bir şey istenirse bağlantıdan vazgeçilir.
    /// </summary>
    private void Connect(string link, Action<PlayError?> opened, TimeSpan start)
    {
        int request = Interlocked.Increment(ref _openRequest);
        _stopRequested = true;
        Post(() => StopCore(FadeMs));
        var stop = new CancellationTokenSource();
        Volatile.Write(ref _connecting, stop);
        Task.Run(async () =>
        {
            IDecoder? decoder = null;
            PlayError? error = null;
            try { decoder = await RemoteSource.OpenAsync(link, stop.Token); }
            catch (OperationCanceledException) { return; }
            catch (AudioOpenException e) { error = new(e.Message, true); }
            catch (Exception e) { Trace.WriteLine(e); error = new("Bağlantı açılamadı", true); }
            Post(() =>
            {
                if (request != Volatile.Read(ref _openRequest)) { decoder?.Dispose(); return; }
                Interlocked.CompareExchange(ref _connecting, null, stop);
                if (decoder is not null)
                {
                    try { PlayCore(decoder, start); _stopRequested = false; }
                    catch (Exception e)
                    {
                        Trace.WriteLine(e);
                        error = new("Ses aygıtı açılamadı", false);
                        StopCore(FadeMs);
                    }
                }
                opened(error);
            });
        });
    }

    private void CancelConnecting() => Interlocked.Exchange(ref _connecting, null)?.Cancel();

    /// <summary>1 = kaydın kendi hızı. Sesin inceliği değişmez.</summary>
    public void SetSpeed(double speed) => Post(() => { _speed = speed; _renderer?.SetSpeed(speed); });

    /// <summary>Efektleri değiştirir. Dosya hiç değişmez; işlem yalnızca ses kartına giden örneklerdedir.</summary>
    public void SetEffects(EffectSettings settings)
    {
        EffectSettings copy = settings.Clone();
        Post(() =>
        {
            bool levelingStarts = copy.Leveling > 0 && copy.Leveling != _effects.Leveling;
            _effects = copy;
            _renderer?.SetEffects(copy);
            foreach (var old in _leaving) old.Renderer.SetEffects(copy);
            if (levelingStarts) MeasureLoudness();
        });
    }

    public void Pause() => Post(() =>
    {
        if (_state != PlayState.Playing) return;
        _state = PlayState.Paused;
        FadeToSilence(StopFadeMs);
        _output?.Pause();
        _ambienceOutput?.Pause();
        DropLeaving();
    });

    public void Resume() => Post(() =>
    {
        if (_state != PlayState.Paused || _renderer is null) return;
        try
        {
            if (_output is null) CreateOutput(_renderer);
            _renderer.FadeIn(Math.Max(FadeMs, StopFadeMs / 2)); // sürdürürken yarısı yeter; gecikmiş gibi duyulmasın
            _output!.Play();
            _state = PlayState.Playing;
            PlayAmbience(Math.Max(FadeMs, StopFadeMs / 2));
        }
        catch (Exception)
        {
            DisposeOutput();
            OutputFailed?.Invoke("Ses aygıtı bulunamadı");
        }
    });

    /// <summary>Durdurur. Uzun bir kısılma sırasında yeni bir komut gelirse beklemeden tamamlanır.</summary>
    /// <param name="keepAmbience">Hemen ardından başka parça başlayacaksa arka plan sesi kapanmasın.</param>
    public void Stop(int? fadeMs = null, bool keepAmbience = false)
    {
        CancelConnecting();
        Interlocked.Increment(ref _openRequest); // bekleyen açma isteği varsa geçersiz olsun
        _stopRequested = true;
        if (!keepAmbience) Interlocked.Increment(ref _ambienceRequest);
        Post(() => { StopCore(fadeMs ?? StopFadeMs); if (!keepAmbience) DropAmbience(); });
    }

    public void SeekBy(TimeSpan offset) => Post(() => _renderer?.SeekBy(offset, SeekFadeMs));
    public void SeekTo(TimeSpan position) => Post(() => _renderer?.SeekTo(position, SeekFadeMs));

    public void Dispose()
    {
        if (_work.IsAddingCompleted) return;
        Stop(FadeMs); // program kapanırken bekletme
        _work.CompleteAdding();
        _thread.Join(3000);
    }

    // ---- Bundan sonrası yalnızca motorun kendi iş parçacığında çalışır ----

    private void Post(Action action)
    {
        try { _work.Add(action); } catch (InvalidOperationException) { /* kapanıyor */ }
    }

    private void Run()
    {
        foreach (Action action in _work.GetConsumingEnumerable())
        {
            try { action(); }
            catch (Exception e)
            {
                // Beklenmeyen bir ses hatası programı kapatmasın; bilinen duruma dön.
                Trace.WriteLine(e);
                DisposeOutput();
                DisposeAmbienceOutput();
                DropLeaving();
                _renderer?.SetDecoder(null, false, FadeMs);
                _state = PlayState.Stopped;
            }
        }
        DisposeOutput();
        DropLeaving();
        DropAmbience();
    }

    /// <summary>Ses dengeleme açıkken kaydın yüksekliğini arka planda ölçer; çalma beklemez.</summary>
    private void MeasureLoudness()
    {
        int request = ++_loudnessRequest;
        if (_effects.Leveling == 0 || _file is not { } file || _state == PlayState.Stopped) return;
        Task.Run(() =>
        {
            try
            {
                if (LoudnessMeter.Estimate(file, () => request != Volatile.Read(ref _loudnessRequest)) is { } loudness)
                    Post(() => { if (request == _loudnessRequest) _renderer?.SetTrackLoudness(loudness); });
            }
            catch (Exception e) { Trace.WriteLine(e); } // ölçülemezse dengeleme çalarken ölçtüğüyle yetinir
        });
    }

    private void PlayCore(IDecoder decoder, TimeSpan start, string? file = null, bool overlap = false)
    {
        decoder = StereoDecoder.Wrap(decoder);
        try
        {
            try { if (start > TimeSpan.Zero && start < decoder.Duration) decoder.Seek(start); }
            catch (Exception e) when (file is not null) { throw new AudioOpenException("Dosya bozuk", e); }
            // Baştan çalan parça kısıktan başlamaz, ilk anı bile kaçmaz. Ortasından başlayan ise çıt sesi olmasın diye açılır.
            bool fadeIn = start > TimeSpan.Zero || decoder.IsLive;
            int fadeMs = FadeMs;
            overlap = overlap && Retire(decoder, out fadeMs);
            if (!overlap) FadeOutAndWait(FadeMs);
            if (_output is null || _renderer is null || decoder.SampleRate != _sampleRate || decoder.Channels != _channels)
            {
                // Ses kartı kaydın kendi hızında açılır. Önce eski kaydın son sesleri duyulsun diye tampon boşalır.
                if (_output is not null && _state == PlayState.Playing) Thread.Sleep(LatencyMs);
                DisposeOutput();
                _renderer?.SetDecoder(null, false, FadeMs);
                _sampleRate = decoder.SampleRate;
                _channels = decoder.Channels;
                var renderer = new Renderer(_sampleRate, _channels, _gain, _balance);
                renderer.SetSpeed(_speed);
                renderer.SetEffects(_effects);
                renderer.SetNearEnd(_crossfadeMs);
                renderer.Ended += (ended, error) => OnEnded(renderer, ended, error);
                renderer.NearEnd += () => OnNearEnd(renderer);
                _renderer = renderer;
                CreateOutput(renderer);
            }
            _renderer.SetDecoder(decoder, fadeIn || overlap, fadeMs, overlap);
        }
        catch { decoder.Dispose(); throw; }
        _state = PlayState.Playing;
        _output!.Play();
        PlayAmbience(1000);
        _file = file;
        MeasureLoudness();
    }

    /// <summary>
    /// Çalan parçayı, bitimine kalan sürede kısılmak üzere kenara ayırır; sıradaki parça kendi çıkışını açar.
    /// Böylece iki parçanın örnekleme hızı farklı olsa da hiçbirinin sesi dönüştürülmez. Geçiş yapılamıyorsa false.
    /// </summary>
    private bool Retire(IDecoder next, out int fadeMs)
    {
        fadeMs = FadeMs;
        if (_state != PlayState.Playing || _output is null || _renderer is null || next.IsLive) return false;
        double ms = Math.Min(_renderer.Remaining.TotalMilliseconds, next.Duration.TotalMilliseconds / _speed / 3);
        if (ms < FadeMs) return false;
        fadeMs = (int)Math.Min(ms, _crossfadeMs);
        var old = (_output, _renderer);
        _renderer.FadeOut(fadeMs, equalPower: true);
        _leaving.Add(old);
        _output = null;
        _renderer = null;
        Task.Delay(fadeMs + 500).ContinueWith(_ => Post(() => { if (_leaving.Remove(old)) Drop(old); }));
        return true;
    }

    private void DropLeaving()
    {
        foreach (var old in _leaving) Drop(old);
        _leaving.Clear();
    }

    private static void Drop((WasapiPlayer Output, Renderer Renderer) old)
    {
        try { old.Output.Dispose(); } catch (Exception) { /* aygıt çoktan çıkarılmış olabilir */ }
        old.Renderer.SetDecoder(null, false, FadeMs);
    }

    private void StopCore(int fadeMs)
    {
        if (_state == PlayState.Playing) FadeToSilence(fadeMs);
        _state = PlayState.Stopped;
        DisposeOutput();
        DisposeAmbienceOutput(); // dosyası açık kalır; aynı dinlemede yeni parça başlarsa sürer
        DropLeaving();
        _renderer?.SetDecoder(null, false, FadeMs);
    }

    /// <summary>Duyulan her şeyi (parça, geçişte biten parça, arka plan sesi) yumuşakça sessizliğe indirir. Bu sırada yeni bir komut gelirse kalan kısılma çabuk biter.</summary>
    private void FadeToSilence(int fadeMs)
    {
        List<Renderer> sounding = [.. _leaving.Select(old => old.Renderer)];
        if (_renderer is not null && _output?.PlaybackState == PlaybackState.Playing) sounding.Add(_renderer);
        if (_ambience is not null && _ambienceOutput?.PlaybackState == PlaybackState.Playing) sounding.Add(_ambience);
        if (sounding.Count == 0) return;
        foreach (Renderer r in sounding) r.FadeOut(fadeMs);
        long deadline = Environment.TickCount64 + fadeMs + 500;
        while (!sounding.TrueForAll(r => r.WaitSilent(15)) && Environment.TickCount64 < deadline)
        {
            if (fadeMs <= FadeMs || _work.Count == 0) continue;
            fadeMs = FadeMs;
            foreach (Renderer r in sounding) r.FadeOut(fadeMs);
            deadline = Environment.TickCount64 + fadeMs + 500;
        }
        Thread.Sleep(LatencyMs); // kısılmanın sonu hoparlöre ulaşsın
    }

    private void FadeOutAndWait(int fadeMs)
    {
        if (_renderer is null || _output is null) return;
        _renderer.FadeOut(fadeMs);
        foreach (var old in _leaving) old.Renderer.FadeOut(fadeMs);
        if (_output.PlaybackState == PlaybackState.Playing) _renderer.WaitSilent(fadeMs + 500);
    }

    private void CreateOutput(Renderer renderer) => _output = OpenOutput(renderer, Recover);

    /// <param name="failed">Aygıt çalarken koparsa motorun sırasında çağrılır.</param>
    private WasapiPlayer OpenOutput(Renderer renderer, Action<WasapiPlayer> failed)
    {
        // Paylaşımlı kip: başka programlar ve ekran okuyucu konuşmaya devam eder.
        // Varsayılan aygıt değişince (kulaklık takılınca) Windows sesi kendisi taşır.
        WasapiPlayerBuilder builder = new WasapiPlayerBuilder().WithSharedMode();
        builder = AudioDevices.Find(_device) is { } chosen ? builder.WithDevice(chosen) : builder.WithDefaultDeviceStreamRouting();
        WasapiPlayer player = builder
            .WithEventSync()
            .WithLatency(LatencyMs)
            .WithCategory(AudioStreamCategory.Media)
            .WithMmcssThreadPriority("Audio")
            .BuildAsync().GetAwaiter().GetResult();
        try { player.Init(renderer); }
        catch { player.Dispose(); throw; }
        player.PlaybackStopped += (_, e) => { if (e.Exception is not null) Post(() => failed(player)); };
        return player;
    }

    private void DisposeOutput()
    {
        WasapiPlayer? old = _output;
        _output = null;
        try { old?.Dispose(); } catch (Exception) { /* aygıt çoktan çıkarılmış olabilir */ }
    }

    /// <summary>Ses aygıtı çalarken koptu: aynı noktadan bir kez daha açmayı dene.</summary>
    private void Recover(WasapiPlayer failed)
    {
        if (failed != _output || _renderer is null) return;
        DisposeOutput();
        if (_state != PlayState.Playing) return;
        long now = Environment.TickCount64;
        bool tooSoon = _lastRecovery != 0 && now - _lastRecovery < 3000;
        _lastRecovery = now;
        try
        {
            if (tooSoon) throw new InvalidOperationException();
            CreateOutput(_renderer);
            _output!.Play();
        }
        catch (Exception)
        {
            DisposeOutput();
            _state = PlayState.Paused;
            OutputFailed?.Invoke("Ses aygıtı bulunamadı, çalma duraklatıldı");
        }
    }

    /// <summary>Ses iş parçacığından gelir; motorun sırasına aktarılır.</summary>
    private void OnEnded(Renderer renderer, IDecoder decoder, Exception? error)
    {
        int request = Volatile.Read(ref _openRequest);
        Post(() =>
        {
            decoder.Dispose();
            // Bu arada başka kayıt istendi ya da geçişte kısılan eski parça bitti.
            if (request != Volatile.Read(ref _openRequest) || renderer != _renderer) return;
            TrackEnded?.Invoke(error is null ? null : "Dosyanın devamı okunamadı");
        });
    }

    private void OnNearEnd(Renderer renderer)
    {
        int request = Volatile.Read(ref _openRequest);
        Post(() =>
        {
            if (request == Volatile.Read(ref _openRequest) && renderer == _renderer && _state == PlayState.Playing)
                TrackEnding?.Invoke();
        });
    }
}
