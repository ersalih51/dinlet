namespace Dinlet.Core;

/// <summary>Listedeki tek bir kayıt. Aynı dosya listede birden çok kez bulunabilir.</summary>
/// <param name="title">İnternet bağlantısının adı; dosyalarda boştur.</param>
public sealed class Track(string path, string? title = null)
{
    public string Path { get; } = path;
    public string? Title { get; } = title;
    /// <summary>Dosyanın ya da bağlantının kendi adı.</summary>
    public string PlainName { get; } = TextSearch.WithoutBroken(!string.IsNullOrWhiteSpace(title) ? title
        : Links.IsLink(path) ? Links.NameOf(path) : System.IO.Path.GetFileNameWithoutExtension(path));
    /// <summary>Etiketten gelen ad; etiket yoksa ya da kullanıcı dosya adlarını seçtiyse null.</summary>
    public string? TagName { get; set => field = value is null ? null : TextSearch.WithoutBroken(value); }
    /// <summary>Etikete bakıldı mı; işe yarar bir şey bulunmamış olabilir.</summary>
    public bool TagRead { get; set; }
    public string Name => TagName ?? PlainName;
}

public enum RepeatMode { Off, One, All }

public enum ListOrder { Name, Path }

/// <summary>
/// Çalma listesi: kayıtların sırası, hangisinin geçerli olduğu, karıştırma ve tekrarlama.
/// Ses çalmaz; yalnızca "sırada ne var" sorusunu yanıtlar.
/// </summary>
public sealed class Playlist(Random? random = null)
{
    private readonly Random _random = random ?? new Random();
    private readonly List<Track> _items = [];
    private readonly HashSet<Track> _played = [];   // karıştırmada bu turda çalınanlar
    private readonly List<Track> _history = [];     // karıştırmada "önceki" için geçmiş
    private readonly List<Track> _queue = [];       // "bundan sonra bunu çal" denenler
    private Track? _resumeAfter;                    // araya girenler bitince listenin süreceği yer
    private bool _shuffle;

