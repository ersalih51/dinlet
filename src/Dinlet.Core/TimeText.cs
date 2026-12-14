namespace Dinlet.Core;

/// <summary>Zamanı yazıdan okur, ekrana ve ekran okuyucuya uygun biçimde yazar.</summary>
public static class TimeText
{
    /// <summary>"1:20:30", "20:30" ya da "45" (saniye) biçimlerini kabul eder. Nokta da ayraç sayılır.</summary>
    public static bool TryParse(string? text, out TimeSpan time)
    {
        time = default;
        string[] parts = (text ?? "").Trim().Replace('.', ':').Split(':');
        if (parts.Length > 3) return false;

        long total = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            string p = parts[i].Trim();
            if (p.Length is 0 or > 6 || !p.All(char.IsAsciiDigit)) return false;
            int value = int.Parse(p);
            // "90" ya da "90:00" geçerli; ama baştaki dışında 59'dan büyük sayı yazım hatasıdır.
            if (i > 0 && value > 59) return false;
            total = total * 60 + value;
        }
        time = TimeSpan.FromSeconds(total);
        return true;
    }

    /// <summary>Ekranda görünen kısa biçim: 3:05 ya da 1:20:30.</summary>
    public static string Clock(TimeSpan t) => t.TotalHours >= 1
        ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
        : $"{t.Minutes}:{t.Seconds:00}";

    /// <summary>Okunan biçim: "1 saat 20 dakika 30 saniye".</summary>
    public static string Spoken(TimeSpan t)
    {
        var parts = new List<string>(3);
        if (t.TotalHours >= 1) parts.Add($"{(int)t.TotalHours} saat");
        if (t.Minutes > 0) parts.Add($"{t.Minutes} dakika");
        if (t.Seconds > 0 || parts.Count == 0) parts.Add($"{t.Seconds} saniye");
        return string.Join(' ', parts);
    }
}
