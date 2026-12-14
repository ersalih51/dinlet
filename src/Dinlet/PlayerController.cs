using Dinlet.Core;
using Dinlet.Core.Audio;

namespace Dinlet;

/// <summary>
/// Çalarla listeyi birbirine bağlar: "sonraki", "durdur", "dosyaları aç" gibi isteklerin davranışı buradadır.
/// Pencereden bağımsızdır; söylenecekleri <see cref="Say"/> ile bildirir. Bütün üyeler pencere iş parçacığında çağrılır.
/// </summary>
internal sealed partial class PlayerController : IDisposable
{
    private const int MaxFailures = 200;        // art arda bu kadar parça açılamazsa aramaktan vazgeçilir
    private readonly Storage _storage;
    private readonly Action<Action> _post;      // ses motorundan gelen olayları pencereye taşır
    private readonly AudioEngine _engine = new();
    private bool _externalBatch;                // Windows menüsünden gelen dosyalar aynı toplu seçimin parçası mı
    private long _externalBatchTime;

    public PlayerController(Storage storage, Action<Action> post)
    {
        _storage = storage;
        _post = post;
        Settings = storage.LoadSettings();
        SavedPlaylist saved = storage.LoadPlaylist();
        Playlist.Replace(saved.Tracks(), saved.Current);
        _positions = storage.LoadPositions();
        Bookmarks = storage.LoadBookmarks();
        SelectedIndex = Playlist.CurrentIndex;
        Playlist.Changed += () => Updated?.Invoke();

        PushSettings();
        _engine.AmbienceFailed += () => _post(OnAmbienceFailed);
        _engine.TrackEnding += () => _post(OnTrackEnding);
        _engine.TrackEnded += error => _post(() => OnTrackEnded(error));
        _engine.OutputFailed += message => _post(() => { Say?.Invoke(message, false); Updated?.Invoke(); });
    }

    /// <summary>Bütün ayarları ses motoruna ve listeye işler.</summary>
    private void PushSettings()
    {
        Playlist.Shuffle = Settings.Shuffle;
        Playlist.Repeat = Settings.Repeat;
        _engine.SetVolume(Settings.Volume);
        _engine.SetBalance(Settings.Balance);
        _engine.SetAmbienceVolume(Settings.AmbienceVolume);
        _engine.SetDevice(Settings.OutputDevice);
        _engine.SetSpeed(Settings.Speed);
        _engine.SetEffects(Settings.Effects);
        _engine.SetCrossfade(Settings.CrossfadeSeconds * 1000);
    }

    public Settings Settings { get; }
    public Playlist Playlist { get; } = new();
    /// <summary>Listede seçili olan kayıt; çalan kayıttan farklı olabilir.</summary>
    public int SelectedIndex { get; set; }
    public bool StopAfterCurrent { get; private set; }
    public PlayState State => _engine.State;
    public TimeSpan Position => _engine.Position;
    public TimeSpan Duration => _engine.Duration;

    /// <summary>Ekran okuyucuya söylenecek metin; ikinci değer doğruysa önceki konuşma kesilir.</summary>
    public event Action<string, bool>? Say;
    /// <summary>Geçerli kayıt değişti; seçim de ona taşınabilir.</summary>
    public event Action? TrackChanged;
    public event Action? Updated;

    // ---- Oynatma ----

    /// <summary>X: her zaman baştan çalar; durmuşken seçili kaydı, çalarken ya da duraklatılmışken geçerli kaydı.</summary>
    public void Play()
    {
        if (Playlist.Count == 0) { Say?.Invoke("Çalma listesi boş", true); return; }
        if (_engine.State == PlayState.Stopped) PlaySelected(fromStart: true);
        else Start(Playlist.CurrentIndex, fromStart: true);
    }

    /// <summary>
    /// Enter: seçili kaydı çalar. Kalınan yer hatırlanıyorsa oradan sürer; zaten çalan kayıt baştan başlar.
    /// </summary>
    public void PlaySelected() => PlaySelected(fromStart: false);

    /// <summary>Dinlet açılırken: liste boşsa ya da bir şey zaten çalıyorsa sessiz kalır.</summary>
    public void PlayOnStart()
    {
        if (Settings.PlayOnStart && Playlist.Count > 0 && _engine.State == PlayState.Stopped) PlaySelected();
    }

