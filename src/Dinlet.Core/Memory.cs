namespace Dinlet.Core;

/// <summary>Bir kayıtta kalınan yer.</summary>
/// <param name="Once">Kısa bir kayıt program kapanırken yarım kaldı: yalnızca bir kez kaldığı yerden sürer.</param>
public sealed record SavedPosition(string Path, double Seconds, DateTime When, bool Once = false);

/// <summary>Kayıtlarda kalınan yerler. Sonsuza kadar büyümesin diye en eskiler silinir.</summary>
public sealed class Positions
{
    private const int Limit = 2000;
    private readonly Dictionary<string, SavedPosition> _items;

    public Positions(IEnumerable<SavedPosition>? saved = null)
    {
        _items = new(StringComparer.OrdinalIgnoreCase);
        foreach (SavedPosition p in saved ?? [])
            if (p is { Path.Length: > 0 } && double.IsFinite(p.Seconds) && p.Seconds > 0) _items[p.Path] = p;
    }

    public IReadOnlyCollection<SavedPosition> Items => _items.Values;

    public SavedPosition? Find(string path) => _items.GetValueOrDefault(path);
    public bool Remove(string path) => _items.Remove(path);
    public void Clear() => _items.Clear();

    /// <summary>Yedekteki yerleri ekler; aynı parça için buradaki daha yeniyse o kalır.</summary>
    public void Merge(IEnumerable<SavedPosition> saved)
    {
        foreach (SavedPosition p in new Positions(saved).Items)
            if (Find(p.Path) is not { } own || own.When < p.When) _items[p.Path] = p;
        while (_items.Count > Limit) _items.Remove(_items.Values.MinBy(p => p.When)!.Path);
    }

    /// <summary>
    /// Kalınan yeri saklar. Daha başındaysa ya da bitmek üzereyse saklamaz; o kayıt bir dahaki sefere baştan çalsın.
    /// </summary>
    /// <param name="minimumMinutes">Bundan kısa kayıtlar hatırlanmaz; 0 hepsini hatırlar, eksi değer özelliği kapatır.</param>
    /// <param name="closing">Program kapanıyor: yarım kalan kısa kayıt da bir kereliğine hatırlanır.</param>
    public void Store(string path, TimeSpan position, TimeSpan duration, int minimumMinutes, bool closing = false)
    {
        if (minimumMinutes < 0 || duration <= TimeSpan.Zero) return;
        bool isLong = duration >= TimeSpan.FromMinutes(minimumMinutes);
        if (position < TimeSpan.FromSeconds(10) || duration - position < TimeSpan.FromSeconds(10) || !isLong && !closing)
        {
            _items.Remove(path);
            return;
        }
        _items[path] = new SavedPosition(path, Math.Round(position.TotalSeconds, 2), DateTime.UtcNow, !isLong);
        if (_items.Count > Limit) _items.Remove(_items.Values.MinBy(p => p.When)!.Path);
    }
}

/// <param name="Track">Kaydın görünen adı; dosya taşınsa bile listede anlaşılır kalsın.</param>
public sealed record Bookmark(string Path, string Track, string Name, double Seconds)
{
    public TimeSpan Time => TimeSpan.FromSeconds(Seconds);
    /// <summary>Dosyanın izi (bkz. <see cref="FileIdentity"/>); taşınınca ya da adı değişince tanınması için.</summary>
    public string? FileId { get; set; }
}

/// <summary>Bütün kayıtların yer imleri; kayıt ve zaman sırasıyla tutulur.</summary>
public sealed class Bookmarks
{
    private readonly List<Bookmark> _items;

    public Bookmarks(IEnumerable<Bookmark>? saved = null)
    {
        _items = (saved ?? []).Where(b => b is { Path.Length: > 0, Name: not null, Track: not null } && double.IsFinite(b.Seconds) && b.Seconds >= 0).ToList();
        Sort();
    }

    public IReadOnlyList<Bookmark> Items => _items;
    public IEnumerable<Bookmark> Of(string path) => _items.Where(b => Same(b.Path, path));

    public void Add(Bookmark bookmark) { _items.Add(bookmark); Sort(); }
    public void Remove(Bookmark bookmark) => _items.Remove(bookmark);
    public void Clear() => _items.Clear();

    public Bookmark Rename(Bookmark bookmark, string name)
    {
        int index = _items.IndexOf(bookmark);
        if (index < 0) return bookmark; // bu arada dosyası taşınmış bulunup yenilendi
        return _items[index] = bookmark with { Name = name };
    }

    /// <summary>Dosyanın izini yer imlerine yazar. Bir şey değiştiyse doğru döner.</summary>
    public bool Identify(string path, string id)
    {
        bool changed = false;
        foreach (Bookmark b in Of(path).Where(b => b.FileId != id)) { b.FileId = id; changed = true; }
        return changed;
    }

    /// <summary>Dosya başka yere taşınmış ya da adı değişmiş: yer imleri yeni yerini gösterir.</summary>
    public void Relink(string oldPath, string newPath, string track)
    {
        for (int i = 0; i < _items.Count; i++)
            if (Same(_items[i].Path, oldPath)) _items[i] = _items[i] with { Path = newPath, Track = track };
        Sort();
    }

    /// <summary>Başka bir yerden gelen yer imlerini ekler; aynı parçada aynı yerde aynı adla olanlar atlanır.</summary>
    public int Merge(IEnumerable<Bookmark> incoming)
    {
        int added = 0;
        foreach (Bookmark b in new Bookmarks(incoming.Where(b => b is not null)).Items)
        {
            if (Of(b.Path).Any(own => own.Name == b.Name && Math.Abs(own.Seconds - b.Seconds) < 0.05)) continue;
            _items.Add(b);
            added++;
        }
        Sort();
        return added;
    }

    /// <summary>Yeni yer imi için önerilen ad: "Yer imi 3".</summary>
    public string SuggestName(string path)
    {
        var used = Of(path).Select(b => b.Name).ToHashSet();
        int n = 1;
        while (used.Contains($"Yer imi {n}")) n++;
        return $"Yer imi {n}";
    }

    public Bookmark? Next(string path, TimeSpan position) => Of(path).FirstOrDefault(b => b.Time > position + TimeSpan.FromSeconds(0.5));

    /// <summary>Art arda basılınca hep aynı yer imine dönmesin diye, yeni geçilmiş olan atlanır.</summary>
    public Bookmark? Previous(string path, TimeSpan position) => Of(path).LastOrDefault(b => b.Time < position - TimeSpan.FromSeconds(3));

    private void Sort() => _items.Sort((a, b) =>
    {
        int byTrack = NaturalComparer.Instance.Compare(a.Track, b.Track);
        if (byTrack == 0) byTrack = string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
        return byTrack != 0 ? byTrack : a.Seconds.CompareTo(b.Seconds);
    });

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
