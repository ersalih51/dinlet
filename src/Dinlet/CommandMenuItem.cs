using System.Runtime.CompilerServices;

namespace Dinlet;

/// <summary>
/// O an kullanılamayan öğe de ok tuşlarıyla gezilir ve ekran okuyucu "geçersiz" der; Windows'un kendi menüleri gibi.
/// Windows Forms böyle öğeleri atlar ve üzerine gelinince haber vermez.
/// </summary>
internal sealed class CommandMenuItem(string text, EventHandler onClick) : ToolStripMenuItem(text, null, onClick)
{
    public bool Usable => base.Enabled;

    /// <summary>
    /// Menü sıradaki öğeyi ararken yalnızca etkin olanlara bakar; bu yüzden seçilene kadar etkin görünür.
    /// Seçilince gerçek durumunu bildirir.
    /// </summary>
    public override bool Enabled
    {
        get => base.Enabled || (!Selected && IsOnDropDown);
        set => base.Enabled = value;
    }

    protected override void OnSelectedChanged(EventArgs e)
    {
        base.OnSelectedChanged(e);
        if (!Selected || Usable || AccessibilityObject is not ToolStripItemAccessibleObject accessible) return;
        try { RaiseFocusChanged(accessible); }
        catch (MissingMethodException) { } // .NET'in sonraki sürümünde bu iç yöntem kalkarsa yalnızca bildirim olmaz
    }

    protected override bool ProcessMnemonic(char charCode)
    {
        if (Usable) return base.ProcessMnemonic(charCode);
        if (!Control.IsMnemonic(charCode, Text)) return false;
        Select();
        return true;
    }

    protected override void OnClick(EventArgs e)
    {
        if (Usable) base.OnClick(e);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "RaiseFocusChanged")]
    private static extern void RaiseFocusChanged(ToolStripItemAccessibleObject accessible);
}
