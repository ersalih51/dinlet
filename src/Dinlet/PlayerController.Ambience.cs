using Dinlet.Core.Audio;

namespace Dinlet;

/// <summary>
/// Arka plan sesi. Yalnızca kullanıcı açınca çalar; hiçbir parça onu kendiliğinden başlatmaz. Liste içinde parça
/// değişirken sürer, durdurunca, liste bitince ya da yeni bir şey açılınca kapanır.
/// </summary>
internal sealed partial class PlayerController
{
    private const int AmbienceStep = 5;

    public bool AmbienceOn { get; private set; }
    public string? AmbienceName => Settings.AmbienceFile is { } file ? Path.GetFileNameWithoutExtension(file) : null;

    public void ToggleAmbience()
    {
        if (AmbienceOn)
        {
            TurnOffAmbience();
            Say?.Invoke("Arka plan sesi kapalı", true);
            return;
        }
        if (_engine.State == PlayState.Stopped) { Say?.Invoke("Önce bir parça çalın", true); return; }
        TurnOnAmbience();
    }

    /// <summary>Dosyayı seçer. Parça çalıyorsa hemen duyulur, çalmıyorsa yalnızca hatırlanır.</summary>
    public void ChooseAmbience(string file)
    {
        Settings.AmbienceFile = file;
        if (_engine.State != PlayState.Stopped) TurnOnAmbience();
        else Say?.Invoke($"Arka plan sesi seçildi: {AmbienceName}", false);
        Updated?.Invoke();
    }

    public void ChangeAmbienceVolume(int direction)
    {
        Settings.AmbienceVolume = Math.Clamp(Settings.AmbienceVolume + direction * AmbienceStep, AmbienceStep, 100);
        _engine.SetAmbienceVolume(Settings.AmbienceVolume);
        Say?.Invoke($"Arka plan sesi yüzde {Settings.AmbienceVolume}", true);
        Updated?.Invoke();
    }

    private void TurnOnAmbience()
    {
        AmbienceOn = true;
        _engine.StartAmbience(Settings.AmbienceFile!, error => _post(() =>
        {
            if (error is not null) AmbienceOn = false;
            else if (!AmbienceOn) return; // açılırken parça durdu
            Say?.Invoke(error is null ? $"Arka plan sesi açık, {AmbienceName}" : $"Arka plan sesi açılamadı. {error.Message}", false);
            Updated?.Invoke();
        }));
        Updated?.Invoke();
    }

    private void TurnOffAmbience()
    {
        if (!AmbienceOn) return;
        AmbienceOn = false;
        _engine.StopAmbience();
        Updated?.Invoke();
    }

    private void OnAmbienceFailed()
    {
        if (!AmbienceOn) return;
        AmbienceOn = false;
        Say?.Invoke("Arka plan sesi kesildi", false);
        Updated?.Invoke();
    }
}
