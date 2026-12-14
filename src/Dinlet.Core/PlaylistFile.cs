using System.Globalization;
using System.Text;

namespace Dinlet.Core;

/// <summary>
/// M3U, M3U8 ve PLS çalma listeleri. Bu dosyalar başkalarından gelebildiği için yalnızca ses adresleri alınır:
/// ses dosyaları ile http ve https bağlantıları. Başka her satır atlanır, hiçbir şey çalıştırılmaz.
/// </summary>
public static class PlaylistFile
{
    public const long MaxBytes = 256 * 1024 * 1024;
    public static readonly IReadOnlyList<string> Extensions = [".m3u8", ".m3u", ".pls"];

    public static bool IsPlaylist(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <param name="Skipped">Bulunamayan ya da ses olmadığı için alınmayan satır sayısı.</param>
    public sealed record Result(List<Track> Tracks, int Skipped);

    public static Result Load(string file)
    {
        if (new FileInfo(file).Length > MaxBytes) throw new InvalidDataException("Liste dosyası çok büyük");
        string folder = Path.GetDirectoryName(Path.GetFullPath(file))!;
        return Parse(Decode(File.ReadAllBytes(file)), entry => ResolveLocal(entry, folder));
    }

    /// <summary>İnternetten gelen liste: bilgisayardaki dosyaları gösteremez, yalnızca bağlantı içerebilir.</summary>
    public static Result ParseRemote(string text, Uri source) => Parse(text, entry =>
        Uri.TryCreate(source, entry, out Uri? uri) && Links.IsWeb(uri) ? uri.AbsoluteUri : null);

    /// <summary>UTF-8 değilse eski programların yazdığı Türkçe Windows kodlaması sayılır.</summary>
    public static string Decode(byte[] bytes)
    {
        try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(1254).GetString(bytes);
        }
    }

    private static Result Parse(string text, Func<string, string?> resolve)
    {
        string[] lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        List<(string Entry, string? Title)> entries = lines.Any(l => l.Equals("[playlist]", StringComparison.OrdinalIgnoreCase))
            ? ReadPls(lines) : ReadM3u(lines);
        // Dosyalarda her yerdeki gibi dosya adı görünür; bağlantının adresi okunaksız olduğu için listedeki ad kullanılır.
        // Her dosyanın yerinde olup olmadığına bakılır; uzun listede sorular aynı anda sorulur.
        List<Track> tracks = [.. entries.AsParallel().AsOrdered().Select(e =>
            resolve(e.Entry) is { } path ? new Track(path, Links.IsLink(path) ? e.Title : null) : null).OfType<Track>()];
        return new Result(tracks, entries.Count - tracks.Count);
    }

    private static List<(string, string?)> ReadM3u(string[] lines)
    {
        var result = new List<(string, string?)>();
        string? title = null;
        foreach (string line in lines)
        {
            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                int comma = line.IndexOf(',');
                title = comma >= 0 && comma + 1 < line.Length ? line[(comma + 1)..].Trim() : null;
            }
            else if (line[0] != '#') { result.Add((line, title)); title = null; }
        }
        return result;
    }

    private static List<(string, string?)> ReadPls(string[] lines)
    {
        var files = new SortedDictionary<int, string>();
        var titles = new Dictionary<int, string>();
        foreach (string line in lines)
        {
            int equals = line.IndexOf('=');
            if (equals < 0) continue;
            string key = line[..equals].Trim(), value = line[(equals + 1)..].Trim();
            if (value.Length == 0) continue;
            if (key.StartsWith("File", StringComparison.OrdinalIgnoreCase) && int.TryParse(key[4..], out int f)) files[f] = value;
            else if (key.StartsWith("Title", StringComparison.OrdinalIgnoreCase) && int.TryParse(key[5..], out int t)) titles[t] = value;
        }
        return files.Select(f => (f.Value, titles.GetValueOrDefault(f.Key))).ToList();
    }

    private static string? ResolveLocal(string entry, string folder)
    {
        if (Links.IsLink(entry)) return entry;
        try
        {
            if (entry.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) entry = new Uri(entry).LocalPath;
            string path = Path.GetFullPath(Path.Combine(folder, entry));
            // Ağdaki yabancı bir bilgisayarı gösteren satır, Windows'un oturum bilgilerini o bilgisayara gönderebilir.
            // Bu yüzden ağ yolu yalnızca liste dosyasının kendisi de aynı bilgisayardaysa kabul edilir.
            if (path.StartsWith(@"\\", StringComparison.Ordinal) && Server(path) != Server(folder)) return null;
            return AudioFiles.IsAudio(path) && File.Exists(path) ? path : null;
        }
        catch (Exception e) when (e is ArgumentException or UriFormatException or NotSupportedException or IOException) { return null; }
    }

    private static string? Server(string path) => path.StartsWith(@"\\", StringComparison.Ordinal)
        ? path[2..].Split('\\')[0].ToUpperInvariant() : null;

    /// <summary>Başka çalarların da açabildiği UTF-8 M3U8 biçiminde yazar.</summary>
    public static void Save(string file, IEnumerable<Track> tracks)
    {
        var text = new StringBuilder("#EXTM3U\r\n");
        foreach (Track t in tracks)
            text.Append(CultureInfo.InvariantCulture, $"#EXTINF:-1,{t.Name.ReplaceLineEndings(" ")}\r\n{t.Path}\r\n");
        string temp = file + ".tmp";
        File.WriteAllText(temp, text.ToString(), new UTF8Encoding(false));
        File.Move(temp, file, true);
    }
}
