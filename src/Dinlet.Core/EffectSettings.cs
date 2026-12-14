namespace Dinlet.Core;

/// <summary>Ekolayzerin hazır ayarı. Değerler desibeldir ve <see cref="EffectSettings.BandFrequencies"/> sırasındadır.</summary>
public sealed record EqualizerPreset(string Id, string Name, int[] Bands);

/// <summary>
/// Efekt tercihleri. Sayısal alanlarda 0 kapalı demektir; ötekiler o efektin hafiften güçlüye hazır ayarlarıdır.
/// Hepsi kapalıyken ses yoluna hiçbir işlem girmez.
/// </summary>
public sealed class EffectSettings
{
    public const string EqualizerOff = "kapali", EqualizerCustom = "ozel";
    public const int MaxBand = 12;

    public static readonly int[] BandFrequencies = [31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];

    public static readonly EqualizerPreset[] Presets =
    [
        new("konusma", "Konuşma", [-12, -9, -4, -1, 0, 2, 5, 5, 2, -2]),
        new("eski-kayit", "Eski kayıt", [-12, -8, 0, 2, 1, 2, 4, 2, -4, -9]),
        new("bas", "Bas", [6, 6, 5, 3, 1, 0, 0, 0, 0, 0]),
        new("tiz", "Tiz", [0, 0, 0, 0, 0, 1, 2, 4, 6, 7]),
        new("bas-tiz", "Bas ve tiz", [6, 5, 3, 1, -1, -1, 0, 3, 5, 6]),
        new("vokal", "Vokal", [-3, -2, -1, 1, 3, 4, 4, 3, 1, 0]),
        new("pop", "Pop", [-1, 1, 3, 4, 3, 0, -1, -1, 1, 2]),
        new("rock", "Rock", [5, 4, 3, 1, -1, -1, 1, 3, 4, 5]),
        new("caz", "Caz", [3, 3, 1, 2, -1, -1, 0, 1, 3, 4]),
        new("klasik", "Klasik", [3, 3, 2, 1, 0, 0, 0, 1, 2, 3]),
        new("dans", "Dans", [6, 7, 4, 0, 1, 2, 3, 3, 3, 2]),
        new("kucuk-hoparlor", "Küçük hoparlör", [-6, 2, 5, 4, 1, 0, 1, 2, 3, 2]),
    ];

    /// <summary>Hazır ayarın adı, "ozel" ya da "kapali".</summary>
    public string Equalizer { get; set; } = EqualizerOff;
    /// <summary>Kullanıcının kendi ayarı.</summary>
    public int[] CustomBands { get; set; } = new int[10];
    public int Bass { get; set; }
    public int Width { get; set; }
    public int Echo { get; set; }
    public int Reverb { get; set; }
    public int Noise { get; set; }
    /// <summary>1: kayıtlar arasındaki fark, 2: kaydın içindeki fark da.</summary>
    public int Leveling { get; set; }
    public bool Mono { get; set; }

    /// <summary>Geçerli bant değerleri; ekolayzer kapalıysa null.</summary>
    internal int[]? ActiveBands => Equalizer == EqualizerCustom ? CustomBands
        : Presets.FirstOrDefault(p => p.Id == Equalizer)?.Bands;

    /// <summary>Ekolayzer penceresinde gösterilecek değerler.</summary>
    public int[] GetBands() => [.. ActiveBands ?? new int[BandFrequencies.Length]];

    public bool AnyOn() => ActiveBands is not null || Mono || Bass + Width + Echo + Reverb + Noise + Leveling > 0;

    public void TurnOff()
    {
        Equalizer = EqualizerOff;
        Bass = Width = Echo = Reverb = Noise = Leveling = 0;
        Mono = false;
    }

    public EffectSettings Clone()
    {
        var copy = (EffectSettings)MemberwiseClone();
        copy.CustomBands = [.. CustomBands];
        return copy;
    }

    internal EffectSettings Sanitize()
    {
        CustomBands = [.. Enumerable.Range(0, BandFrequencies.Length).Select(i =>
            i < (CustomBands?.Length ?? 0) ? Math.Clamp(CustomBands![i], -MaxBand, MaxBand) : 0)];
        if (ActiveBands is null) Equalizer = EqualizerOff;
        Bass = Math.Clamp(Bass, 0, 3);
        Width = Math.Clamp(Width, 0, 3);
        Echo = Math.Clamp(Echo, 0, 4);
        Reverb = Math.Clamp(Reverb, 0, 4);
        Noise = Math.Clamp(Noise, 0, 3);
        Leveling = Math.Clamp(Leveling, 0, 2);
        return this;
    }
}
