namespace Dinlet;

/// <summary>
/// Arka planda çalışma. Tercih açıkken pencereyi kapatmak (Alt+F4 ya da çarpı) Dinlet'i bitirmez: pencere gizlenir,
/// çalma sürer ve sistem tepsisinde bir simge kalır. Tam çıkış Dosya menüsünden ya da simgenin menüsünden yapılır.
/// </summary>
internal sealed partial class MainForm
{
    private NotifyIcon? _tray;
    private bool _exiting;

    /// <summary>Çıkış öğeleri: tercih ne olursa olsun programı bitirir.</summary>
    private void Exit()
    {
        _exiting = true;
        Close();
        _exiting = false; // kapanma bir nedenle gerçekleşmediyse sonraki Alt+F4 yine gizlesin
    }

    /// <summary>Kurulum programı güncellemeden ya da kaldırmadan önce ister; açık iletişim penceresi varsa önce o kapanır.</summary>
    internal void ExitFromSetup() => Post(() =>
    {
        foreach (Form dialog in Application.OpenForms.Cast<Form>().Where(f => f != this).Reverse().ToArray()) dialog.Close();
        BeginInvoke(Exit);
    });

    /// <summary>Kapatma isteği gizlemeye çevrilecek mi. Windows kapanırken gibi durumlarda Dinlet de kapanır.</summary>
    private bool HidesInsteadOfClosing(CloseReason reason) =>
        _player.Settings.RunInBackground && !_exiting && reason == CloseReason.UserClosing;

    /// <summary>Windows açılırken başlatıldı: pencere gösterilmez, yalnızca simge durur.</summary>
    internal void StartHidden()
    {
        StartRunning();
        KeepWindowsCurrent();
        ShowTray();
    }

    private void ShowTray()
    {
        _tray ??= CreateTray();
        UpdateTrayText();
        _tray.Visible = true;
    }

    private void HideToTray()
    {
        ShowTray();
        Hide();
        if (_player.Settings.AnnounceBackground)
            _tray!.ShowBalloonTip(5000, "Dinlet", "Dinlet arka planda çalışıyor.", ToolTipIcon.None);
    }

    /// <summary>Gizlenmiş ya da küçültülmüş pencereyi geri getirir.</summary>
    private void BringToFrontNow()
    {
        if (!Visible)
        {
            Show();
            if (_tray is not null) _tray.Visible = false;
        }
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    private NotifyIcon CreateTray()
    {
        var menu = new ContextMenuStrip { Renderer = _menu.Renderer };
        ToolStripMenuItem Item(string text, Action run) => new(text, null, (_, _) => run());
        menu.Items.AddRange([
            Item("Dinlet'i &göster", BringToFrontNow), new ToolStripSeparator(),
            Item("Ça&l veya duraklat", _player.PlayOrPause), Item("Ö&nceki", _player.Previous), Item("&Sonraki", _player.Next), new ToolStripSeparator(),
            Item("&Çıkış", Exit),
        ]);
        // İlk öğe seçili gelir; yoksa menü açılınca ekran okuyucu susar. İlk odak olayı kaybolabildiği için yinelenir.
        menu.Opened += async (_, _) =>
        {
            foreach (int wait in new[] { 50, 150 })
            {
                await Task.Delay(wait);
                ToolStripItem first = menu.Items[0];
                if (menu.Visible && !menu.Items.Cast<ToolStripItem>().Any(i => i.Selected && i != first)) RaiseFocus(first);
            }
        };
        var tray = new NotifyIcon { Icon = Theme.AppIcon.Value, ContextMenuStrip = menu };
        // Fareyle tıklama ve klavyede Enter ya da boşluk aynı işi yapar.
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) BringToFrontNow(); };
        tray.DoubleClick += (_, _) => BringToFrontNow();
        return tray;
    }

    /// <summary>Simgenin üzerine gelince çalan parçanın adı okunur. Windows en çok 127 harf kabul eder.</summary>
    private void UpdateTrayText()
    {
        if (_tray is null) return;
        string text = Text.Length <= 120 ? Text : Text[..100].TrimEnd() + "... - Dinlet";
        if (_tray.Text != text) _tray.Text = text;
    }

    private void DisposeTray()
    {
        if (_tray is null) return;
        _tray.Visible = false;
        _tray.ContextMenuStrip?.Dispose();
        _tray.Dispose();
    }
}