    private void PlaySelected(bool fromStart)
    {
        int index = SelectedIndex >= 0 && SelectedIndex < Playlist.Count ? SelectedIndex : Playlist.CurrentIndex;
        if (index < 0) { Say?.Invoke("Çalma listesi boş", true); return; }
        PlayIndex(index, fromStart: fromStart);
    }

    public void PlayIndex(int index, string? prefix = null, bool fromStart = false)
    {
        bool changed = index != Playlist.CurrentIndex || _engine.State == PlayState.Stopped || prefix is not null;
        Playlist.SetCurrent(index);
        Start(index, announce: changed, prefix: prefix, fromStart: fromStart || !changed && _engine.State == PlayState.Playing);
    }

    public void TogglePause()
    {
        if (_engine.State == PlayState.Playing) { _engine.Pause(); SayState("Duraklatıldı"); }
        else if (_engine.State == PlayState.Paused)
        {
            // Duraklatılan canlı yayının bağlantısı bayatlar; yeniden bağlanıp şu anki yayından sürülür.
            if (_engine.IsLive) Start(Playlist.CurrentIndex); else _engine.Resume();
            SayState("Devam ediyor");
        }
        // Durmuşken C yalnızca hatırlanan bir yer varsa iş görür: kayıt oradan sürer.
        else if (!_engine.IsConnecting && Selected() is { } track && HasPosition(track)) PlaySelected();
    }

    /// <summary>
    /// Boşluk ve klavyedeki çal tuşu: durmuşsa seçili kaydı çalar, çalıyorsa duraklatır. Kalınan yer hatırlanıyorsa oradan sürer.
    /// Yayına bağlanırken yeniden basılınca bağlantı baştan başlamaz.
    /// </summary>
    public void PlayOrPause()
    {
        if (_engine.State != PlayState.Stopped) TogglePause();
        else if (!_engine.IsConnecting) PlaySelected();
    }

    private Track? Selected() =>
        SelectedIndex >= 0 && SelectedIndex < Playlist.Count ? Playlist.Items[SelectedIndex] : Playlist.Current;

    /// <summary>Kaydın söylenecek adı; tercih açıksa Winamp'taki gibi önce sıra numarası gelir.</summary>
    public string NameAt(int index) => Settings.AnnounceNumber && Playlist.Count > 1
        ? $"{index + 1}, {Playlist.Items[index].Name}" : Playlist.Items[index].Name;

    public void Stop(bool slowly = false)
    {
        Stop(slowly ? 3000 : null);
        PauseTags();
    }

    /// <param name="keepAmbience">Hemen ardından başka parça başlayacak; arka plan sesi sürsün.</param>
    private void Stop(int? fadeMs = null, bool announce = true, bool keepAmbience = false)
    {
        RememberPosition();
        _active = null;
        _startNumber++;
        StopAfterCurrent = false;
        if (_engine.State != PlayState.Stopped && announce) SayState("Durduruldu");
        _engine.Stop(fadeMs, keepAmbience);
        if (!keepAmbience) AmbienceOn = false;
        // Durdurmaya neden olan işin kendi sözü kaydınkini kesmesin diye biraz sonra söylenir.
        if (EndRecording() is { } note) _post(() => Say?.Invoke(note, false));
    }

    private void SayState(string text)
    {
        if (Settings.AnnouncePause) Say?.Invoke(text, true);
    }

    public void ToggleStopAfterCurrent()
    {
        if (_engine.State == PlayState.Stopped) { Say?.Invoke("Çalan parça yok", true); return; }
        StopAfterCurrent = !StopAfterCurrent;
        Say?.Invoke(StopAfterCurrent ? "Bu parça bitince durulacak" : "Liste çalmaya devam edecek", true);
    }

    public void Next() => Step(forward: true);
    public void Previous() => Step(forward: false);

    /// <summary>Numara tuşlarıyla on kayıt ileri ya da geri.</summary>
    public void Jump(int offset)
    {
        if (Playlist.Count == 0) { Say?.Invoke("Çalma listesi boş", true); return; }
        GoTo(Math.Clamp(Playlist.CurrentIndex + offset, 0, Playlist.Count - 1), backwards: false);
    }

