using Dinlet.Core;
using Dinlet.Core.Audio;

namespace Dinlet;

/// <summary>Sıraya alma, parça etiketleri, radyodaki şarkının adı ve sağ sol denge.</summary>
internal sealed partial class PlayerController
{
    private const int BalanceStep = 10, TitleInterval = 20_000;

    private readonly Lock _tagGate = new();
    private Task? _tagTask;
    private Track[]? _tagWaiting;               // okuyan işe bırakılan yeni liste
    private volatile bool _tagStop;
    private volatile bool _tagPaused;           // kullanıcı durdurdu; dosyalara dokunulmasın
    private bool _noTitleTold;
    private long _titleAsked;

    /// <summary>Radyoda çaldığı bilinen son şarkı.</summary>
    public string? StreamTitle { get; private set; }

    // ---- Sıraya alma ----

    public void ToggleQueue(IReadOnlyCollection<int> indexes)
    {
        if (indexes.Count == 0 || Playlist.Count == 0) { Say?.Invoke("Çalma listesi boş", true); return; }
        if (indexes.Count == 1)
        {
            Track track = Playlist.Items[indexes.First()];
            EnsureTag(track);
            int place = Playlist.ToggleQueue(indexes.First());
            Say?.Invoke(place switch
            {
                0 => $"Sıradan çıkarıldı: {track.Name}",
                1 => $"Sıraya alındı: {track.Name}. Bundan sonra çalacak",
                _ => $"Sıraya alındı: {track.Name}. Önünde {place - 1} parça var",
            }, true);
        }
        else
        {
            // Çoklu seçimde bir kısmı zaten sıradaysa onlar yerinde kalır.
            int fresh = Playlist.Enqueue(indexes);
            Say?.Invoke(fresh > 0 ? $"{fresh} parça sıraya alındı" : "Seçili parçalar zaten sırada", true);
        }
        Updated?.Invoke();
    }

    public void SayQueue()
    {
        const int most = 5;
        IReadOnlyList<Track> queue = Playlist.Queue;
        if (queue.Count == 0) { Say?.Invoke("Sıraya alınmış parça yok", true); return; }
        string names = string.Join(", ", queue.Take(most).Select(t => t.Name));
        Say?.Invoke($"Sırada {queue.Count} parça: {names}{(queue.Count > most ? $" ve {queue.Count - most} parça daha" : "")}", true);
    }

    public void ClearQueue()
    {
        Say?.Invoke(Playlist.Queue.Count == 0 ? "Sıraya alınmış parça yok" : "Sıra boşaltıldı, liste düzeniyle sürecek", true);
        Playlist.ClearQueue();
        Updated?.Invoke();
    }

    // ---- Liste düzenleme ----

    public void Randomize()
    {
        if (Playlist.Count == 0) { Say?.Invoke("Çalma listesi boş", true); return; }
        Playlist.Randomize();
        SelectedIndex = Playlist.CurrentIndex;
        TrackChanged?.Invoke();
        Say?.Invoke("Liste rastgele sıralandı", true);
    }

    /// <summary>Dosyası artık yerinde olmayan kayıtlar. Ağdaki dosyalar bekletebildiği için arka planda çağrılmalıdır.</summary>
    public static List<Track> FindMissing(IEnumerable<Track> tracks) =>
        [.. tracks.AsParallel().AsOrdered().Where(t => !Links.IsLink(t.Path) && !File.Exists(t.Path))];

    public void RemoveTracks(IReadOnlyCollection<Track> tracks)
    {
        var gone = tracks.ToHashSet();
        Remove([.. Enumerable.Range(0, Playlist.Count).Where(i => gone.Contains(Playlist.Items[i]))]);
    }

    // ---- Parça etiketleri ----

    /// <summary>Pencere hazır olunca bir kez çağrılır; liste değiştikçe yeni kayıtların etiketleri de okunur.</summary>
    public void StartTags()
    {
        Playlist.Changed += LoadTags;
        LoadTags();
    }

    /// <summary>
    /// Etiketleri arka planda okur, adlar geldikçe listeye işler. Okuma sürerken liste değişirse aynı iş yeni listeyle sürer.
    /// </summary>
    private void LoadTags()
    {
        _tagPaused = false;
        Track[] waiting = Settings.UseTags ? Playlist.Items.Where(NeedsTag).ToArray() : [];
        lock (_tagGate)
        {
            if (_tagTask is null && waiting.Length == 0) return;
            _tagWaiting = waiting;
            _tagTask ??= Task.Run(ReadTags);
        }
    }

    /// <summary>
    /// Durdurulunca etiket okuma da durur ki taşınabilir disk güvenle çıkarılabilsin.
    /// Dosya çalmaya başlayınca ya da liste değişince kalanlar okunur.
    /// </summary>
    private void PauseTags() => _tagPaused = true;

    private void ResumeTags()
    {
        if (_tagPaused) LoadTags();
    }

