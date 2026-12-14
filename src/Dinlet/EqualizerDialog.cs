using System.Drawing.Drawing2D;
using Dinlet.Core;

namespace Dinlet;

/// <summary>
/// Alt+G: on bantlı ekolayzer. Her bant bir açılır listedir; yukarı ok yükseltir, aşağı ok alçaltır ve ekran okuyucu
/// değeri kendisi okur. Değişiklik hemen duyulur; Vazgeç eski ayara döner.
/// </summary>
internal sealed class EqualizerDialog : DialogBase
{
    protected override bool AnnounceWhenAccepted => true;

    private const int Max = EffectSettings.MaxBand;
    private static readonly string[] Regions =
        ["derin bas", "bas", "bas", "alt orta", "alt orta", "orta", "üst orta", "üst orta", "tiz", "ince tiz"];

    private readonly ComboBox _preset;
    private readonly ComboBox[] _bands;
    private readonly Curve _curve = new() { Dock = DockStyle.Top, Height = 110, Margin = new Padding(0, 0, 0, 14) };
    private readonly string[] _ids = [EffectSettings.EqualizerOff, .. EffectSettings.Presets.Select(p => p.Id), EffectSettings.EqualizerCustom];
    private readonly Action<string, int[]> _apply;
    private int[] _custom;
    private bool _filling;

    public EqualizerDialog(EffectSettings settings, Action<string, int[]> apply) : base("Ekolayzer", new Size(640, 470), false)
    {
        _apply = apply;
        _custom = [.. settings.CustomBands];
        string oldId = settings.Equalizer;
        int[] oldCustom = [.. settings.CustomBands];

        Control presetPair = LabeledList("&Hazır ayar", ["Kapalı", .. EffectSettings.Presets.Select(p => p.Name), "Özel"],
            Math.Max(0, Array.IndexOf(_ids, settings.Equalizer)), 240, out _preset);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 2, Margin = Padding.Empty };
        for (int i = 0; i < 5; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
        string[] values = [.. Enumerable.Range(0, 2 * Max + 1).Select(i => Describe(Max - i))];
        _bands = new ComboBox[EffectSettings.BandFrequencies.Length];
        int[] now = settings.GetBands();
        for (int i = 0; i < _bands.Length; i++)
        {
            int f = EffectSettings.BandFrequencies[i];
            // Ekran okuyucu "1 kHz" yerine birimi sözle duysun; görünen yazı kısa kalsın.
            string shown = f < 1000 ? $"{f} Hz" : $"{f / 1000} kHz";
            Control pair = LabeledList(shown, values, Max - now[i], 104, out _bands[i], $"{f} Hertz, {Regions[i]}");
            pair.TabIndex = i;
            grid.Controls.Add(pair, i % 5, i / 5);
        }
        _curve.Values = now;

        _preset.SelectedIndexChanged += (_, _) => { if (!_filling) ShowPreset(); };
        foreach (ComboBox band in _bands) band.SelectedIndexChanged += (_, _) => { if (!_filling) BandChanged(); };

        Button ok = Theme.DialogButton("Ta&mam", DialogResult.OK), reset = Theme.DialogButton("Bantları &sıfırla"),
            cancel = Theme.DialogButton("Va&zgeç", DialogResult.Cancel);
        reset.Click += (_, _) =>
        {
            Fill(_ids.Length - 1, new int[_bands.Length]);
            BandChanged();
            Announcer.Say(this, "Bütün bantlar sıfır", false);
        };
        TableLayoutPanel body = Stack(presetPair, _curve, grid);
        FlowLayoutPanel buttons = ButtonRow(ok, reset, cancel);
        Controls.AddRange([body, buttons]);
        body.TabIndex = 0; buttons.TabIndex = 1;
        AcceptButton = ok;
        CancelButton = cancel;
        ActiveControl = _preset;
        FormClosing += (_, _) => { if (DialogResult != DialogResult.OK) _apply(oldId, oldCustom); };
    }

    /// <summary>Eksi işaretini ekran okuyucular çoğu zaman atlar; bu yüzden sözle yazılır.</summary>
    private static string Describe(int decibels) => decibels switch { > 0 => $"Artı {decibels}", < 0 => $"Eksi {-decibels}", _ => "0" };

    private int[] Bands => [.. _bands.Select(b => Max - b.SelectedIndex)];

    private void ShowPreset()
    {
        string id = _ids[_preset.SelectedIndex];
        Fill(_preset.SelectedIndex, id == EffectSettings.EqualizerCustom ? _custom
            : EffectSettings.Presets.FirstOrDefault(p => p.Id == id)?.Bands ?? new int[_bands.Length]);
        _apply(id, _custom);
    }

    private void BandChanged()
    {
        _custom = Bands;
        Fill(_ids.Length - 1, _custom);
        _apply(EffectSettings.EqualizerCustom, _custom);
    }

    private void Fill(int preset, int[] values)
    {
        _filling = true;
        _preset.SelectedIndex = preset;
        for (int i = 0; i < _bands.Length; i++) _bands[i].SelectedIndex = Max - values[i];
        _filling = false;
        _curve.Values = values;
        _curve.Invalidate();
    }

    /// <summary>Ayarın eğrisi. Yalnızca görenler içindir; aynı bilgi kutularda yazılıdır.</summary>
    private sealed class Curve : Control
    {
        public int[] Values = [];

        public Curve()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            AccessibleRole = AccessibleRole.Graphic;
            TabStop = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (Values.Length < 2) return;
            float middle = Height / 2f, scale = (Height / 2f - 10) / Max, step = (float)Width / Values.Length;
            using var axis = new Pen(Theme.Muted) { DashStyle = DashStyle.Dot };
            g.DrawLine(axis, 0, middle, Width, middle);
            PointF[] points = [.. Values.Select((v, i) => new PointF((i + 0.5f) * step, middle - v * scale))];
            using var line = new Pen(Theme.Accent, 2.5f * DeviceDpi / 96f);
            g.DrawCurve(line, points, 0.4f);
            using var dot = new SolidBrush(Theme.Led);
            float r = 4f * DeviceDpi / 96f;
            foreach (PointF p in points) g.FillEllipse(dot, p.X - r, p.Y - r, 2 * r, 2 * r);
        }
    }
}
