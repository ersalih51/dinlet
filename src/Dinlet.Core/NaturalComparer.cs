using System.Globalization;

namespace Dinlet.Core;

/// <summary>"Bölüm 2", "Bölüm 10"dan önce gelsin diye sayıları sayı olarak karşılaştırır; Türkçe alfabe kullanır.</summary>
public sealed class NaturalComparer : IComparer<string>
{
    private static readonly CompareInfo Turkish = CultureInfo.GetCultureInfo("tr-TR").CompareInfo;

    public static readonly NaturalComparer Instance = new();

    private NaturalComparer() { }

    public int Compare(string? x, string? y) => x is null || y is null ? string.CompareOrdinal(x, y) : CompareText(x, y);

    /// <summary>
    /// Klasör klasör sıralar: aynı klasörün dosyaları yan yana kalır, klasörün kendi dosyaları alt klasörlerinden önce gelir.
    /// Önce klasörler, sonra her klasörün kendi dosyaları dizilir; yüz binlerce yolu baştan sona karşılaştırmaktan kat kat hızlıdır.
    /// </summary>
    public static List<T> SortByPath<T>(IEnumerable<T> items, Func<T, string> path)
    {
        var folders = new Dictionary<string, List<(string Name, T Item)>>();
        foreach (T item in items)
        {
            string full = path(item);
            int cut = full.AsSpan().LastIndexOfAny('\\', '/');
            string folder = full[..Math.Max(cut, 0)];
            if (!folders.TryGetValue(folder, out var files)) folders[folder] = files = [];
            files.Add((full[(cut + 1)..], item));
        }
        var ordered = folders.Select(f => (Parts: f.Key.Split('\\', '/'), Files: f.Value)).ToList();
        ordered.Sort((a, b) => CompareFolders(a.Parts, b.Parts));
        var result = new List<T>();
        foreach (var (_, files) in ordered) result.AddRange(files.OrderBy(f => f.Name, Instance).Select(f => f.Item));
        return result;
    }

    private static int CompareFolders(string[] a, string[] b)
    {
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            if (a[i] == b[i]) continue;
            int c = CompareText(a[i], b[i]);
            if (c != 0) return c;
        }
        return a.Length - b.Length;
    }

    private static int CompareText(string x, string y)
    {
        int c = Turkish.Compare(x, y, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
        return c != 0 ? c : string.CompareOrdinal(x, y);
    }
}
