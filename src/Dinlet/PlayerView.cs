using System.Drawing.Drawing2D;
using Dinlet.Core;
using Dinlet.Core.Audio;

namespace Dinlet;

/// <summary>
/// Penceredeki oynatıcı bölümü: kayıt adı, süre, ilerleme çubuğu ve fareyle kullanılan düğmeler.
/// Yazılar çizimdir; sürekli değişen süre ekran okuyucuya bildirilmez. Aynı işlerin hepsi menüde ve kısayollarda vardır.
/// </summary>
internal sealed class PlayerView : Control
{
    private enum Part { None, Previous, Play, Pause, Stop, Next, Progress, Volume }

    private static readonly Part[] Buttons = [Part.Previous, Part.Play, Part.Pause, Part.Stop, Part.Next];
    private readonly PlayerController _player;
    private readonly ToolTip _tip = new();
    private Part _hover, _pressed;
    private float _dragProgress = -1;

    public PlayerView(PlayerController player)
    {
        _player = player;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = false;
        // Pencere açılınca yalnızca "Dinlet" okunsun. NVDA, adı boş ya da yalnızca boşluk olan alanın türünü
        // söyler ("panosu"). Adı tek bir NUL karakteri olunca alanı adlı sayar, NUL'u da okumadan atar: ikisi de susar.
        AccessibleName = "\0";
        AccessibleRole = AccessibleRole.Pane;
    }

    /// <summary>Ok tuşları iletişim penceresindeki gibi odak gezdirmesin; kısayol olarak kullanılıyor.</summary>
    protected override bool IsInputKey(Keys keyData) => true;

    private float S(float value) => value * DeviceDpi / 96f;

    private RectangleF Area(Part part)
    {
        float margin = S(24), size = S(44), gap = S(10), y = Height - S(62);
        return part switch
        {
            Part.Progress => new RectangleF(margin, S(106), Width - 2 * margin, S(22)),
            Part.Volume => new RectangleF(Width - margin - S(130), y + S(11), S(130), S(22)),
            Part.None => RectangleF.Empty,
            _ => new RectangleF(margin + Array.IndexOf(Buttons, part) * (size + gap), y, size, size),
        };
    }

    private Part HitTest(Point p) =>
        Enum.GetValues<Part>().Skip(1).FirstOrDefault(part => Area(part).Contains(p));

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Theme.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        bool stopped = _player.State == PlayState.Stopped;
        TimeSpan duration = _player.Duration;
        double ratio = duration > TimeSpan.Zero ? Math.Clamp(_player.Position / duration, 0, 1) : 0;
        if (_dragProgress >= 0) ratio = _dragProgress;
        float margin = S(24);

        // Süre: Winamp'ın yeşil göstergesi gibi
        using var timeFont = new Font("Consolas", 27f, FontStyle.Bold);
        string time = stopped ? "0:00" : TimeText.Clock(_dragProgress >= 0 ? duration * ratio : _player.Position);
        Size timeSize = TextRenderer.MeasureText(g, time, timeFont, Size.Empty, TextFormatFlags.NoPadding);
        int timeWidth = (int)Math.Max(timeSize.Width, S(110));
        TextRenderer.DrawText(g, time, timeFont, new Rectangle((int)margin, (int)S(22), timeWidth, (int)S(48)),
            stopped ? Theme.Muted : Theme.Led, TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter);

        // Kayıt adı ve durum
        int left = (int)(margin + timeWidth + S(20)), width = Math.Max(10, Width - left - (int)margin);
        using var titleFont = new Font("Segoe UI Semibold", 15f);
        using var infoFont = new Font("Segoe UI", 10.5f);
        const TextFormatFlags oneLine = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding
            | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
        TextRenderer.DrawText(g, _player.Playlist.Current?.Name ?? "Dinlemek için bir dosya açın", titleFont,
            new Rectangle(left, (int)S(18), width, (int)S(34)), Theme.Text, oneLine);
        TextRenderer.DrawText(g, InfoLine(stopped, duration), infoFont,
            new Rectangle(left, (int)S(54), width, (int)S(24)), Theme.Muted, oneLine);

        DrawBar(g, Area(Part.Progress), (float)ratio, Theme.Accent, _hover == Part.Progress);
        foreach (Part part in Buttons) DrawButton(g, part);

        RectangleF volume = Area(Part.Volume);
        TextRenderer.DrawText(g, $"Ses %{_player.Settings.Volume}", infoFont,
            new Rectangle((int)(volume.Left - S(92)), (int)volume.Top, (int)S(80), (int)volume.Height), Theme.Muted,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        DrawBar(g, volume, _player.Settings.Volume / 100f, Theme.Led, _hover == Part.Volume);
    }

    private string InfoLine(bool stopped, TimeSpan duration)
    {
        Playlist list = _player.Playlist;
        if (list.Count == 0) return "Dosya aç: L    Klasör aç: Shift+L";
        var parts = new List<string> { $"{list.CurrentIndex + 1} / {list.Count}" };
        if (!stopped) parts.Add(_player.IsLive ? "Canlı yayın" : $"Süre {TimeText.Clock(duration)}");
        if (!stopped && _player.IsLive && _player.StreamTitle is { } song) parts.Add(song);
        if (_player.IsConnecting) parts.Add("Bağlanıyor");
        if (_player.State == PlayState.Paused) parts.Add("Duraklatıldı");
        if (_player.Speed != 1 && !_player.IsLive) parts.Add($"Hız {PlayerController.SpeedText(_player.Speed)}");
        if (_player.IsRecording) parts.Add($"Kaydediliyor {TimeText.Clock(_player.RecordedTime)}");
        if (_player.SleepLeft is { } left) parts.Add($"Uyku {TimeText.Clock(left)}");
        if (list.Queue.Count > 0) parts.Add($"Sırada {list.Queue.Count}");
        if (_player.AmbienceOn) parts.Add($"Arka plan: {_player.AmbienceName}");
        if (_player.Settings.Balance != 0) parts.Add($"Denge {_player.BalanceText()}");
        if (list.Shuffle) parts.Add("Karıştır");
        if (list.Repeat != RepeatMode.Off) parts.Add(PlayerController.RepeatText(list.Repeat));
        if (_player.Effects.AnyOn()) parts.Add(_player.ActiveEffects()); // uzun olabilir; sığmazsa sonu kesilir
        return string.Join("   •   ", parts);
    }

