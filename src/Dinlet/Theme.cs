using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Dinlet;

/// <summary>Renkler ve menü görünümü. Windows'ta yüksek karşıtlık açıksa kullanıcının sistem renkleri geçerlidir.</summary>
internal static class Theme
{
    private static bool HighContrast => SystemInformation.HighContrast;

    public static Color Back => HighContrast ? SystemColors.Window : Color.FromArgb(0x12, 0x16, 0x1D);
    public static Color Surface => HighContrast ? SystemColors.Window : Color.FromArgb(0x1B, 0x21, 0x2B);
    public static Color Raised => HighContrast ? SystemColors.Window : Color.FromArgb(0x2A, 0x33, 0x41);
    public static Color Text => HighContrast ? SystemColors.WindowText : Color.FromArgb(0xF1, 0xF4, 0xF8);
    public static Color Muted => HighContrast ? SystemColors.WindowText : Color.FromArgb(0xA9, 0xB4, 0xC4);
    /// <summary>Winamp'ın yeşil göstergesine selam.</summary>
    public static Color Led => HighContrast ? SystemColors.WindowText : Color.FromArgb(0x4A, 0xE0, 0x8C);
    public static Color Accent => HighContrast ? SystemColors.Highlight : Color.FromArgb(0xFF, 0xB8, 0x4D);
    public static Color OnAccent => HighContrast ? SystemColors.HighlightText : Color.FromArgb(0x12, 0x16, 0x1D);

    public static void Apply(Form form)
    {
        form.BackColor = Back;
        form.ForeColor = Text;
        form.Font = new Font("Segoe UI", 10.5f);
        form.Icon = AppIcon.Value;
        form.HandleCreated += (_, _) =>
        {
            int dark = HighContrast ? 0 : 1;
            _ = DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int)); // koyu başlık çubuğu
        };
    }

    public static readonly Lazy<Icon> AppIcon = new(() =>
        new Icon(typeof(Theme).Assembly.GetManifestResourceStream("simge")!));

    public static void StyleInput(Control control)
    {
        control.BackColor = Surface;
        control.ForeColor = Text;
    }

    public static Button DialogButton(string text, DialogResult result = DialogResult.None) => new()
    {
        Text = text,
        DialogResult = result,
        AutoSize = true,
        MinimumSize = new Size(100, 34),
        FlatStyle = HighContrast ? FlatStyle.Standard : FlatStyle.Flat,
        BackColor = Raised,
        ForeColor = Text,
        Margin = new Padding(8, 8, 0, 0),
    };

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? app, string? ids);

    /// <summary>Kaydırma çubukları da koyu olsun.</summary>
    public static void DarkScrollBars(Control control)
    {
        if (!HighContrast) control.HandleCreated += (_, _) => _ = SetWindowTheme(control.Handle, "DarkMode_Explorer", null);
    }
}

/// <summary>Menüleri uygulamanın renkleriyle çizer; yapısı Windows'un standart menüsüdür.</summary>
internal sealed class MenuRenderer() : ToolStripProfessionalRenderer(new Colors())
{
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        bool usable = e.Item is CommandMenuItem item ? item.Usable : e.Item.Enabled;
        e.TextColor = !usable ? Theme.Muted : e.Item.Selected ? Theme.OnAccent : Theme.Text;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item?.Selected == true ? Theme.OnAccent : Theme.Text;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        Rectangle r = e.ImageRectangle;
        using var pen = new Pen(e.Item.Selected ? Theme.OnAccent : Theme.Accent, Math.Max(2, r.Width / 8f));
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawLines(pen,
        [
            new PointF(r.Left + r.Width * .2f, r.Top + r.Height * .55f),
            new PointF(r.Left + r.Width * .42f, r.Top + r.Height * .75f),
            new PointF(r.Left + r.Width * .8f, r.Top + r.Height * .28f),
        ]);
    }

    private sealed class Colors : ProfessionalColorTable
    {
        public Colors() => UseSystemColors = false;
        public override Color MenuStripGradientBegin => Theme.Back;
        public override Color MenuStripGradientEnd => Theme.Back;
        public override Color ToolStripDropDownBackground => Theme.Surface;
        public override Color ImageMarginGradientBegin => Theme.Surface;
        public override Color ImageMarginGradientMiddle => Theme.Surface;
        public override Color ImageMarginGradientEnd => Theme.Surface;
        public override Color MenuItemSelected => Theme.Accent;
        public override Color MenuItemSelectedGradientBegin => Theme.Accent;
        public override Color MenuItemSelectedGradientEnd => Theme.Accent;
        public override Color MenuItemPressedGradientBegin => Theme.Raised;
        public override Color MenuItemPressedGradientEnd => Theme.Raised;
        public override Color MenuItemBorder => Theme.Accent;
        public override Color MenuBorder => Theme.Raised;
        public override Color SeparatorDark => Theme.Raised;
        public override Color SeparatorLight => Theme.Surface;
    }
}