    private void Step(bool forward)
    {
        if (Playlist.Count == 0) { Say?.Invoke("Çalma listesi boş", true); return; }
        int index = forward ? Playlist.FindNext(automatic: false) : Playlist.FindPrevious();
        if (index < 0) { Say?.Invoke(forward ? "Listenin sonu" : "Listenin başı", true); return; }
        GoTo(index, backwards: !forward);
    }

    private void GoTo(int index, bool backwards)
    {
        if (backwards) Playlist.SetCurrentBackwards(index); else Playlist.SetCurrent(index);
        if (_engine.State == PlayState.Stopped && !_engine.IsConnecting)
        {
            // Winamp'taki gibi: durmuşken yalnızca kayıt değişir, çalma başlamaz.
            TrackChanged?.Invoke();
            Updated?.Invoke();
            if (!Settings.AnnounceTrack) return;
            EnsureTag(Playlist.Items[index]);
            Say?.Invoke(NameAt(index), true);
        }
        else Start(index, announce: true, skip: backwards ? -1 : 1);
    }

    /// <param name="skip">Dosya açılamazsa hangi yönde devam edileceği; 0 ise durulur.</param>
    /// <param name="fromStart">Kalınan yer varsa bile baştan çal.</param>
    /// <param name="overlap">Çalan parçanın üstüne açılarak gelsin (geçiş).</param>
    /// <param name="from">Verilirse kayıt tam bu yerden başlar (yer imi).</param>
    private void Start(int index, bool announce = false, int skip = 0, bool automatic = false, string? prefix = null,
        bool interrupt = true, int failures = 0, bool fromStart = false, TimeSpan? from = null, bool reconnecting = false,
        bool overlap = false)
    {
        Track track = Playlist.Items[index];
        // Başka bir şey açılıyorsa kayıt biter; aynı yayın sürüyor ya da yeniden bağlanılıyorsa devam eder.
        string? recorded = _recorder is { } r && r.Link != track.Path ? EndRecording() : null;
        if (recorded is not null) prefix = prefix is null ? recorded : $"{recorded}. {prefix}";
        if (!reconnecting) ForgetStreamTitle();
        RememberPosition();
        _active = null;
        _startNumber++;
        if (!reconnecting) _reconnects = 0;
        bool link = Links.IsLink(track.Path);
        if (link && !reconnecting) Say?.Invoke("Bağlanıyor", interrupt);
        if (!link) ResumeTags();
        if (fromStart) _positions.Remove(track.Path);
        TimeSpan start = from ?? TakePosition(track);
        _engine.Play(track.Path, error => _post(() =>
        {
            Updated?.Invoke();
            if (error is null)
            {
                _active = track;
                EnsureTag(track);
                FollowBookmarks(track);
                string name = prefix is null && index < Playlist.Count && Playlist.Items[index] == track ? NameAt(index) : track.Name;
                if (_engine.IsLive) _liveSince = Environment.TickCount64;
                string text = announce && (automatic ? Settings.AnnounceNextTrack : Settings.AnnounceTrack) ? name : "";
                if (failures > 1) prefix = $"Art arda {failures} parça açılamadı";
                if (prefix is not null) text = text.Length > 0 ? $"{prefix}. {text}" : prefix;
                if (from is null && start > TimeSpan.Zero && Settings.AnnounceResume)
                    text += $"{(text.Length > 0 ? ". " : "")}Kaldığı yerden, {TimeText.Spoken(start)}";
                if (text.Length > 0) Say?.Invoke(text, interrupt);
                return;
            }
            if (reconnecting && error.IsFileProblem && TryReconnect()) return;
            // Disk takılı değilse binlerce parça art arda açılamaz: yalnızca ilki adıyla, ötekilerin sayısı söylenir.
            if (failures == 0) Say?.Invoke($"{(recorded is null ? "" : recorded + ". ")}{error.Message}: {track.Name}", interrupt);
            int next = skip == 0 || !error.IsFileProblem || failures + 1 >= Math.Min(Playlist.Count, MaxFailures) ? -1
                : skip > 0 ? Playlist.FindNext(automatic: false) : Playlist.FindPrevious();
            if (next < 0)
            {
                if (failures > 0) Say?.Invoke($"Art arda {failures + 1} parça açılamadı, çalma durdu. Dosyaların diski takılı olmayabilir", false);
                if (overlap || AmbienceOn) Stop(announce: false);
                return;
            }
            if (skip > 0) Playlist.SetCurrent(next); else Playlist.SetCurrentBackwards(next);
            Start(next, true, skip, automatic, null, interrupt: false, failures + 1, overlap: overlap);
        }), start, overlap);
        TrackChanged?.Invoke();
        Updated?.Invoke();
    }