    private void DrawBar(Graphics g, RectangleF area, float ratio, Color color, bool hover)
    {
        float h = S(hover ? 8 : 6);
        var track = new RectangleF(area.X, area.Y + (area.Height - h) / 2, area.Width, h);
        using var back = new SolidBrush(SystemInformation.HighContrast ? SystemColors.GrayText : Theme.Raised);
        using var fill = new SolidBrush(color);
        FillPill(g, back, track);
        float w = track.Width * ratio;
        if (w > h) FillPill(g, fill, track with { Width = w });
        float knob = S(hover ? 16 : 13);
        float x = Math.Clamp(track.X + w, track.X + knob / 2, track.Right - knob / 2);
        g.FillEllipse(fill, x - knob / 2, area.Y + (area.Height - knob) / 2, knob, knob);
    }

    private static void FillPill(Graphics g, Brush brush, RectangleF r)
    {
        using var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, r.Height, r.Height, 90, 180);
        path.AddArc(r.Right - r.Height, r.Y, r.Height, r.Height, 270, 180);
        path.CloseFigure();
        g.FillPath(brush, path);
    }

    private void DrawButton(Graphics g, Part part)
    {
        RectangleF r = Area(part);
        bool active = part == Part.Play && _player.State == PlayState.Playing
            || part == Part.Pause && _player.State == PlayState.Paused;
        bool lit = active || _hover == part;
        using (var back = new SolidBrush(active ? Theme.Accent : _hover == part ? ControlPaint.Light(Theme.Raised, .2f) : Theme.Raised))
            g.FillEllipse(back, r);
        if (SystemInformation.HighContrast) g.DrawEllipse(SystemPens.WindowText, r);

        using var ink = new SolidBrush(active ? Theme.OnAccent : lit ? Color.White : Theme.Text);
        if (SystemInformation.HighContrast) ink.Color = active ? SystemColors.HighlightText : SystemColors.WindowText;
        float u = r.Width / 24f, cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
        void Triangle(float x, int direction) => g.FillPolygon(ink,
            [new PointF(x, cy - 5 * u), new PointF(x + direction * 8 * u, cy), new PointF(x, cy + 5 * u)]);
        switch (part)
        {
            case Part.Play: Triangle(cx - 3 * u, 1); break;
            case Part.Pause:
                g.FillRectangle(ink, cx - 4.5f * u, cy - 5 * u, 3 * u, 10 * u);
                g.FillRectangle(ink, cx + 1.5f * u, cy - 5 * u, 3 * u, 10 * u);
                break;
            case Part.Stop: g.FillRectangle(ink, cx - 4.5f * u, cy - 4.5f * u, 9 * u, 9 * u); break;
            case Part.Next: Triangle(cx - 5 * u, 1); g.FillRectangle(ink, cx + 3 * u, cy - 5 * u, 2 * u, 10 * u); break;
            case Part.Previous: Triangle(cx + 5 * u, -1); g.FillRectangle(ink, cx - 5 * u, cy - 5 * u, 2 * u, 10 * u); break;
        }
    }

    private static string Describe(Part part) => part switch
    {
        Part.Previous => "Önceki (Z)",
        Part.Play => "Çal (X)",
        Part.Pause => "Duraklat veya devam et (C)",
        Part.Stop => "Durdur (V)",
        Part.Next => "Sonraki (B)",
        Part.Volume => "Ses (yukarı ve aşağı ok)",
        _ => "",
    };

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_pressed is Part.Progress or Part.Volume) { Drag(e.X); return; }
        Part now = HitTest(e.Location);
        if (now == _hover) return;
        _hover = now;
        Cursor = now == Part.None ? Cursors.Default : Cursors.Hand;
        _tip.SetToolTip(this, Describe(now));
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = Part.None;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left) return;
        _pressed = HitTest(e.Location);
        if (_pressed == Part.Progress && (_player.State == PlayState.Stopped || _player.IsLive)) _pressed = Part.None;
        if (_pressed is Part.Progress or Part.Volume) Drag(e.X);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        Part part = _pressed;
        _pressed = Part.None;
        if (part == Part.Progress && _dragProgress >= 0) _player.SeekTo(_player.Duration * _dragProgress);
        _dragProgress = -1;
        if (part == HitTest(e.Location))
        {
            switch (part)
            {
                case Part.Previous: _player.Previous(); break;
                case Part.Play: _player.Play(); break;
                case Part.Pause: _player.TogglePause(); break;
                case Part.Stop: _player.Stop(); break;
                case Part.Next: _player.Next(); break;
            }
        }
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        _player.ChangeVolume(Math.Sign(e.Delta));
    }

    private void Drag(int x)
    {
        RectangleF r = Area(_pressed);
        float ratio = Math.Clamp((x - r.X) / r.Width, 0, 1);
        if (_pressed == Part.Progress) _dragProgress = ratio;
        else if ((int)Math.Round(ratio * 100) != _player.Settings.Volume) _player.SetVolume((int)Math.Round(ratio * 100));
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tip.Dispose();
        base.Dispose(disposing);
    }
}
