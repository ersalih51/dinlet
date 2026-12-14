using Dinlet.Core;
using Dinlet.Core.Audio;

namespace Dinlet;

/// <summary>Dinleme kolaylıkları: kalınan yer, yer imleri, hız, uyku zamanlayıcısı ve internet yayınları.</summary>
internal sealed partial class PlayerController
{
    private const double MinSpeed = 0.5, MaxSpeed = 3;
    private const int SleepFadeMs = 12_000, MaxReconnects = 6;

    private readonly Positions _positions;
    private Track? _active;             // ses motorunda açık olan kayıt
    private long _lastPositionSave = Environment.TickCount64;
    private long? _sleepAt;
    private int _reconnects, _startNumber;
    private long _liveSince;

    public Bookmarks Bookmarks { get; }
    public double Speed => Settings.Speed;
    public bool IsLive => _engine.IsLive;
    public bool IsConnecting => _engine.IsConnecting;

    /// <summary>Pencerenin saatinden düzenli çağrılır.</summary>
    public void Tick()
    {
        long now = Environment.TickCount64;
        if (_sleepAt is { } end && now >= end) FallAsleep();
        WatchStreamTitle(now);
        // Elektrik kesilse bile en çok yarım dakika geriden sürsün.
        if (_engine.State == PlayState.Playing && now - _lastPositionSave > 30_000) SavePosition();
    }

    // ---- Kalınan yer ----

    /// <summary>Açık kayıtta bulunulan yeri aklında tutar; diske yazmaz.</summary>
    private void RememberPosition(bool closing = false)
    {
        if (_active is null || _engine.State == PlayState.Stopped || _engine.IsLive) return;
        _positions.Store(_active.Path, _engine.Position, _engine.Duration, Settings.RememberMinutes, closing);
    }