    /// <summary>
    /// Geçiş açıkken parçanın sonuna yaklaşıldı. Üst üste binecek bir parça yoksa hiçbir şey yapılmaz;
    /// parça olağan biçimde sonuna kadar çalar.
    /// </summary>
    private void OnTrackEnding()
    {
        if (_active is not { } ending || StopAfterCurrent || _engine.State != PlayState.Playing) return;
        if (Playlist.Repeat == RepeatMode.One) return;
        int next = Playlist.FindNext(automatic: true);
        if (next < 0 || next == Playlist.CurrentIndex || Links.IsLink(Playlist.Items[next].Path)) return;
        _active = null; // sonuna gelindi; kaldığı yer olarak saklanmasın
        _positions.Remove(ending.Path);
        Playlist.SetCurrent(next);
        Start(next, announce: true, skip: 1, automatic: true, overlap: true);
    }

    private void OnTrackEnded(string? error)
    {
        if (_active is null) return; // bu arada yeni parça istendi
        Track? ended = _active;
        _active = null;
        if (_liveSince != 0 && !StopAfterCurrent && TryReconnect()) return;
        _liveSince = 0;
        // Sonuna kadar dinlenen kayıt bir dahaki sefere baştan başlasın.
        if (error is null && ended is not null) _positions.Remove(ended.Path);
        if (error is not null) Say?.Invoke($"{error}: {Playlist.Current?.Name}", false);
        int next = StopAfterCurrent ? -1 : Playlist.FindNext(automatic: true);
        if (next < 0)
        {
            if (!StopAfterCurrent && Settings.AnnounceNextTrack) Say?.Invoke("Liste bitti", false);
            Stop(announce: false);
            return;
        }
        bool same = next == Playlist.CurrentIndex;
        Playlist.SetCurrent(next);
        Start(next, announce: !same, skip: 1, automatic: true, interrupt: error is null);
    }

    public void SeekBy(TimeSpan offset)
    {
        if (_engine.IsLive) Say?.Invoke("Canlı yayın sarılamaz", true); else _engine.SeekBy(offset);
    }

    public void SeekTo(TimeSpan position) => _engine.SeekTo(position);

    public void ChangeVolume(int direction) => SetVolume(Settings.Volume + direction * Settings.VolumeStep);

    public void SetVolume(int volume)
    {
        Settings.Volume = Math.Clamp(volume, 0, 100);
        _engine.SetVolume(Settings.Volume);
        if (Settings.AnnounceVolume) Say?.Invoke($"Ses yüzde {Settings.Volume}", true);
        Updated?.Invoke();
    }

    // ---- Sesli bilgi ----

    public void SayTime()
    {
        if (_engine.State == PlayState.Stopped) { Say?.Invoke(_engine.IsConnecting ? "Bağlanıyor" : "Çalan parça yok", true); return; }
        if (_engine.IsLive) { Say?.Invoke($"Canlı yayın, {TimeText.Spoken(Position)} oldu", true); return; }
        TimeSpan left = Duration - Position;
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        Say?.Invoke($"Geçen {TimeText.Spoken(Position)}, kalan {TimeText.Spoken(left)}", true);
    }

