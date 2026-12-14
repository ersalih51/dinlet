using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dinlet.Core;

/// <summary>Kullanıcının tercihleri. Yeni alan eklendiğinde eski dosyalar varsayılan değerle açılır.</summary>
public sealed class Settings
{
    public const int MaxRecentLinks = 20;
    public const int MaxRecentPlaces = 20;
    private const int MaxPinned = 500;

    public int Volume { get; set; } = 100;
    public int VolumeStep { get; set; } = 5;
    public bool AnnounceVolume { get; set; } = true;
    /// <summary>Kullanıcı kayıt değiştirince (Z, B, X, arama) adı söylensin mi.</summary>
    public bool AnnounceTrack { get; set; } = true;
    /// <summary>Kayıt bitip sıradakine kendiliğinden geçilince adı söylensin mi.</summary>
    public bool AnnounceNextTrack { get; set; } = true;
    public bool AnnounceRepeat { get; set; } = true;
    public bool AnnounceShuffle { get; set; } = true;
    public bool AnnouncePause { get; set; }
    public bool AnnounceResume { get; set; } = true;
    /// <summary>Kayıt adından önce listedeki sıra numarası da söylensin mi.</summary>
    public bool AnnounceNumber { get; set; } = true;
    /// <summary>
    /// Kaldığı yer, süresi en az bu kadar dakika olan kayıtlarda hatırlanır. 0: hepsinde, -1: hiçbirinde.
    /// Dosyadaki adı değişiktir: 0.3.0 sürümü kullanıcıya sormadan 10 yazıyordu, o değer sayılmasın.
    /// </summary>
    [JsonPropertyName("ResumeMinutes")]
    public int RememberMinutes { get; set; } = -1;
    public double Speed { get; set; } = 1;
    public bool KeepSpeed { get; set; }
    public int SleepMinutes { get; set; } = 30;
    /// <summary>Biten parça kısılırken sıradakinin onun üstüne açıldığı süre; 0 = kapalı.</summary>
    public int CrossfadeSeconds { get; set; }
    /// <summary>Sağ sol denge: -100 yalnızca sol, 0 orta, 100 yalnızca sağ.</summary>
    public int Balance { get; set; }
    /// <summary>Arka plan sesi için seçilen dosya. Açık olup olmadığı saklanmaz; program hep kapalı başlar.</summary>
    public string? AmbienceFile { get; set; }
    public int AmbienceVolume { get; set; } = 30;
    /// <summary>Seçilen ses çıkışı; boşsa Windows'un varsayılan aygıtı.</summary>
    public string? OutputDevice { get; set; }
    public string? OutputDeviceName { get; set; }
    /// <summary>Ctrl+L ile açılmış son bağlantılar; en yenisi başta.</summary>
    public List<RecentLink> RecentLinks { get; set; } = [];
    /// <summary>Son açılan klasörler ve liste dosyaları; en yenisi başta.</summary>
    public List<RecentPlace> RecentPlaces { get; set; } = [];
    /// <summary>Şu anki çalma listesinin geldiği klasörler ya da liste dosyası. Kalınan parça bunlara işlenir.</summary>
    public List<string> OpenPlaces { get; set; } = [];
    /// <summary>Dinlet açılınca son liste kaldığı parçadan kendiliğinden çalsın mı.</summary>
    public bool PlayOnStart { get; set; }
    /// <summary>Pencere kapatılınca Dinlet bitmesin, sistem tepsisinde çalışmayı sürdürsün mü.</summary>
    public bool RunInBackground { get; set; }
    /// <summary>Arka plana geçince Windows bildirimi gösterilsin mi.</summary>
    public bool AnnounceBackground { get; set; } = true;
    /// <summary>Pencere öteki pencerelerin üstünde dursun mu.</summary>
    public bool AlwaysOnTop { get; set; }
    /// <summary>Günde bir kez yeni sürüme bakılsın mı. Kapalıyken Dinlet bunun için hiç bağlanmaz.</summary>
    public bool CheckUpdates { get; set; }
    /// <summary>Kendiliğinden yapılan son denetimin günü.</summary>
    public string? LastUpdateCheck { get; set; }
    /// <summary>GitHub'da görülen son sürüm; aynısı ikinci kez haber verilmez.</summary>
    public string? FoundVersion { get; set; }
    /// <summary>Parça adı olarak dosyanın içindeki etiket mi kullanılsın.</summary>
    public bool UseTags { get; set; } = true;
    /// <summary>Radyoda şarkı değişince adı söylensin mi. Açıkken yayına arada bir ikinci kez bağlanılır.</summary>
    public bool AnnounceStreamTitle { get; set; }
    public EffectSettings Effects { get; set; } = new();
    /// <summary>Kullanıcının değiştirdiği kısayollar: işlevin adı ve tuşları. Değişmeyenler yazılmaz.</summary>
    public Dictionary<string, string[]> Shortcuts { get; set; } = [];
    public Dictionary<string, string[]> GlobalShortcuts { get; set; } = [];
    /// <summary>Başka pencereler öndeyken de çalışan kısayollar açık mı.</summary>
    public bool GlobalKeys { get; set; }
    /// <summary>Klavyedeki çal, sonraki, önceki tuşları Dinlet'i yönetsin mi.</summary>
    public bool MediaKeys { get; set; }
    public bool Shuffle { get; set; }
    public RepeatMode Repeat { get; set; }
    public string? LastFolder { get; set; }
    /// <summary>Radyo kayıtlarının klasörü; boşsa Müzik klasöründeki "Dinlet Kayıtları".</summary>
    public string? RecordFolder { get; set; }
    /// <summary>Dosyaların bağlam menüsünde görünsün mü. Kullanıcı kaldırmadıkça görünür; açılışta sorulmaz.</summary>
    public bool ExplorerMenu { get; set; } = true;
    /// <summary>"Birlikte aç" listesinde görünsün mü. Boşsa bağlam menüsü ayarına uyar.</summary>
    public bool? OpenWith { get; set; }

