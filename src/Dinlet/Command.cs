namespace Dinlet;

/// <summary>
/// Programın bir işlevi: menüdeki adı, kısayolları ve yaptığı iş tek yerde durur.
/// Böylece menüde yazan kısayol ile gerçekte çalışan kısayol hiçbir zaman ayrı düşmez.
/// </summary>
/// <param name="Id">Ayar dosyasında kullanılacak değişmez ad.</param>
/// <param name="Text">Menü yazısı; &amp; işareti menü harfini gösterir.</param>
/// <param name="DefaultKeys">İlki menüde gösterilir, ötekiler de çalışır.</param>
internal sealed record Command(string Id, string Text, Keys[] DefaultKeys, Action Run)
{
    /// <summary>Geçerli kısayollar; kullanıcı değiştirdiyse onun seçtikleri.</summary>
    public Keys[] Keys { get; set; } = DefaultKeys;
    /// <summary>Kısayol listesindeki ad. Menüde üst başlığıyla anlaşılan kısa adlar burada açık yazılır.</summary>
    public string ListName { get => field ?? PlainText; init; }
    /// <summary>İşaretli menü öğeleri için geçerli durum.</summary>
    public Func<bool>? Checked { get; init; }
    /// <summary>Menü yazısı duruma göre değişiyorsa o anki hali.</summary>
    public Func<string>? MenuText { get; init; }
    /// <summary>Menü öğesi şu anda işe yarıyor mu; yaramıyorsa soluk durur.</summary>
    public Func<bool>? Enabled { get; init; }
    /// <summary>Menüde yer almayan, Tercihler penceresindeki bir ayarın kısayolu.</summary>
    public bool InPreferences { get; init; }
    /// <summary>Tuş basılı tutulunca yinelensin mi (sarma, ses).</summary>
    public bool Repeats { get; init; }
    /// <summary>Kısayol listesinde menü harfi işareti ve üç nokta olmadan görünen ad.</summary>
    public string PlainText => Text.Replace("&", "").TrimEnd('.', '…');
}

internal static class KeyText
{
    public static string Describe(Keys[] keys) => string.Join(" ya da ", keys.Select(Describe));

    /// <summary>Ayar dosyasındaki yazılışı, örneğin "B, Control".</summary>
    public static string[] Format(Keys[] keys) => [.. keys.Select(k => k.ToString())];

    public static Keys[] Parse(string[]? texts) =>
        [.. (texts ?? []).Select(t => Enum.TryParse(t, out Keys key) ? key : Keys.None).Where(k => (k & Keys.KeyCode) != Keys.None)];

    /// <summary>Noktalama ve Türkçe harf tuşlarında tuşun üstünde yazan işaret.</summary>
    private static string? Printed(Keys code)
    {
        char c = (char)(MapVirtualKey((uint)code, 2) & 0xFFFF);
        return c > ' ' ? char.ToUpper(c, System.Globalization.CultureInfo.GetCultureInfo("tr-TR")).ToString() : null;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint MapVirtualKey(uint code, uint type);

    public static string Describe(Keys keys)
    {
        string text = "";
        if (keys.HasFlag(Keys.Control)) text += "Ctrl+";
        if (keys.HasFlag(Keys.Alt)) text += "Alt+";
        if (keys.HasFlag(Keys.Shift)) text += "Shift+";
        return text + (keys & Keys.KeyCode) switch
        {
            Keys.Left => "Sol ok",
            Keys.Right => "Sağ ok",
            Keys.Up => "Yukarı ok",
            Keys.Down => "Aşağı ok",
            Keys.Return => "Enter",
            Keys.Escape => "Escape",
            Keys.Space => "Boşluk",
            Keys.Back => "Geri silme",
            Keys.Add => "Sayısal artı",
            Keys.Subtract => "Sayısal eksi",
            Keys.Multiply => "Sayısal çarpı",
            Keys.Divide => "Sayısal bölü",
            Keys.Decimal => "Sayısal virgül",
            Keys.MediaPlayPause => "Çal tuşu",
            Keys.MediaNextTrack => "Sonraki tuşu",
            Keys.MediaPreviousTrack => "Önceki tuşu",
            Keys.MediaStop => "Durdur tuşu",
            Keys.PageUp => "Page Up",
            Keys.PageDown => "Page Down",
            >= Keys.D0 and <= Keys.D9 and var d => ((char)d).ToString(),
            >= Keys.NumPad0 and <= Keys.NumPad9 and var n => "Sayısal " + (n - Keys.NumPad0),
            >= Keys.A and <= Keys.Z and var letter => letter.ToString(),
            >= Keys.OemSemicolon and <= Keys.OemBackslash and var mark => Printed(mark) ?? mark.ToString(),
            var other => other.ToString(),
        };
    }
}
