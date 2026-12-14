using Dinlet.Core;

namespace Dinlet;

/// <summary>Yer imlerinin taşınan dosyayı bulması ve yedekten gelen verilerin işlenmesi.</summary>
internal sealed partial class PlayerController
{
    /// <summary>
    /// Açılan dosyanın yer imleri varsa dosyanın izini onlara yazar. Yoksa aynı dosyanın eski yerinde ya da eski adıyla
    /// yer imi konmuş mu diye bakar; bulursa onları bu dosyaya bağlar. Disk okuması arka planda yapılır.
    /// </summary>
    private void FollowBookmarks(Track track)
    {
        string path = track.Path;
        if (Bookmarks.Items.Count == 0 || Links.IsLink(path)) return;
        bool known = Bookmarks.Of(path).Any();
        (string Path, string Id)[] others = known ? [] : Bookmarks.Items.Where(b => b.FileId is not null)
            .Select(b => (b.Path, b.FileId!)).Distinct().ToArray();
        if (!known && others.Length == 0) return;
        Task.Run(() =>
        {
            if (known)
            {
                if (FileIdentity.Of(path) is { } id) _post(() => { if (Bookmarks.Identify(path, id)) SaveBookmarks(); });
                return;
            }
            var file = new FileInfo(path);
            if (!file.Exists || !others.Any(o => FileIdentity.HasSize(o.Id, file.Length)) || FileIdentity.Of(path) is not { } found) return;
            // Eski dosya yerinde duruyorsa bu bir kopyadır; yer imleri asıl dosyada kalır.
            string[] moved = others.Where(o => o.Id == found && !File.Exists(o.Path)).Select(o => o.Path).ToArray();
            if (moved.Length == 0) return;
            _post(() =>
            {
                foreach (string old in moved) Bookmarks.Relink(old, path, track.Name);
                SaveBookmarks();
            });
        }).ContinueWith(t => System.Diagnostics.Trace.WriteLine(t.Exception), TaskContinuationOptions.OnlyOnFaulted);
    }

    public Backup CreateBackup()
    {
        RememberPosition(closing: true);
        RememberPlaces();
        return Backup.Create(Bookmarks, Settings, _positions);
    }

    /// <summary>Temizlenebilecek bilgiler; boş olanlar sayılmaz.</summary>
    public List<Leftover> Leftovers() => new Leftover[]
    {
        new("&Kaldığı yerler", _positions.Items.Count, 0, _positions.Clear),
        new("&Yer imleri", Bookmarks.Items.Count, 0, Bookmarks.Clear),
        new("&Son açılan klasörler ve listeler", Settings.RecentPlaces.Count, Settings.RecentPlaces.Count(p => p.Pinned), Settings.RecentPlaces.Clear),
        new("Son &bağlantılar", Settings.RecentLinks.Count, Settings.RecentLinks.Count(l => l.Pinned), Settings.RecentLinks.Clear),
    }.Where(l => l.Count > 0).ToList();

    /// <summary>Temizlenenler hemen diske de işlenir. Çalan parçanın yeri burada yeniden yazılmaz.</summary>
    public bool SaveCleaned()
    {
        try
        {
            _storage.SavePositions(_positions);
            _storage.SaveBookmarks(Bookmarks);
            _storage.SaveSettings(Settings);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Yedekteki yer imlerini ekler; zaten olanlar ikinci kez eklenmez. Eklenen sayısını döndürür.</summary>
    private int ImportBookmarks(Backup backup)
    {
        int added = Bookmarks.Merge(backup.Bookmarks ?? []);
        if (added > 0) SaveBookmarks();
        return added;
    }

    /// <summary>Yedeği işler; eklenen yer imi sayısını döndürür.</summary>
    public int Restore(Backup backup)
    {
        _positions.Merge(backup.Positions ?? []);
        if (backup.Settings is { } settings)
        {
            Settings.CopyFrom(settings);
            TurnOffAmbience(); // yedekte başka bir ses seçilmiş olabilir
            PushSettings();
        }
        return ImportBookmarks(backup);
    }
}