    public void SayName()
    {
        string state = _engine.State switch
        {
            PlayState.Paused => "Duraklatıldı: ",
            PlayState.Stopped => "Durduruldu: ",
            _ => "",
        };
        if (Playlist.Current is { } t) EnsureTag(t);
        string recording = !IsRecording ? "" : $". Kaydediliyor, {TimeText.Spoken(RecordedTime)}";
        Say?.Invoke(Playlist.Current is { } track ? state + track.Name + recording : "Çalma listesi boş", true);
        if (_engine.IsLive && _engine.State == PlayState.Playing) AskStreamTitle(wanted: true);
    }

    // ---- Liste ----

    /// <summary>Eski listenin yerine geçer ve hemen çalar.</summary>
    public void Open(IReadOnlyList<string> files) => Open(files, from: null);

    /// <param name="from">Varsa bu yoldaki parçadan başlanır.</param>
    public void Open(IReadOnlyList<string> files, string? from)
    {
        if (files.Count == 0) { Say?.Invoke("Ses dosyası bulunamadı", true); return; }
        TurnOffAmbience();
        LeavePlaces();
        Playlist.Replace(files);
        PlayIndex(FirstOf(files.Count, from), files.Count > 1 ? $"{files.Count} parça" : null);
    }

    public void Add(IReadOnlyList<string> files)
    {
        if (files.Count == 0) { Say?.Invoke("Ses dosyası bulunamadı", true); return; }
        bool wasEmpty = Playlist.Count == 0;
        Playlist.Add(files);
        if (wasEmpty) SelectedIndex = 0;
        EnsureTag(Playlist.Items[^1]);
        Say?.Invoke(files.Count == 1
            ? $"Listeye eklendi: {Playlist.Items[^1].Name}"
            : $"Listeye {files.Count} parça eklendi", true);
    }

    /// <summary>
    /// Windows menüsünden "Dinlet ile yürüt". Birden çok dosya seçilince Windows her dosyayı ayrı ayrı gönderir;
    /// kısa arayla gelenler aynı listede toplanır.
    /// </summary>
    public void OpenFromWindows(IReadOnlyList<string> files)
    {
        long now = Environment.TickCount64;
        if (_externalBatch && now - _externalBatchTime < 2000 && files.Count > 0)
        {
            Playlist.Add(files);
            Playlist.Sort(ListOrder.Path);
            SelectedIndex = Playlist.CurrentIndex;
            TrackChanged?.Invoke();
        }
        else Open(files);
        _externalBatch = files.Count > 0;
        _externalBatchTime = now;
    }

    public void Remove(IReadOnlyCollection<int> indexes)
    {
        if (indexes.Count == 0 || Playlist.Count == 0) { Say?.Invoke("Çalma listesi boş", true); return; }
        string what = indexes.Count == 1 ? Playlist.Items[indexes.First()].Name : $"{indexes.Count} parça";
        int current = Playlist.CurrentIndex;
        var places = indexes.ToHashSet();
        bool removesCurrent = places.Contains(current);
        bool anyAfter = Enumerable.Range(current + 1, Playlist.Count - current - 1).Any(i => !places.Contains(i));
        bool playing = _engine.State == PlayState.Playing;

        SelectedIndex = indexes.Min();
        if (removesCurrent) Stop(announce: false, keepAmbience: playing && anyAfter);
        Playlist.Remove(indexes);
        SelectedIndex = Math.Min(SelectedIndex, Playlist.Count - 1);
        Say?.Invoke($"Listeden kaldırıldı: {what}", true);
        if (removesCurrent && playing && anyAfter) Start(Playlist.CurrentIndex, announce: true, skip: 1, interrupt: false);
        Updated?.Invoke();
    }

    public void Clear()
    {
        Stop(announce: false);
        LeavePlaces();
        Playlist.Clear();
        SelectedIndex = -1;
        Say?.Invoke("Çalma listesi temizlendi", true);
    }

    public void Move(int step)
    {
        int target = Playlist.Move(SelectedIndex, step);
        if (target < 0) { Say?.Invoke(step < 0 ? "Listenin başı" : "Listenin sonu", true); return; }
        SelectedIndex = target;
        Updated?.Invoke();
        Say?.Invoke($"{target + 1}. sıraya taşındı", true);
    }