    /// <summary>Bağlantıyı başa, sabitlenmişlerin altına koyar; sabitlenmiş olanın yeri değişmez.</summary>
    public void RememberLink(string address, string name)
    {
        int index = RecentLinks.FindIndex(l => l.Address == address);
        if (index >= 0 && RecentLinks[index].Pinned) { RecentLinks[index] = new RecentLink(address, name, true); return; }
        if (index >= 0) RecentLinks.RemoveAt(index);
        RecentLinks.Insert(RecentLinks.Count(l => l.Pinned), new RecentLink(address, name));
        RecentLinks = Arrange(RecentLinks, MaxRecentLinks);
    }

    /// <summary>Açılan klasörü ya da listeyi başa, sabitlenmişlerin altına koyar. Orada kalınan parça korunur.</summary>
    public void RememberPlace(string path)
    {
        int index = RecentPlaces.FindIndex(p => p.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (index >= 0 && RecentPlaces[index].Pinned) return;
        var place = new RecentPlace(path);
        if (index >= 0)
        {
            place = RecentPlaces[index];
            RecentPlaces.RemoveAt(index);
        }
        RecentPlaces.Insert(RecentPlaces.Count(p => p.Pinned), place);
        RecentPlaces = Arrange(RecentPlaces, MaxRecentPlaces);
    }

    /// <summary>Kaydı listenin başında sabitler ya da serbest bırakır. Yeni sırasını döner.</summary>
    public static int TogglePin<T>(List<T> items, int index) where T : RecentItem
    {
        RecentItem item = items[index];
        item = item with { Pinned = !item.Pinned };
        items.RemoveAt(index);
        int place = items.Count(i => i.Pinned); // sabitlenen sabitlerin sonuna, bırakılan ötekilerin başına
        items.Insert(place, (T)item);
        return place;
    }

    /// <summary>Sabitlenenler başta durur ve sayıya girmez; ötekilerin en eskileri düşer.</summary>
    private static List<T> Arrange<T>(IEnumerable<T> items, int most) where T : RecentItem
    {
        T[] all = [.. items];
        return [.. all.Where(i => i.Pinned).Take(MaxPinned), .. all.Where(i => !i.Pinned).Take(most)];
    }

    /// <summary>Yedekteki ayarları alır. Windows'a yapılan kayıtlar ve açık listenin yeri bu bilgisayarın durumudur; yedekten değişmez.</summary>
    public void CopyFrom(Settings other)
    {
        (bool menu, bool? openWith) = (ExplorerMenu, OpenWith);
        List<string> places = OpenPlaces;
        foreach (System.Reflection.PropertyInfo p in typeof(Settings).GetProperties())
            if (p.CanWrite) p.SetValue(this, p.GetValue(other));
        (ExplorerMenu, OpenWith) = (menu, openWith);
        OpenPlaces = places;
    }

    /// <summary>Elle bozulmuş bir ayar dosyası programı zor durumda bırakmasın.</summary>
    internal Settings Sanitize()
    {
        Volume = Math.Clamp(Volume, 0, 100);
        VolumeStep = Math.Clamp(VolumeStep, 1, 20);
        Balance = Math.Clamp(Balance, -100, 100);
        AmbienceVolume = Math.Clamp(AmbienceVolume, 5, 100);
        CrossfadeSeconds = Math.Clamp(CrossfadeSeconds, 0, 15);
        RememberMinutes = Math.Clamp(RememberMinutes, -1, 600);
        SleepMinutes = Math.Clamp(SleepMinutes, 1, 1440);
        Speed = KeepSpeed && double.IsFinite(Speed) ? Math.Clamp(Speed, 0.5, 3) : 1;
        RecentLinks = Arrange((RecentLinks ?? []).Where(l => l?.Address is not null && Links.IsLink(l.Address)), MaxRecentLinks);
        RecentPlaces = Arrange((RecentPlaces ?? []).Where(p => p?.Path is not null && Path.IsPathFullyQualified(p.Path)), MaxRecentPlaces);
        OpenPlaces = [.. (OpenPlaces ?? []).OfType<string>()];
        Shortcuts ??= [];
        GlobalShortcuts ??= [];
        Effects = (Effects ?? new()).Sanitize();
        if (!Enum.IsDefined(Repeat)) Repeat = RepeatMode.Off;
        return this;
    }
}

/// <summary>Daha önce açılmış bir bağlantı ve o zaman öğrenilen adı.</summary>
public sealed record RecentLink(string Address, string? Name, bool Pinned = false) : RecentItem(Pinned);

/// <summary>Daha önce açılmış bir klasör ya da liste dosyası ve orada en son hangi parçada kalındığı.</summary>
public sealed record RecentPlace(string Path, string? Track = null, bool Pinned = false) : RecentItem(Pinned)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsList => PlaylistFile.IsPlaylist(Path);

