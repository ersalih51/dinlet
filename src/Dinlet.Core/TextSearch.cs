using System.Globalization;
using System.Text;

namespace Dinlet.Core;

/// <summary>
/// Listede arama. Büyük/küçük harf gözetmez ama ç, ğ, ö, ş, ü ayrı harflerdir: "g" yazınca "ğ" bulunmaz.
/// I, ı, İ ve i aynı sayılır; yoksa "ILLUSION" gibi yabancı adlar Türkçe kurala takılıp bulunamazdı.
/// </summary>
public static class TextSearch
{
    private const string TurkishLetters = "çğöşü";

    public static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        // Önce birleşik biçime getirilir: bazı dosya adlarında "ü", "u" ve ayrı bir nokta işareti olarak saklıdır.
        // Metin karakter karakter değil Rune ile gezilir: emojiler iki parçadır, tek parçası Normalize'a verilirse hata çıkar.
        foreach (Rune c in WithoutBroken(text).Normalize(NormalizationForm.FormC).EnumerateRunes())
        {
            Rune lower = c.Value is 'ı' or 'İ' ? new Rune('i') : Rune.ToLowerInvariant(c);
            if (lower.IsAscii || lower.IsBmp && TurkishLetters.Contains((char)lower.Value)) { sb.Append((char)lower.Value); continue; }
            // Öteki işaretli harfler (â, é gibi) klavyede zor yazıldığı için yalın hâlleriyle aranabilir.
            foreach (Rune part in lower.ToString().Normalize(NormalizationForm.FormD).EnumerateRunes())
                if (Rune.GetUnicodeCategory(part) != UnicodeCategory.NonSpacingMark) sb.Append(part);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Yarım kalmış emoji gibi geçersiz karakterleri boşluğa çevirir. Böyle bir ad hem aramada hata verir hem de
    /// ekran okuyucuya giden haberleri kesebilir.
    /// </summary>
    internal static string WithoutBroken(string text)
    {
        if (!text.Any(c => char.IsSurrogate(c) || c >= 0xFFFD)) return text;
        var sb = new StringBuilder(text.Length);
        foreach (Rune r in text.EnumerateRunes()) // yarım kalanlar U+FFFD olarak gelir
            if (r.Value is 0xFFFD or 0xFFFE or 0xFFFF) sb.Append(' '); else sb.Append(r);
        return sb.ToString();
    }

    private static string Key(Track track) =>
        Normalize(track.TagName is { } tag ? $"{tag} {track.PlainName}" : track.Name); // dosya adıyla da bulunsun

    /// <summary>Adları aramaya önceden hazırlar; arka planda çağrılınca ilk harf de bekletmez.</summary>
    public static void Prepare(IReadOnlyList<Track> tracks, string?[] keys, CancellationToken stop)
    {
        for (int i = 0; i < tracks.Count && !stop.IsCancellationRequested; i++) keys[i] ??= Key(tracks[i]);
    }

    /// <summary>Bütün kelimeleri içeren kayıtların sıra numaraları. Boş aramada hepsi döner.</summary>
    /// <param name="keys">Adların aranabilir halleri. Aynı dizi her aramada verilirse adlar yalnızca bir kez işlenir.</param>
    public static List<int> Find(IReadOnlyList<Track> tracks, string query, string?[]? keys = null)
    {
        string[] words = Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return [.. Enumerable.Range(0, tracks.Count)];
        keys ??= new string?[tracks.Count];
        // Yüz binlerce kayıtta da ilk harf bekletmesin diye iş işlemcinin çekirdeklerine bölünür; sıra bozulmaz.
        return [.. ParallelEnumerable.Range(0, tracks.Count).AsOrdered().Where(Matches)];

        bool Matches(int i)
        {
            string name = keys[i] ??= Key(tracks[i]);
            return Array.TrueForAll(words, w => name.Contains(w, StringComparison.Ordinal));
        }
    }
}
