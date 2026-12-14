namespace Dinlet.Core;

/// <param name="Name">Etiketten gelen ad; etikette işe yarar bir şey yoksa null.</param>
public sealed record CachedTag(string Path, long Size, long Time, string? Name);

/// <summary>
/// Etiketlerden okunan adları saklar. Büyük arşivlerde on binlerce dosya her açılışta yeniden okunmasın diye
/// yalnızca boyu ya da tarihi değişen dosyalar okunur. Aynı anda tek iş parçacığından kullanılır.
/// </summary>
public sealed class TagCache
{
    private const int Limit = 1_000_000;
    private readonly Dictionary<string, CachedTag> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _asked = new(StringComparer.OrdinalIgnoreCase);    // bu açılışta listede görülenler
    private bool _changed;

    public TagCache(IEnumerable<CachedTag>? saved = null)
    {
        foreach (CachedTag t in saved ?? []) if (t is { Path.Length: > 0 }) _items[t.Path] = t;
    }

    /// <summary>Saklanan ad; dosyaya hiç bakılmaz, bu yüzden eski olabilir.</summary>
    public string? Peek(string path) => _items.GetValueOrDefault(path)?.Name;

    /// <summary>Dosyanın geçerli adı. Dosya değişmediyse okunmadan saklanan ad döner.</summary>
    public string? NameOf(string path)
    {
        _asked.Add(path);
        CachedTag? old = _items.GetValueOrDefault(path);
        long size, time;
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) return old?.Name; // disk takılı olmayabilir
            (size, time) = (file.Length, file.LastWriteTimeUtc.Ticks);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or System.Security.SecurityException) { return old?.Name; }
        if (old is not null && old.Size == size && old.Time == time) return old.Name;

        string? name = TagReader.Read(path, out bool complete)?.DisplayName;
        if (!complete) return name; // başka program kilitlemiş olabilir; bir dahaki sefere yeniden denensin
        _items[path] = new CachedTag(path, size, time, name);
        _changed = true;
        return name;
    }

    /// <summary>Son çağrıdan beri bir şey değiştiyse saklanacak kayıtlar; yoksa null.</summary>
    public IReadOnlyCollection<CachedTag>? TakeChanges()
    {
        if (!_changed) return null;
        _changed = false;
        // Yıllar içinde çok birikirse yalnızca listede duranlar kalır.
        if (_items.Count > Limit) foreach (string path in _items.Keys.Where(p => !_asked.Contains(p)).ToArray()) _items.Remove(path);
        return _items.Values;
    }
}