    /// <summary>Parça bu yere ait olabilir mi. Liste dosyası her yerden parça içerebilir, klasör yalnızca altındakileri.</summary>
    public bool MayContain(string track) => IsList
        || track.StartsWith(Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Son açılanlarda duran, istenirse başa sabitlenen kayıt.</summary>
public abstract record RecentItem(bool Pinned);

/// <param name="Titles">Yalnızca internet bağlantılarının adları (adres, ad).</param>
public sealed record SavedPlaylist(List<string> Paths, int Current, Dictionary<string, string>? Titles = null)
{
    public static SavedPlaylist From(Playlist list)
    {
        var titles = new Dictionary<string, string>();
        foreach (Track t in list.Items) if (t.Title is { } title) titles[t.Path] = title;
        return new(list.Items.Select(t => t.Path).ToList(), Math.Max(0, list.CurrentIndex), titles.Count > 0 ? titles : null);
    }

    public IEnumerable<Track> Tracks() => Paths.Select(p => new Track(p, Titles?.GetValueOrDefault(p)));
}

/// <summary>Ayarları ve son çalma listesini kullanıcının kendi klasöründe saklar.</summary>
public sealed class Storage
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Yüz binlerce satırlık dosyalar için girintisiz.</summary>
    private static readonly JsonSerializerOptions Compact = new(Json) { WriteIndented = false };

    private readonly string _settingsFile, _playlistFile, _positionsFile, _bookmarksFile, _tagsFile;

    /// <param name="folder">Boşsa %APPDATA%\Dinlet; testler DINLET_VERI ortam değişkeniyle başka klasör gösterebilir.</param>
    public Storage(string? folder = null)
    {
        folder ??= Environment.GetEnvironmentVariable("DINLET_VERI") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Dinlet");
        Directory.CreateDirectory(folder);
        Folder = folder;
        _settingsFile = Path.Combine(folder, "ayarlar.json");
        _playlistFile = Path.Combine(folder, "son-liste.json");
        _positionsFile = Path.Combine(folder, "konumlar.json");
        _bookmarksFile = Path.Combine(folder, "yer-imleri.json");
        _tagsFile = Path.Combine(folder, "parca-adlari.json");
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(folder).ToUpperInvariant()));
        InstanceKey = Convert.ToHexString(hash)[..16];
    }

    public string Folder { get; }

    /// <summary>Aynı veri klasörünü kullanan Dinlet kopyalarının birbirini bulması için ortak ad.</summary>
    public string InstanceKey { get; }

    public Settings LoadSettings() => (Read<Settings>(_settingsFile) ?? new Settings()).Sanitize();
    public void SaveSettings(Settings settings) => Write(_settingsFile, settings);

    public Positions LoadPositions() => new(Read<List<SavedPosition>>(_positionsFile));
    public void SavePositions(Positions positions) => Write(_positionsFile, positions.Items);
    public Bookmarks LoadBookmarks() => new(Read<List<Bookmark>>(_bookmarksFile));
    public void SaveBookmarks(Bookmarks bookmarks) => Write(_bookmarksFile, bookmarks.Items);

    /// <summary>Yalnızca hız içindir: dosya silinirse adlar ses dosyalarından yeniden okunur.</summary>
    public TagCache LoadTags() => new(Read<List<CachedTag>>(_tagsFile));
    public void SaveTags(IReadOnlyCollection<CachedTag> tags) => Write(_tagsFile, tags, Compact);

    public SavedPlaylist LoadPlaylist() => Locked(ReadPlaylist);
    public void SavePlaylist(SavedPlaylist list) => Locked(() => { Write(_playlistFile, list, Compact); return true; });

    /// <summary>Dinlet kapalıyken kayıtlı listenin sonuna ekler. Aynı anda çalışan birkaç kopya birbirini ezmez.</summary>
    public int AppendToPlaylist(IReadOnlyCollection<string> paths) => Locked(() =>
    {
        SavedPlaylist list = ReadPlaylist();
        list.Paths.AddRange(paths);
        Write(_playlistFile, list, Compact);
        return list.Paths.Count;
    });

    private SavedPlaylist ReadPlaylist()
    {
        SavedPlaylist? list = Read<SavedPlaylist>(_playlistFile);
        return list?.Paths is null
            ? new SavedPlaylist([], 0)
            : list with { Paths = list.Paths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList() };
    }

    private T Locked<T>(Func<T> action)
    {
        using var mutex = new Mutex(false, @"Local\Dinlet.Liste." + InstanceKey);
        bool owned = false;
        try
        {
            try { owned = mutex.WaitOne(TimeSpan.FromSeconds(10)); }
            catch (AbandonedMutexException) { owned = true; }
            return action();
        }
        finally { if (owned) mutex.ReleaseMutex(); }
    }

    private static T? Read<T>(string file) where T : class
    {
        try
        {
            if (!File.Exists(file)) return null;
            using FileStream stream = File.OpenRead(file);
            return JsonSerializer.Deserialize<T>(stream, Json);
        }
        catch (JsonException)
        {
            // Bozuk dosyanın üstüne yazmadan önce bir kopyasını sakla.
            try { File.Copy(file, file + ".bozuk", true); } catch (IOException) { }
            return null;
        }
    }

    /// <summary>Önce geçici dosyaya yazar, sonra yerine koyar; elektrik kesilse bile yarım dosya kalmaz.</summary>
    internal static void Write<T>(string file, T value, JsonSerializerOptions? options = null)
    {
        string temp = $"{file}.{Environment.ProcessId}.tmp";
        using (FileStream stream = File.Create(temp)) JsonSerializer.Serialize(stream, value, options ?? Json);
        File.Move(temp, file, true);
    }
}
