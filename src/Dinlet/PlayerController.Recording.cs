using Dinlet.Core;
using Dinlet.Core.Audio;

namespace Dinlet;

/// <summary>
/// Canlı yayını kaydetme. Kayıt duraklatmadan ve yayın kopmalarından etkilenmez; yayın durdurulunca, başka bir şey
/// açılınca ya da Dinlet kapanınca kendiliğinden biter.
/// </summary>
internal sealed partial class PlayerController
{
    private static readonly TimeSpan FinishTimeout = TimeSpan.FromSeconds(15);

    private readonly List<Task> _finishing = [];    // bitmiş ama dosyası tamamlanmakta olan kayıtlar
    private StreamRecorder? _recorder;

    public bool IsRecording => _recorder is not null;
    public bool CanRecord => IsRecording || _engine.IsLive && _engine.State != PlayState.Stopped;
    public TimeSpan RecordedTime => _recorder?.Length ?? TimeSpan.Zero;

    /// <summary>Kullanıcı başka yer seçmediyse Müzik klasöründeki "Dinlet Kayıtları".</summary>
    public static string DefaultRecordFolder
    {
        get
        {
            string music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            return Path.Combine(music.Length > 0 ? music : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Dinlet Kayıtları");
        }
    }

    public void ToggleRecording()
    {
        if (EndRecording() is { } note) { Say?.Invoke(note, true); return; }
        if (_engine.State == PlayState.Stopped || _active is null)
        {
            Say?.Invoke(_engine.IsConnecting ? "Bağlanıyor" : "Çalan yayın yok", true);
            return;
        }
        if (!_engine.IsLive) { Say?.Invoke("Yalnızca canlı yayın kaydedilebilir", true); return; }

        var recorder = new StreamRecorder(_active.Path, _active.Name, Settings.RecordFolder ?? DefaultRecordFolder);
        // Kayıt başladı sözü, dosyaya gerçekten ses yazılınca söylenir.
        recorder.Started += () => _post(() =>
        {
            if (_recorder != recorder) return;
            Say?.Invoke("Kayıt başladı", false);
            Updated?.Invoke();
        });
        recorder.Failed += error => _post(() =>
        {
            if (_recorder != recorder) return;
            string note = EndRecording()!;
            Say?.Invoke(recorder.HasStarted ? $"{error}. {note}" : $"Kayıt başlatılamadı. {error}", false);
        });
        _recorder = recorder;
        recorder.Start();
        Updated?.Invoke();
    }

    /// <summary>Süren kaydı bitirir. Söylenecek sözü döner; kayıt yoksa null.</summary>
    private string? EndRecording()
    {
        if (_recorder is not { } recorder) return null;
        _recorder = null;
        recorder.Stop();
        _finishing.RemoveAll(t => t.IsCompleted);
        _finishing.Add(recorder.Finished);
        Updated?.Invoke();
        return recorder.HasStarted ? $"Kayıt bitti, {TimeText.Spoken(recorder.Length)}" : "Kayıttan vazgeçildi";
    }

    /// <summary>Dinlet kapanırken kayıt dosyası yarım kalmasın.</summary>
    private void FinishRecordings()
    {
        EndRecording();
        try { Task.WaitAll([.. _finishing], FinishTimeout); }
        catch (AggregateException) { }
    }
}
