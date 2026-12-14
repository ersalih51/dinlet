using Dinlet.Core;

namespace Dinlet;

/// <summary>
/// Efektler menüsündeki bir efekt. Düzeyleri sırayla gezilir; ilki her zaman "Kapalı"dır.
/// Yazılardaki &amp; işareti menü harfini gösterir.
/// </summary>
internal sealed record Effect(string Id, string MenuText, string Name, Keys Key, string[] Levels,
    Func<EffectSettings, int> Get, Action<EffectSettings, int> Set)
{
    /// <summary>Söylenecek ve pencerede yazılacak düzey adı, küçük harfle.</summary>
    public string LevelName(EffectSettings s)
    {
        string text = Levels[Get(s)].Replace("&", "");
        return char.ToLower(text[0], System.Globalization.CultureInfo.GetCultureInfo("tr-TR")) + text[1..];
    }

    private static readonly string[] Strengths = ["&Kapalı", "&Hafif", "&Orta", "Gü&çlü"];

    /// <summary>Ekolayzerin menüdeki sırası: kapalı, hazır ayarlar, kullanıcının kendi ayarı.</summary>
    private static readonly string[] EqualizerIds =
        [EffectSettings.EqualizerOff, .. EffectSettings.Presets.Select(p => p.Id), EffectSettings.EqualizerCustom];

    private static readonly string[] EqualizerTexts =
    [
        "&Kapalı", "Ko&nuşma", "&Eski kayıt", "&Bas", "&Tiz", "Bas &ve tiz", "Voka&l", "&Pop", "&Rock", "&Caz", "Kla&sik",
        "&Dans", "Küçük &hoparlör", "&Özel",
    ];

    public static readonly Effect[] All =
    [
        new("ekolayzer-ayar", "Ekolayzer &hazır ayarları", "Ekolayzer", Keys.Shift | Keys.E, EqualizerTexts,
            s => Array.IndexOf(EqualizerIds, s.Equalizer), (s, v) => s.Equalizer = EqualizerIds[v]),
        new("bas", "&Bas güçlendirme", "Bas güçlendirme", Keys.Shift | Keys.B, Strengths, s => s.Bass, (s, v) => s.Bass = v),
        new("stereo", "&Stereo genişletme", "Stereo genişletme", Keys.Shift | Keys.S, Strengths, s => s.Width, (s, v) => s.Width = v),
        new("yanki", "&Yankı", "Yankı", Keys.Shift | Keys.Y, ["&Kapalı", "Kı&sa", "&Orta", "&Uzun", "&Dağ yankısı"],
            s => s.Echo, (s, v) => s.Echo = v),
        new("ortam", "&Ortam (reverb)", "Ortam", Keys.Shift | Keys.O, ["&Kapalı", "&Oda", "&Salon", "Ko&nser salonu", "Ka&tedral"],
            s => s.Reverb, (s, v) => s.Reverb = v),
        new("gurultu", "&Gürültü azaltma", "Gürültü azaltma", Keys.Shift | Keys.G, Strengths, s => s.Noise, (s, v) => s.Noise = v),
        new("dengeleme", "Ses &dengeleme", "Ses dengeleme", Keys.Shift | Keys.D, ["&Kapalı", "Parçalar &arasında", "Parça &içinde de"],
            s => s.Leveling, (s, v) => s.Leveling = v),
    ];
}

/// <summary>Efektlerin açılıp kapanması ve söylenmesi.</summary>
internal sealed partial class PlayerController
{
    public EffectSettings Effects => Settings.Effects;

    public void SetEffect(Effect effect, int level)
    {
        effect.Set(Effects, level);
        ApplyEffects();
        Say?.Invoke($"{effect.Name}: {effect.LevelName(Effects)}", true);
    }

    /// <summary>Kısayol: sonraki düzeye geçer, sonuncudan sonra kapanır.</summary>
    public void CycleEffect(Effect effect)
    {
        int next = (effect.Get(Effects) + 1) % effect.Levels.Length;
        // Kullanıcı kendi ayarını hiç yapmadıysa "Özel" bomboştur; atla.
        if (effect.Id == "ekolayzer-ayar" && next == effect.Levels.Length - 1 && Effects.CustomBands.All(b => b == 0)) next = 0;
        SetEffect(effect, next);
    }

    public void ToggleMono()
    {
        Effects.Mono = !Effects.Mono;
        ApplyEffects();
        Say?.Invoke(Effects.Mono ? "Mono açık" : "Mono kapalı", true);
    }

    public void TurnOffEffects()
    {
        bool any = Effects.AnyOn();
        Effects.TurnOff();
        ApplyEffects();
        Say?.Invoke(any ? "Bütün efektler kapatıldı" : "Açık efekt yok", true);
    }

    public void SayEffects() => Say?.Invoke(Effects.AnyOn() ? ActiveEffects() : "Açık efekt yok", true);

    public string ActiveEffects()
    {
        IEnumerable<string> on = Effect.All.Where(e => e.Get(Effects) > 0).Select(e => $"{e.Name}: {e.LevelName(Effects)}");
        return string.Join(", ", Effects.Mono ? on.Append("Mono") : on);
    }

    /// <summary>Ekolayzer penceresi değer değiştikçe çağırır; sonuç hemen duyulur.</summary>
    public void SetEqualizer(string id, int[] customBands)
    {
        Effects.Equalizer = id;
        Effects.CustomBands = [.. customBands];
        ApplyEffects();
    }

    private void ApplyEffects()
    {
        _engine.SetEffects(Effects);
        Updated?.Invoke();
    }
}