    private void SavePosition()
    {
        _lastPositionSave = Environment.TickCount64;
        RememberPosition();
        try { _storage.SavePositions(_positions); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Kaydın süreceği yer; bir kereliğine hatırlanan kısa kayıt bundan sonra unutulur.</summary>
    private TimeSpan TakePosition(Track track)
    {
        if (Settings.RememberMinutes < 0 || _positions.Find(track.Path) is not { } saved) return TimeSpan.Zero;
        if (saved.Once) _positions.Remove(track.Path);
        return TimeSpan.FromSeconds(saved.Seconds);
    }

    private bool HasPosition(Track track) => Settings.RememberMinutes >= 0 && _positions.Find(track.Path) is not null;

    // ---- Yer imleri ----

    /// <summary>Yer imi konabilecek an; konamıyorsa nedeni söylenir ve null döner.</summary>
    public (Track Track, TimeSpan Time)? BookmarkSpot()
    {
        if (_active is null || _engine.State == PlayState.Stopped) { Say?.Invoke("Çalan parça yok", true); return null; }
        if (_engine.IsLive) { Say?.Invoke("Canlı yayına yer imi eklenemez", true); return null; }
        return (_active, _engine.Position);
    }

    public void AddBookmark(Track track, TimeSpan time, string name)
    {
        Bookmarks.Add(new Bookmark(track.Path, track.Name, name, Math.Round(time.TotalSeconds, 2)));
        SaveBookmarks();
        FollowBookmarks(track);
        Say?.Invoke($"Yer imi eklendi: {name}", false);
    }

    public void SaveBookmarks()
    {
        try { _storage.SaveBookmarks(Bookmarks); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say?.Invoke("Yer imleri kaydedilemedi", false); }
    }

    public void StepBookmark(bool forward)
    {
        if (BookmarkSpot() is not { } spot) return;
        Bookmark? found = forward ? Bookmarks.Next(spot.Track.Path, spot.Time) : Bookmarks.Previous(spot.Track.Path, spot.Time);
        if (found is null)
        {
            Say?.Invoke(!Bookmarks.Of(spot.Track.Path).Any() ? "Bu parçada yer imi yok"
                : forward ? "Sonraki yer imi yok" : "Önceki yer imi yok", true);
            return;
        }
        _engine.SeekTo(found.Time);
        Say?.Invoke($"{found.Name}, {TimeText.Spoken(found.Time)}", true);
    }

    /// <summary>Yer imine gider. Kaydı listede yoksa sona ekler.</summary>
    public void GoToBookmark(Bookmark bookmark)
    {
        bool Same(Track t) => string.Equals(t.Path, bookmark.Path, StringComparison.OrdinalIgnoreCase);
        if (_active is { } active && Same(active) && _engine.State != PlayState.Stopped)
        {
            _engine.SeekTo(bookmark.Time);
            if (_engine.State == PlayState.Paused) _engine.Resume();
            return;
        }
        int index = Playlist.Items.ToList().FindIndex(Same);
        if (index < 0)
        {
            Playlist.Add([new Track(bookmark.Path, Links.IsLink(bookmark.Path) ? bookmark.Track : null)]);
            index = Playlist.Count - 1;
        }
        Playlist.SetCurrent(index);
        Start(index, announce: true, from: bookmark.Time);
    }

    // ---- Hız ----

    /// <summary>Hızı onda birlik adımlarla değiştirir; ara değerler en yakın adıma oturur.</summary>
    public void ChangeSpeed(int direction) => SetSpeed(direction > 0
        ? Math.Floor(Speed * 10 + 1 + 1e-6) / 10
        : Math.Ceiling(Speed * 10 - 1 - 1e-6) / 10);

    public void SetSpeed(double speed)
    {
        if (_engine.IsLive) { Say?.Invoke("Canlı yayının hızı değiştirilemez", true); return; }
        Settings.Speed = Math.Round(Math.Clamp(speed, MinSpeed, MaxSpeed), 2);
        _engine.SetSpeed(Settings.Speed);
        Say?.Invoke(Settings.Speed == 1 ? "Normal hız" : $"Hız {SpeedText(Settings.Speed)}", true);
        Updated?.Invoke();
    }

    public static string SpeedText(double speed) =>
        speed.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',');

    // ---- Uyku zamanlayıcısı ----

    public TimeSpan? SleepLeft => _sleepAt is { } end ? TimeSpan.FromMilliseconds(Math.Max(0, end - Environment.TickCount64)) : null;

    public void SetSleep(int minutes)
    {
        Settings.SleepMinutes = minutes;
        _sleepAt = Environment.TickCount64 + minutes * 60_000L;
        Say?.Invoke($"{minutes} dakika sonra durulacak", false);
        Updated?.Invoke();
    }

    public void CancelSleep()
    {
        Say?.Invoke(_sleepAt is null ? "Uyku zamanlayıcısı zaten kapalı" : "Uyku zamanlayıcısı kapatıldı", false);
        _sleepAt = null;
        Updated?.Invoke();
    }

    /// <summary>Süre doldu: hiçbir şey söylemeden sesi yavaşça kısıp durdurur.</summary>
    private void FallAsleep()
    {
        _sleepAt = null;
        EndRecording();
        if (_engine.State == PlayState.Playing) Stop(SleepFadeMs, announce: false);
        else if (_engine.IsConnecting) Stop(announce: false);
        Updated?.Invoke();
    }

    // ---- İnternet yayınları ve liste dosyaları ----

    /// <summary>Hazır kayıtları (bağlantı ya da liste dosyası) eski listenin yerine koyar ve çalar.</summary>
    /// <param name="from">Varsa bu yoldaki parçadan başlanır.</param>
    public void Open(IReadOnlyList<Track> tracks, string? note = null, string? from = null)
    {
        TurnOffAmbience();
        LeavePlaces();
        Playlist.Replace(tracks);
        string? prefix = tracks.Count > 1 ? $"{tracks.Count} parça" : null;
        if (note is not null) prefix = prefix is null ? note : $"{prefix}, {note}";
        PlayIndex(FirstOf(tracks.Count, from), prefix);
    }

    public void Add(IReadOnlyList<Track> tracks)
    {
        if (Playlist.Count == 0) SelectedIndex = 0;
        Playlist.Add(tracks);
        Say?.Invoke(tracks.Count == 1 ? $"Listeye eklendi: {tracks[0].Name}" : $"Listeye {tracks.Count} parça eklendi", true);
    }

    /// <summary>Canlı yayın koptuysa birkaç kez yeniden bağlanmayı dener. Denenecekse true döner.</summary>
    private bool TryReconnect()
    {
        if (_liveSince != 0 && Environment.TickCount64 - _liveSince > 60_000) _reconnects = 0;
        _liveSince = 0;
        if (_reconnects >= MaxReconnects) { _reconnects = 0; return false; }
        if (_reconnects++ == 0) Say?.Invoke("Yayın kesildi, yeniden bağlanılıyor", false);
        int number = _startNumber, index = Playlist.CurrentIndex;
        _ = Task.Delay(Math.Min(8000, 500 << _reconnects)).ContinueWith(_ => _post(() =>
        {
            // Beklerken kullanıcı başka bir şey istediyse karışma.
            if (number == _startNumber && index == Playlist.CurrentIndex) Start(index, reconnecting: true);
        }), TaskScheduler.Default);
        return true;
    }
}