    public IReadOnlyList<Track> Items => _items;
    public int Count => _items.Count;
    public int IndexOf(Track track) => _items.IndexOf(track);
    public int CurrentIndex { get; private set; } = -1;
    /// <summary>Bu yoldaki ilk parçanın yeri; yoksa -1.</summary>
    public int FindPath(string path) => _items.FindIndex(t => t.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
    public Track? Current => CurrentIndex >= 0 ? _items[CurrentIndex] : null;
    public RepeatMode Repeat { get; set; }

    public bool Shuffle
    {
        get => _shuffle;
        set { _shuffle = value; ResetShuffle(); }
    }

    /// <summary>Sıraya alınanlar, çalınacakları sırayla. Listenin düzenini değiştirmez.</summary>
    public IReadOnlyList<Track> Queue => _queue;

    /// <summary>Kaydı sıraya alır ya da sıradan çıkarır; kaçıncı olduğunu, çıkarıldıysa 0 döndürür.</summary>
    public int ToggleQueue(int index)
    {
        Track track = _items[index];
        if (_queue.Remove(track)) return 0;
        _queue.Add(track);
        return _queue.Count;
    }

    /// <summary>Kaydın sıradaki yeri; sırada değilse 0.</summary>
    public int PlaceInQueue(int index) => _queue.Count == 0 ? 0 : _queue.IndexOf(_items[index]) + 1;

    /// <summary>Henüz sırada olmayanları sıranın sonuna koyar; kaç tane koyduğunu döndürür.</summary>
    public int Enqueue(IEnumerable<int> indexes)
    {
        var known = _queue.ToHashSet();
        int before = _queue.Count;
        foreach (int i in indexes) if (known.Add(_items[i])) _queue.Add(_items[i]);
        return _queue.Count - before;
    }

    public void ClearQueue() => _queue.Clear();

    /// <summary>Listede herhangi bir değişiklik olunca tetiklenir.</summary>
    public event Action? Changed;

    public void Replace(IEnumerable<string> paths, int currentIndex = 0) => Replace(paths.Select(p => new Track(p)), currentIndex);

    public void Replace(IEnumerable<Track> tracks, int currentIndex = 0)
    {
        List<Track> list = tracks.ToList();
        _items.Clear();
        _items.AddRange(list);
        _queue.Clear();
        _resumeAfter = null;
        CurrentIndex = _items.Count == 0 ? -1 : Math.Clamp(currentIndex, 0, _items.Count - 1);
        ResetShuffle();
        Changed?.Invoke();
    }

    /// <summary>Sona ekler; eklenen kayıt sayısını döndürür.</summary>
    public int Add(IEnumerable<string> paths) => Add(paths.Select(p => new Track(p)));

    public int Add(IEnumerable<Track> tracks)
    {
        int before = _items.Count;
        _items.AddRange(tracks);
        if (CurrentIndex < 0 && _items.Count > 0) CurrentIndex = 0;
        if (_items.Count != before) Changed?.Invoke();
        return _items.Count - before;
    }

    public void Clear() => Replace(Enumerable.Empty<Track>());

    /// <summary>
    /// Verilen sıradaki kayıtları çıkarır. Geçerli kayıt çıkarılırsa yerine gelen kayıt geçerli olur.
    /// </summary>
    public void Remove(IEnumerable<int> indexes)
    {
        // Hepsi tek geçişte çıkarılır; teker teker çıkarmak on binlerce kayıtta beklettirirdi.
        var places = indexes.Where(i => i >= 0 && i < _items.Count).ToHashSet();
        if (_resumeAfter is { } resume)
        {
            int at = _items.IndexOf(resume);
            while (at >= 0 && places.Contains(at)) at--;
            _resumeAfter = at >= 0 ? _items[at] : null;
        }
        var gone = places.Select(i => _items[i]).ToHashSet();
        _played.ExceptWith(gone);
        _history.RemoveAll(gone.Contains);
        _queue.RemoveAll(gone.Contains);
        int before = places.Count(i => i < CurrentIndex), place = 0;
        _items.RemoveAll(_ => places.Contains(place++));
        CurrentIndex = Math.Min(CurrentIndex - before, _items.Count - 1);
        Changed?.Invoke();
    }

    /// <summary>Bir kaydı bir yukarı (-1) ya da bir aşağı (+1) taşır; yeni sırasını, taşınamazsa -1 döndürür.</summary>
    public int Move(int index, int step)
    {
        int target = index + step;
        if (index < 0 || index >= _items.Count || target < 0 || target >= _items.Count) return -1;
        (_items[index], _items[target]) = (_items[target], _items[index]);
        if (CurrentIndex == index) CurrentIndex = target;
        else if (CurrentIndex == target) CurrentIndex = index;
        Changed?.Invoke();
        return target;
    }

    public void Sort(ListOrder order) => Reorder(order == ListOrder.Name
        ? _items.OrderBy(t => t.Name, NaturalComparer.Instance)
        : NaturalComparer.SortByPath(_items, t => t.Path));

    /// <summary>Listeyi rastgele dizer. Geçerli kayıt başa gelir ki hiçbir kayıt arkada kalıp atlanmasın.</summary>
    public void Randomize()
    {
        Track? current = Current;
        Track[] rest = _items.Where(t => t != current).ToArray();
        _random.Shuffle(rest);
        Reorder(current is null ? rest : rest.Prepend(current));
    }

    public void Reverse() => Reorder(Enumerable.Reverse(_items));

    private void Reorder(IEnumerable<Track> ordered)
    {
        Track? current = Current;
        List<Track> list = ordered.ToList();
        _items.Clear();
        _items.AddRange(list);
        CurrentIndex = current is null ? -1 : _items.IndexOf(current);
        Changed?.Invoke();
    }

    /// <summary>Geçerli kaydı değiştirir ve karıştırma geçmişine işler.</summary>
    public void SetCurrent(int index)
    {
        if (index < 0 || index >= _items.Count) throw new ArgumentOutOfRangeException(nameof(index));
        if (_shuffle && Current is { } old && index != CurrentIndex) _history.Add(old);
        if (_queue.Count > 0 && _queue[0] == _items[index])
        {
            _queue.RemoveAt(0);
            _resumeAfter ??= Current;
        }
        else
        {
            // Kullanıcı başka bir yere gitti ya da sıra bitti: liste artık buradan sürer.
            _queue.Remove(_items[index]);
            _resumeAfter = null;
        }
        CurrentIndex = index;
        if (_shuffle) _played.Add(_items[index]);
    }

    /// <summary>Geri gidişi uygular: karıştırmada geçmişten düşer, böylece Z art arda basılınca geriye doğru gider.</summary>
    public void SetCurrentBackwards(int index)
    {
        if (_shuffle && _history.Count > 0)
        {
            _history.RemoveAt(_history.Count - 1);
            _resumeAfter = null;
            CurrentIndex = index;
        }
        else SetCurrent(index);
    }

    /// <summary>Sıradaki kaydın yerini bulur; liste bittiyse -1. <paramref name="automatic"/>: kayıt kendiliğinden bitti.</summary>
    public int FindNext(bool automatic)
    {
        if (_items.Count == 0) return -1;
        if (_queue.Count > 0) return _items.IndexOf(_queue[0]);
        int from = _resumeAfter is { } resume ? _items.IndexOf(resume) : CurrentIndex;
        if (automatic && Repeat == RepeatMode.One && from >= 0) return from;

        if (_shuffle)
        {
            if (Current is { } now) _played.Add(now);
            List<int> left = Unplayed();
            if (left.Count == 0)
            {
                if (Repeat != RepeatMode.All) return -1;
                _played.Clear();
                // Yeni tura az önce çalınan kayıtla başlanmasın.
                if (_items.Count > 1 && Current is { } last) _played.Add(last);
                left = Unplayed();
            }
            return left[_random.Next(left.Count)];
        }

        if (from + 1 < _items.Count) return from + 1;
        return Repeat == RepeatMode.All ? 0 : -1;
    }

    /// <summary>Önceki kaydın yerini bulur; yoksa -1.</summary>
    public int FindPrevious()
    {
        if (_items.Count == 0) return -1;
        if (_shuffle) return _history.Count == 0 ? -1 : _items.IndexOf(_history[^1]);
        if (_resumeAfter is { } resume) return _items.IndexOf(resume);
        if (CurrentIndex > 0) return CurrentIndex - 1;
        return Repeat == RepeatMode.All ? _items.Count - 1 : -1;
    }

    private List<int> Unplayed() =>
        Enumerable.Range(0, _items.Count).Where(i => !_played.Contains(_items[i])).ToList();

    private void ResetShuffle()
    {
        _played.Clear();
        _history.Clear();
    }
}
