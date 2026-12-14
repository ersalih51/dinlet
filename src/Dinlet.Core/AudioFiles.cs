using System.IO.Enumeration;

namespace Dinlet.Core;

/// <summary>Dinlet'in tanıdığı ses dosyaları ve klasör tarama.</summary>
public static class AudioFiles
{
    public static readonly IReadOnlyList<string> Extensions =
        [".mp3", ".flac", ".wav", ".m4a", ".m4b", ".m4r", ".aac", ".ogg", ".oga", ".opus", ".wma", ".mp2", ".aif", ".aiff"];

    public static bool IsAudio(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Dosya ve klasörlerden oluşan bir seçimi, sıralı ses dosyası listesine çevirir. Okunamayan klasörler atlanır.</summary>
    public static List<string> Expand(IEnumerable<string> paths)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            MaxRecursionDepth = 32,
        };
        var result = new List<string>();
        foreach (string path in paths)
        {
            if (Directory.Exists(path)) result.AddRange(FilesIn(Path.GetFullPath(path), options));
            else if (File.Exists(path) && IsAudio(path)) result.Add(Path.GetFullPath(path));
        }
        return NaturalComparer.SortByPath(result, p => p);
    }

    private static FileSystemEnumerable<string> FilesIn(string folder, EnumerationOptions options) =>
        new(folder, (ref FileSystemEntry e) => e.ToFullPath(), options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory && IsAudio(e.FileName.ToString()),
            ShouldRecursePredicate = (ref FileSystemEntry e) => (e.Attributes & FileAttributes.ReparsePoint) == 0 || !LeadsBack(e.ToFullPath()),
        };

    /// <summary>Klasör, kendisini içeren bir klasöre kısayol mu? Girilseydi aynı dosyalar defalarca eklenirdi.</summary>
    private static bool LeadsBack(string folder)
    {
        try
        {
            return Directory.ResolveLinkTarget(folder, true) is { } target
                && (folder + "\\").StartsWith(target.FullName.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; } // nereye gittiği bilinmiyor
    }
}
