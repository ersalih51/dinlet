using System.Diagnostics;
using NAudio.Wave;

namespace Dinlet.Core.Audio;

/// <summary>
/// Arka plan sesi: çalan parçanın altında dönüp duran ikinci bir kayıt (yağmur, dalga). Kendi çıkışında çalar, Windows
/// ikisini karıştırır; parçanın sesine dokunulmaz. Yalnızca parça çalarken duyulur: duraklatınca bekler, durdurunca kapanır.
/// </summary>
public sealed partial class AudioEngine
{
    private Renderer? _ambience;
    private WasapiPlayer? _ambienceOutput;
    private float _ambienceGain = 0.09f;
    private int _ambienceRequest;

    /// <summary>Arka plan sesi bir hata yüzünden kendiliğinden kapandı.</summary>
    public event Action? AmbienceFailed;

    /// <summary>0-100. Genel ses düzeyiyle çarpılır; ikisinin oranı genel ses değişince bozulmaz.</summary>
    public void SetAmbienceVolume(int percent)
    {
        float v = Math.Clamp(percent, 0, 100) / 100f;
        Post(() => { _ambienceGain = v * v; _ambience?.SetVolume(_gain * _ambienceGain); });
    }

    /// <summary>Arka plan sesini açar. Dosya ayrı bir iş parçacığında hazırlanır; çalan parça beklemez.</summary>
    /// <param name="opened">Hata yoksa null alır; bu arada vazgeçildiyse çağrılmaz.</param>
    public void StartAmbience(string path, Action<PlayError?> opened)
    {
        int request = Interlocked.Increment(ref _ambienceRequest);
        Task.Run(() =>
        {
            LoopDecoder? decoder = null;
            PlayError? error = null;
            try { decoder = LoopDecoder.Open(path); }
            catch (AudioOpenException e) { error = new(e.Message, true); }
            catch (Exception e) { Trace.WriteLine(e); error = new("Dosya bozuk ya da desteklenmiyor", true); }
            if (_work.IsAddingCompleted) { decoder?.Dispose(); return; }
            Post(() =>
            {
                if (request != Volatile.Read(ref _ambienceRequest)) { decoder?.Dispose(); return; }
                FadeOutAmbience(); // başka bir ses seçildiyse eskisi gider
                if (decoder is not null)
                {
                    var renderer = new Renderer(decoder.SampleRate, decoder.Channels, _gain * _ambienceGain, _balance);
                    renderer.Ended += (ended, _) => Post(() => { ended.Dispose(); LoseAmbience(renderer); });
                    renderer.SetDecoder(decoder, true, FadeMs);
                    _ambience = renderer;
                    if (_state == PlayState.Playing && !PlayAmbience(1000)) error = new("Ses aygıtı açılamadı", false);
                }
                opened(error);
            });
        });
    }

    public void StopAmbience()
    {
        Interlocked.Increment(ref _ambienceRequest);
        Post(FadeOutAmbience);
    }

    /// <summary>Arka plan sesi şu an duyuluyor mu.</summary>
    internal bool IsAmbienceSounding => _ambienceOutput?.PlaybackState == PlaybackState.Playing;

    // ---- Motorun iş parçacığında ----

    /// <summary>Parça çalmaya başlayınca ya da sürünce çağrılır. Arka plan sesi yoksa ya da zaten çalıyorsa bir şey yapmaz.</summary>
    private bool PlayAmbience(int fadeMs)
    {
        if (_ambience is null || IsAmbienceSounding) return true;
        try
        {
            _ambienceOutput ??= OpenOutput(_ambience, RecoverAmbience);
            _ambience.FadeIn(fadeMs);
            _ambienceOutput.Play();
            return true;
        }
        catch (Exception e)
        {
            Trace.WriteLine(e); // arka plan sesi açılamadı diye parça durmasın
            DropAmbience();
            return false;
        }
    }

    private void FadeOutAmbience()
    {
        if (_ambience is not null && IsAmbienceSounding)
        {
            _ambience.FadeOut(300);
            _ambience.WaitSilent(800);
            Thread.Sleep(LatencyMs);
        }
        DropAmbience();
    }

    private void DropAmbience()
    {
        DisposeAmbienceOutput();
        _ambience?.SetDecoder(null, false, FadeMs);
        _ambience = null;
    }

    private void DisposeAmbienceOutput()
    {
        WasapiPlayer? old = _ambienceOutput;
        _ambienceOutput = null;
        try { old?.Dispose(); } catch (Exception) { /* aygıt çoktan çıkarılmış olabilir */ }
    }

    /// <summary>Aygıt koptu. Parçanın çıkışı da kopmuştur; o yeniden kurulurken ya da sürdürülünce bu da kurulur.</summary>
    private void RecoverAmbience(WasapiPlayer failed)
    {
        if (failed != _ambienceOutput) return;
        DisposeAmbienceOutput();
        if (_state == PlayState.Playing && _ambience is { } renderer && !PlayAmbience(FadeMs)) LoseAmbience(renderer);
    }

    private void LoseAmbience(Renderer renderer)
    {
        if (_ambience is not null && renderer != _ambience) return;
        DropAmbience();
        AmbienceFailed?.Invoke();
    }
}