    private void ReadTags()
    {
        TagCache tags = _storage.LoadTags();
        while (true)
        {
            Track[]? list;
            lock (_tagGate) (list, _tagWaiting) = (_tagWaiting, null);
            if (list is null || _tagStop)
            {
                SaveTags(tags);
                // Saklanan adlar bellekte tutulmaz; yeni dosya eklenirse diskten yeniden alınır.
                lock (_tagGate) if (_tagWaiting is null || _tagStop) { _tagTask = null; return; }
                continue;
            }
            // Önceki açılıştan bilinen adlar hemen görünür; dosyalar değişmiş mi diye sonra tek tek bakılır.
            Send([.. list.Select(t => (t, tags.Peek(t.Path))).Where(t => t.Item2 is not null)], final: false);
            var ready = new List<(Track, string?)>();
            long sent = Environment.TickCount64;
            foreach (Track track in list)
            {
                if (_tagStop || _tagPaused || Volatile.Read(ref _tagWaiting) is not null) break;
                if (track.TagRead) continue;
                ready.Add((track, tags.NameOf(track.Path)));
                if (Environment.TickCount64 - sent < 200) continue;
                Send(ready, final: true);
                ready = [];
                sent = Environment.TickCount64;
            }
            Send(ready, final: true);
        }

        void Send(List<(Track Track, string? Name)> names, bool final)
        {
            if (names.Count == 0) return;
            _post(() =>
            {
                if (!Settings.UseTags) return;
                foreach ((Track track, string? name) in names)
                    if (final || !track.TagRead) (track.TagName, track.TagRead) = (name, final);
                Updated?.Invoke();
            });
        }
    }

    private void SaveTags(TagCache tags)
    {
        try { if (tags.TakeChanges() is { } items) _storage.SaveTags(items); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // bir dahaki sefere yeniden okunur
    }

    private static bool NeedsTag(Track track) => !track.TagRead && !Links.IsLink(track.Path);

    /// <summary>Adı hemen söylenecek kaydın etiketini bekler. Disk yavaşsa uzun sürmez, dosya adı söylenir.</summary>
    private void EnsureTag(Track track)
    {
        if (!Settings.UseTags || !NeedsTag(track)) return;
        Task<(string? Name, bool Read)> reading = Task.Run(() =>
            (TagReader.Read(track.Path, out bool read)?.DisplayName, read));
        if (reading.Wait(150) && reading.Result.Read) (track.TagName, track.TagRead) = (reading.Result.Name, true);
    }

    private void ApplyTagSetting()
    {
        if (!Settings.UseTags) foreach (Track t in Playlist.Items) (t.TagName, t.TagRead) = (null, false);
        LoadTags();
        Updated?.Invoke();
    }

    // ---- Radyoda çalan şarkı ----

    private void ForgetStreamTitle()
    {
        StreamTitle = null;
        _noTitleTold = false;
        _titleAsked = 0;
    }

    /// <summary>Tercih açıksa şarkının değişip değişmediğine arada bir bakar.</summary>
    private void WatchStreamTitle(long now)
    {
        if (!Settings.AnnounceStreamTitle || !_engine.IsLive || _engine.State != PlayState.Playing) return;
        if (_titleAsked != 0 && now - _titleAsked < TitleInterval) return;
        AskStreamTitle(wanted: false);
    }

    /// <param name="wanted">Kullanıcı sordu; yanıt her durumda söylenir.</param>
    private async void AskStreamTitle(bool wanted)
    {
        if (_active is not { } track) return;
        _titleAsked = Environment.TickCount64;
        int number = _startNumber;
        string? title = _engine.StreamTitle ?? await Links.StreamTitleAsync(track.Path);
        if (number != _startNumber || !_engine.IsLive) return; // bu arada başka bir şey açıldı
        if (title is null)
        {
            if (wanted && !_noTitleTold) Say?.Invoke("Bu yayın şarkı adı göndermiyor", false);
            _noTitleTold |= wanted;
            return;
        }
        bool changed = title != StreamTitle;
        StreamTitle = title;
        if (wanted) Say?.Invoke($"Çalan: {title}", false);
        else if (changed) Say?.Invoke(title, false);
        Updated?.Invoke();
    }

    // ---- Sağ sol denge ----

    public void ChangeBalance(int direction) => SetBalance(Settings.Balance + direction * BalanceStep);

    public void SetBalance(int balance)
    {
        Settings.Balance = Math.Clamp(balance, -100, 100);
        _engine.SetBalance(Settings.Balance);
        Say?.Invoke("Denge " + BalanceText(), true);
        Updated?.Invoke();
    }

    public string BalanceText() => Settings.Balance switch
    {
        0 => "ortada",
        -100 => "yalnızca solda",
        100 => "yalnızca sağda",
        < 0 => $"yüzde {-Settings.Balance} solda",
        _ => $"yüzde {Settings.Balance} sağda",
    };
}
