using System.Security.Cryptography;
using System.Text.Json;

namespace Dinlet.Core;

/// <summary>Yedek dosyası: ayarlar, yer imleri ve parçalarda kalınan yerler. Eski sürümlerin yazdıklarında bir bölümü eksik olabilir.</summary>
public sealed record Backup(string? Program, int Version, Settings? Settings, List<Bookmark>? Bookmarks, List<SavedPosition>? Positions = null)
{
    private const string Mark = "Dinlet";
    private const long LargestFile = 50 * 1024 * 1024;

    public static Backup Create(Bookmarks bookmarks, Settings settings, Positions positions) =>
        new(Mark, 1, settings, [.. bookmarks.Items], [.. positions.Items]);

    public void Save(string file) => Storage.Write(file, this);

    /// <exception cref="InvalidDataException">Dosya Dinlet'in yedeği değil ya da bozuk.</exception>
    public static Backup Load(string file)
    {
        if (new FileInfo(file).Length > LargestFile) throw new InvalidDataException();
        try
        {
            if (JsonSerializer.Deserialize<Backup>(File.ReadAllText(file), Storage.Json) is { Program: Mark } backup
                && (backup.Settings ?? (object?)backup.Bookmarks) is not null)
            {
                backup.Settings?.Sanitize();
                return backup;
            }
        }
        catch (JsonException) { }
        throw new InvalidDataException();
    }
}

/// <summary>
/// Bir ses dosyasını yerinden ve adından bağımsız tanıtan kısa iz: boyutu ve ortasından alınan bir parçanın özeti.
/// Bütün dosya okunmadığı için saatlerce süren kayıtlarda da anında hesaplanır.
/// </summary>
public static class FileIdentity
{
    private const int Sample = 64 * 1024;

    /// <summary>Dosyanın izi; okunamıyorsa null.</summary>
    public static string? Of(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length == 0) return null;
            // Etiketler başta ve sonda durur; orta yer sesin kendisidir.
            stream.Position = Math.Max(0, stream.Length / 2 - Sample / 2);
            var buffer = new byte[Sample];
            int read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            return $"{stream.Length}-{Convert.ToHexString(SHA256.HashData(buffer.AsSpan(0, read)))[..24]}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>İz bu boyutta bir dosyaya mı ait. Uymayan dosyaların içi hiç okunmaz.</summary>
    public static bool HasSize(string identity, long size) => identity.StartsWith(size + "-", StringComparison.Ordinal);
}
