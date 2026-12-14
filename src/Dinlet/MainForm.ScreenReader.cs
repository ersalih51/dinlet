using System.Runtime.CompilerServices;

namespace Dinlet;

/// <summary>
/// Menüye girişin ve pencereye dönüşün ekran okuyucuda duyulması. NVDA bu iki geçişte kendiliğinden susar:
/// menü çubuğunun adını söylemez, menü ya da iletişim penceresi kapanınca ana pencereyi yeniden okumaz.
/// </summary>
internal sealed partial class MainForm
{
    /// <summary>Menü kapanınca NVDA odağı 50 ms sonra yeniden arar ve o sırada konuşmayı kesebilir; duyuru ondan sonra gelmeli.</summary>
    private readonly System.Windows.Forms.Timer _returnNotice = new() { Interval = 180 };
    private readonly System.Windows.Forms.Timer _menuFocus = new() { Interval = 90 };
    private int _menuFocusTries, _returnTries;
    private bool _menuRan;      // menüden bir işlev çalıştırıldı; kendi duyurusu vardır

    private void PrepareScreenReader()
    {
        _returnNotice.Tick += (_, _) =>
        {
            // Kapanan pencereden odak geç dönebilir; birkaç kez beklenir.
            if (!_menuRan && !_menuOpen && !_view.Focused && ActiveForm == this && _returnTries++ < 5) return;
            _returnNotice.Stop();
            if (!_menuRan && !_menuOpen && _view.Focused) Announcer.Say(this, WindowText, false);
        };
        _menuFocus.Tick += (_, _) => RepeatMenuFocus();
        _menu.MenuActivate += (_, _) =>
        {
            _menuRan = false;
            // NVDA öğe adını odak geldiği anda okur. Ad yalnızca girişte uzundur; sağ ve sol okla dönünce yine "Dosya" denir.
            _menu.Items[0].AccessibleName = "Menü çubuğu, " + PlainName(_menu.Items[0]);
            _menuFocusTries = 0;
            _menuFocus.Start();
        };
        _menu.MenuDeactivate += (_, _) =>
        {
            if (Disposing || IsDisposed) return; // menü açıkken program kapandı
            _menuFocus.Stop();
            _menu.Items[0].AccessibleName = null;
            AnnounceReturn();
        };
        _context.Opened += (_, _) => _menuRan = false;
        _context.Closed += (_, _) => AnnounceReturn();
    }

    /// <summary>
    /// Pencereye dönünce söylenen. Alt+Tab ile gelince ekran okuyucunun başlıktan okuduğunun aynısıdır: parça çalıyor ya da
    /// duraklatılmışsa numarası, adı ve durumu; değilse yalnızca "Dinlet pencere".
    /// </summary>
    private string WindowText => Text + " pencere";

    private static string PlainName(ToolStripItem item) => item.Text!.Replace("&", "");

    /// <summary>
    /// Pencere öne geldikten sonraki ilk menü açılışında Windows odak olayını ekran okuyucuya iletmiyor.
    /// Olay kısa aralıklarla iki kez yinelenir; NVDA aynı öğenin yinelenen olayını kendisi ayıklar, iki kez okumaz.
    /// </summary>
    private void RepeatMenuFocus()
    {
        ToolStripItem first = _menu.Items[0];
        bool onFirst = _menuOpen && first.Selected && first is ToolStripMenuItem { DropDown.Visible: false };
        if (onFirst && _menuFocusTries < 2) RaiseFocus(first);
        if (onFirst && ++_menuFocusTries < 5) return;
        _menuFocus.Stop();
        first.AccessibleName = null;
    }

    private static void RaiseFocus(ToolStripItem item)
    {
        try { SelectItem(item, true); }
        catch (MissingMethodException) { } // .NET'in sonraki sürümünde bu iç yöntem kalkarsa yalnızca yineleme olmaz
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Select")]
    private static extern void SelectItem(ToolStripItem item, bool forceRaiseAccessibilityFocusChanged);

    /// <summary>Menüden ya da iletişim penceresinden bir şey yapmadan dönüldü: nerede olunduğu söylenir.</summary>
    internal void AnnounceReturn()
    {
        _returnTries = 0;
        _returnNotice.Stop();
        _returnNotice.Start();
    }

    internal void AnnounceReturnFromDialog()
    {
        _menuRan = false;
        AnnounceReturn();
    }
}