    public void Sort(ListOrder? order)
    {
        if (Playlist.Count == 0) { Say?.Invoke("Çalma listesi boş", true); return; }
        if (order is { } o) Playlist.Sort(o); else Playlist.Reverse();
        SelectedIndex = Playlist.CurrentIndex;
        TrackChanged?.Invoke();
        Say?.Invoke(order switch
        {
            ListOrder.Name => "Ada göre sıralandı",
            ListOrder.Path => "Klasöre göre sıralandı",
            _ => "Sıralama ters çevrildi",
        }, true);
    }

    public void ToggleShuffle()
    {
        Settings.Shuffle = Playlist.Shuffle = !Playlist.Shuffle;
        if (Settings.AnnounceShuffle) Say?.Invoke(Settings.Shuffle ? "Karıştırma açık" : "Karıştırma kapalı", true);
        Updated?.Invoke();
    }

    public void SetRepeat(RepeatMode mode)
    {
        Settings.Repeat = Playlist.Repeat = mode;
        if (Settings.AnnounceRepeat) Say?.Invoke(RepeatText(mode), true);
        Updated?.Invoke();
    }

    public void CycleRepeat() => SetRepeat(Playlist.Repeat switch
    {
        RepeatMode.Off => RepeatMode.All,
        RepeatMode.All => RepeatMode.One,
        _ => RepeatMode.Off,
    });

    public static string RepeatText(RepeatMode mode) => mode switch
    {
        RepeatMode.One => "Tek parça tekrarlanıyor",
        RepeatMode.All => "Bütün liste tekrarlanıyor",
        _ => "Tekrar kapalı",
    };

    // ---- Ayarlar ----

    public void ToggleAnnounceTrack()
    {
        // Tek tuş iki ayarı birlikte değiştirir; ayrı ayrı seçmek için Tercihler penceresi var.
        Settings.AnnounceTrack = Settings.AnnounceNextTrack = !(Settings.AnnounceTrack || Settings.AnnounceNextTrack);
        Say?.Invoke(Settings.AnnounceTrack ? "Parça adı okuma açık" : "Parça adı okuma kapalı", true);
    }

    public void ToggleAnnounceVolume()
    {
        Settings.AnnounceVolume = !Settings.AnnounceVolume;
        Say?.Invoke(Settings.AnnounceVolume ? "Ses düzeyini söyleme açık" : "Ses düzeyini söyleme kapalı", true);
    }

    /// <summary>Tercihler penceresinde yapılan değişiklikleri geçerli kılar ve saklar.</summary>
    public void ApplySettings()
    {
        _engine.SetCrossfade(Settings.CrossfadeSeconds * 1000);
        _engine.SetDevice(Settings.OutputDevice);
        ApplyTagSetting();
        SaveInBackground();
    }

    private readonly Lock _listGate = new();
    private int _listVersion, _listWritten;

    /// <summary>Çalışırken yapılan saklama: uzun listenin diske yazılması pencereyi bekletmez.</summary>
    public void SaveInBackground()
    {
        if (!SaveSmall()) return;
        (SavedPlaylist list, int version) = (SavedPlaylist.From(Playlist), ++_listVersion);
        Task.Run(() =>
        {
            try { WriteList(list, version); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // kapanırken yeniden denenir ve söylenir
        });
    }

    /// <summary>Geç kalan eski bir yazma, yenisinin üstüne yazmaz.</summary>
    private void WriteList(SavedPlaylist list, int version)
    {
        lock (_listGate)
        {
            if (version < _listWritten) return;
            _storage.SavePlaylist(list);
            _listWritten = version;
        }
    }

    private bool SaveSmall()
    {
        RememberPosition(closing: true);
        RememberPlaces();
        try
        {
            _storage.SavePositions(_positions);
            _storage.SaveSettings(Settings);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Ayarları ve listeyi saklar. Disk dolu gibi bir sorun programı kapatmaz; başarısızsa false döner.</summary>
    public bool Save()
    {
        if (!SaveSmall()) return false;
        try
        {
            WriteList(SavedPlaylist.From(Playlist), ++_listVersion);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public void Dispose()
    {
        _tagStop = true;
        _tagTask?.Wait(5000); // o ana kadar okunan adlar saklansın, dosya yarım kalmasın
        _engine.Dispose();
        FinishRecordings();
    }
}
