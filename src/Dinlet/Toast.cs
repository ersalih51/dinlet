namespace Dinlet;

/// <summary>Windows bildirimi. Dinlet öndeki pencere değilken (Dosya Gezgini'nden ekleme gibi) haber vermek için kullanılır.</summary>
internal sealed class Toast : IDisposable
{
    private readonly NotifyIcon _icon = new() { Icon = Theme.AppIcon.Value, Text = "Dinlet" };
    private readonly System.Windows.Forms.Timer _hide = new() { Interval = 7000 };

    public Toast() => _hide.Tick += (_, _) => { _hide.Stop(); _icon.Visible = false; Finished?.Invoke(); };

    public event Action? Finished;

    public void Show(string text)
    {
        _icon.Visible = true;
        _icon.ShowBalloonTip(5000, "Dinlet", text, ToolTipIcon.None);
        _hide.Stop();
        _hide.Start();
    }

    public void Dispose() { _hide.Dispose(); _icon.Dispose(); }
}
