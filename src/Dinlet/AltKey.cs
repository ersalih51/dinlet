using System.Runtime.CompilerServices;

namespace Dinlet;

/// <summary>
/// Tek başına basılıp bırakılan Alt ile menü çubuğunu açar. Bu işi Windows da yapar, ama Alt+Tab ile başka pencereye
/// geçilirken Alt'ın bırakıldığını öğrenemez; tuşu yarım kalmış sayar ve dönüşteki ilk Alt basışını yutar.
/// Alt'a menü kapalıyken basılınca Windows'un sayacına hiç uğratılmaz, böylece yarım kalan basış olmaz.
/// </summary>
internal sealed class AltKey(Form form, MenuStrip menu, Func<bool> menuOpen) : IMessageFilter
{
    private const int KeyDown = 0x100, SysKeyDown = 0x104, KeyUp = 0x101, SysKeyUp = 0x105;
    private bool _taken;    // basılışı biz aldık, bırakılışı da bizimdir
    private bool _alone;    // Alt'tan sonra başka tuşa ya da fareye basılmadı

    /// <summary>Pencere arkaya geçti: bırakılış artık gelmeyecek.</summary>
    public void Forget() => _taken = _alone = false;

    public bool PreFilterMessage(ref Message m)
    {
        bool alt = m.WParam == (nint)Keys.Menu;
        switch (m.Msg)
        {
            case SysKeyDown when alt && !menuOpen() && Control.FromChildHandle(m.HWnd)?.FindForm() == form:
                bool held = (m.LParam.ToInt64() & 0x40000000) != 0;
                if (!held)
                {
                    _taken = true;
                    _alone = (Control.ModifierKeys & (Keys.Control | Keys.Shift)) == 0;
                }
                return _taken;

            case SysKeyUp or KeyUp when alt && _taken:
                bool open = _alone && m.Msg == SysKeyUp;
                Forget();
                if (open) OpenMenu(menu);
                return true;

            case KeyDown or SysKeyDown:
            case 0x201 or 0x204 or 0x207 or 0xA1 or 0xA4: // fare düğmeleri
                _alone = false;
                break;
        }
        return false;
    }

    private static void OpenMenu(MenuStrip menu)
    {
        try { OnMenuKey(menu); }
        catch (MissingMethodException) { menu.Items[0].Select(); } // .NET'in sonraki sürümünde bu iç yöntem kalkarsa
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "OnMenuKey")]
    private static extern bool OnMenuKey(MenuStrip menu);
}
