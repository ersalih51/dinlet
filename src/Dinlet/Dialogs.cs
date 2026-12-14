using Dinlet.Core;

namespace Dinlet;

/// <summary>İletişim pencerelerinin ortak görünümü ve konuşma yolu.</summary>
internal class DialogBase : Form
{
    protected DialogBase(string title, Size size, bool resizable)
    {
        Theme.Apply(this);
        Text = title;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = size;
        Padding = new Padding(16);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = resizable ? FormBorderStyle.Sizable : FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
    }

    /// <summary>Tamam ile kapanınca da ana pencereye dönüldüğü söylensin mi. Sonucu duyulan işlerde gerekmez.</summary>
    protected virtual bool AnnounceWhenAccepted => false;

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        if (Owner is MainForm main && (DialogResult is not (DialogResult.OK or DialogResult.Yes) || AnnounceWhenAccepted)) main.AnnounceReturnFromDialog();
    }

    /// <summary>
    /// Denetimleri alt alta dizer. Sıraları ekran okuyucunun gördüğü sırayla aynıdır: yazısı hemen önünde duran bir
    /// kutuda NVDA yazıyı pencere metni sanıp ikinci kez okumaz. Dock ile dizilen yazılarda bu sıra ters dönüyordu.
    /// </summary>
    protected static TableLayoutPanel Stack(params Control[] rows)
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = rows.Length + 1 };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bool stretched = false;
        for (int i = 0; i < rows.Length; i++)
        {
            bool fill = rows[i].Dock == DockStyle.Fill;
            stretched |= fill;
            panel.RowStyles.Add(fill ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            rows[i].TabIndex = i;
            panel.Controls.Add(rows[i], 0, i);
        }
        panel.RowStyles.Add(stretched ? new RowStyle(SizeType.Absolute, 0) : new RowStyle(SizeType.Percent, 100));
        return panel;
    }

    /// <summary>Yazısıyla birlikte bir açılır liste. İkisinin erişilebilir adı aynıdır; NVDA bir kez okur.</summary>
    protected static Control LabeledList(string text, string[] items, int selected, int width, out ComboBox box, string? name = null)
    {
        box = new ComboBox
        {
            AccessibleName = name ?? text.Replace("&", ""),
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = SystemInformation.HighContrast ? FlatStyle.Standard : FlatStyle.Flat,
            Width = width,
            MaxDropDownItems = 14,
            Margin = new Padding(0, 0, 0, 16),
        };
        Theme.StyleInput(box);
        box.Items.AddRange(items);
        box.SelectedIndex = selected;
        var label = new Label { Text = text, AccessibleName = box.AccessibleName, AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
        TableLayoutPanel pair = Stack(label, box);
        pair.Dock = DockStyle.None;
        pair.AutoSize = true;
        pair.Margin = Padding.Empty;
        return pair;
    }

    /// <summary>
    /// Pencerede duran açıklama. Seçilip kopyalanabilir ama Tab ile üzerine gelinmez. Çok satırlı kutu olduğu için NVDA
    /// onu pencere açılırken kendiliğinden okumaz; okunması SayOnOpen'ın işidir, böylece iki kez duyulmaz.
    /// </summary>
    protected TextBox Message(string text) => new()
    {
        Text = text.Replace("\n", "\r\n"),
        AccessibleName = "Açıklama",
        ReadOnly = true,
        Multiline = true,
        TabStop = false,
        BorderStyle = BorderStyle.None,
        BackColor = Theme.Back,
        ForeColor = Theme.Text,
        Dock = DockStyle.Fill,
        Margin = Padding.Empty,
    };

    /// <summary>
    /// Metni pencere açılırken odaklanan denetimin adına ekler. Ekran okuyucu odağın adını her ayarda okur; pencere
    /// metnini okuması ise ayara bağlıdır. Odak başka yere geçince ad eski haline döner.
    /// </summary>
    protected static void SayOnOpen(Control first, string text)
    {
        string? own = first.AccessibleName;
        text = OneLine(text);
        if (!".!?".Contains(text[^1])) text += ".";
        first.AccessibleName = text + " " + (own ?? first.Text.Replace("&", ""));
        first.Leave += (_, _) => first.AccessibleName = own;
    }

    /// <summary>Satır sonları sesli okumada duraklama olsun: cümle bitmişse boşluk, bitmemişse virgül.</summary>
    internal static string OneLine(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text.Trim(), @"([.,:;!?])?\s*\n\s*", m => m.Groups[1].Success ? m.Groups[1].Value + " " : ", ");

    protected static FlowLayoutPanel ButtonRow(params Button[] buttons)
    {
        var row = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            WrapContents = false,
        };
        row.Controls.AddRange(buttons.Reverse().ToArray<Control>());
        // Görsel sıra sağdan sola dizildiği için Tab sırası elle verilir.
        for (int i = 0; i < buttons.Length; i++) buttons[i].TabIndex = i;
        return row;
    }
}

/// <summary>Aramada bulunanlar.</summary>
internal sealed class ResultList() : VirtualList("Eşleşen parçalar", 0)
{
    private Func<int, string> _name = _ => "";
    private int _count;         // _name ile birlikte değişir; Windows bu arada eski satırları sorabilir
    private bool _filling;

    /// <summary>Enter'ın çalacağı satır. Odak arama kutusundayken rengiyle belli olur; hiç sonuç yoksa -1.</summary>
    public int Chosen { get; private set; } = -1;

    public void Show(Func<int, string> name, int count, int chosen)
    {
        _filling = true;
        (_name, _count) = (name, count);
        // Odak yazı kutusundayken satır seçilmez: ekran okuyucu bunu odak değişimi sanırdı. Seçim, listeye geçilince yapılır.
        SelectedIndices.Clear();
        VirtualListSize = count;
        Chosen = count == 0 ? -1 : Math.Clamp(chosen, 0, count - 1);
        if (count > 0) EnsureVisible(Chosen);
        _filling = false;
        Invalidate();
    }

    protected override (string Name, string State, Color Color) Describe(int index) =>
        index >= _count ? ("", "", Theme.Text) : (_name(index), "", index == Chosen && !Focused ? Theme.Accent : Theme.Text);

    protected override void OnEnter(EventArgs e)
    {
        if (Chosen >= 0) SelectOnly(Chosen);
        base.OnEnter(e);
    }

    protected override void OnSelectedIndexChanged(EventArgs e)
    {
        base.OnSelectedIndexChanged(e);
        if (!_filling && SelectedIndices.Count > 0) Chosen = SelectedIndices[0];
    }
}

/// <summary>
/// J: listede arama. Yazdıkça eşleşenler süzülür. Ok tuşuna basınca odak gerçekten listeye geçer ki
/// ekran okuyucu kayıtları kendi alıştığı biçimde okusun; harf yazınca odak arama kutusuna döner.
/// </summary>
internal sealed class SearchDialog : DialogBase
{
    private readonly Playlist _playlist;
    private readonly Track[] _tracks;       // arama sürerken liste dışarıdan değişirse sıralar kaymasın
    private readonly string?[] _keys;
    private readonly CancellationTokenSource _closed = new();
    private readonly TextBox _query = new() { AccessibleName = "Aranacak ad", Dock = DockStyle.Top };
    private readonly ResultList _results = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, MultiSelect = false };
    private readonly System.Windows.Forms.Timer _announce = new() { Interval = 500 };
    private List<int> _matches = [];

    public SearchDialog(Playlist playlist) : base("Listede ara", new Size(620, 460), true)
    {
        _playlist = playlist;
        _tracks = [.. playlist.Items];
        _keys = new string?[_tracks.Length];
        CancellationToken stop = _closed.Token;
        Task.Run(() => TextSearch.Prepare(_tracks, _keys, stop));
        var label = new Label { Text = "&Ara", AccessibleName = _query.AccessibleName, AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
        Button play = Theme.DialogButton("&Çal", DialogResult.OK), close = Theme.DialogButton("Kapa&t", DialogResult.Cancel);
        Button queue = Theme.DialogButton("&Sıraya al", DialogResult.Yes);
        FlowLayoutPanel buttons = ButtonRow(play, queue, close);
        Theme.StyleInput(_query);
        _query.Margin = new Padding(0, 0, 0, 10);
        _results.Margin = Padding.Empty;
        TableLayoutPanel body = Stack(label, _query, _results);
        Controls.AddRange([body, buttons]);
        body.TabIndex = 0; buttons.TabIndex = 1;
        AcceptButton = play;
        CancelButton = close;

        _query.TextChanged += (_, _) => { Filter(); _announce.Stop(); _announce.Start(); };
        _query.KeyDown += OnQueryKey;
        _results.KeyPress += OnResultsKeyPress;
        _results.DoubleClick += (_, _) => { if (_results.Chosen >= 0) DialogResult = DialogResult.OK; };
        _announce.Tick += (_, _) => { _announce.Stop(); AnnounceCount(); };
        FormClosing += (_, e) =>
        {
            // Eşleşme yokken Enter pencereyi kapatmasın.
            if (DialogResult is DialogResult.OK or DialogResult.Yes && SelectedIndex < 0) { e.Cancel = true; AnnounceCount(); }
        };
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Filter();
    }

    /// <summary>Seçilen kaydın çalma listesindeki yeri; yoksa -1.</summary>
    public int SelectedIndex => _results.Chosen >= 0 ? _playlist.IndexOf(_tracks[_matches[_results.Chosen]]) : -1;

    private void Filter()
    {
        List<int> found = TextSearch.Find(_tracks, _query.Text, _keys);
        _matches = found;
        _results.Show(i => _tracks[found[i]].Name, found.Count, _query.TextLength == 0 ? _playlist.CurrentIndex : 0);
    }

    private void AnnounceCount() => Announcer.Say(this, _matches.Count == 0
        ? "Eşleşen parça yok"
        : $"{_matches.Count} parça. {_tracks[_matches[_results.Chosen]].Name}", true);

    private void OnQueryKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode is not (Keys.Down or Keys.Up or Keys.PageDown or Keys.PageUp) || _matches.Count == 0) return;
        _announce.Stop();
        _results.Focus();
        e.Handled = true;
    }

    private void OnResultsKeyPress(object? sender, KeyPressEventArgs e)
    {
        bool erase = e.KeyChar == '\b';
        if (char.IsControl(e.KeyChar) && !erase) return;
        e.Handled = true;
        _query.Focus();
        string text = _query.Text;
        _query.Text = erase ? text[..Math.Max(0, text.Length - 1)] : text + e.KeyChar;
        _query.SelectionStart = _query.TextLength;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _closed.Cancel(); _announce.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>Ctrl+J: zamana atlama. Kutuda bulunulan zaman seçili durur; yazmaya başlayınca yerini yenisi alır.</summary>
internal sealed class TimeDialog : DialogBase
{
    private readonly TextBox _time = new() { Dock = DockStyle.Top };
    private readonly TimeSpan _duration;

    public TimeDialog(TimeSpan position, TimeSpan duration) : base("Zamana atla", new Size(440, 170), false)
    {
        _duration = duration;
        // Ekran okuyucu toplam süreyi, ardından kutuda yazan zamanı söyler; nasıl yazılacağı kılavuzdadır.
        _time.AccessibleName = $"Toplam süre {TimeText.Spoken(duration)}";
        var total = new Label
        {
            Text = $"Toplam süre {TimeText.Clock(duration)}",
            AutoSize = true,
            ForeColor = Theme.Muted,
            Margin = new Padding(0, 0, 0, 12),
        };
        var label = new Label
        {
            Text = "&Gidilecek zaman (saat:dakika:saniye)",
            AccessibleName = _time.AccessibleName,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 4),
        };
        Button go = Theme.DialogButton("&Atla"), cancel = Theme.DialogButton("Va&zgeç", DialogResult.Cancel);
        FlowLayoutPanel buttons = ButtonRow(go, cancel);
        Theme.StyleInput(_time);
        _time.Margin = Padding.Empty;
        _time.Text = TimeText.Clock(position);
        _time.SelectAll();
        TableLayoutPanel body = Stack(total, label, _time);
        Controls.AddRange([body, buttons]);
        body.TabIndex = 0; buttons.TabIndex = 1;
        go.Click += (_, _) => Accept();
        AcceptButton = go;
        CancelButton = cancel;
    }

    public TimeSpan Result { get; private set; }

    private void Accept()
    {
        string? problem = null;
        if (!TimeText.TryParse(_time.Text, out TimeSpan time))
            problem = "Zaman anlaşılamadı. Örneğin 1:20:30, 20:30 ya da 45 yazabilirsiniz.";
        else if (time >= _duration)
            problem = $"Bu parça o kadar uzun değil. Süresi {TimeText.Spoken(_duration)}.";

        if (problem is null)
        {
            Result = time;
            DialogResult = DialogResult.OK;
            return;
        }
        MessageDialog.Warn(this, problem, "Zamana atla");
        _time.Focus();
        _time.SelectAll();
    }
}

/// <summary>Ok tuşlarıyla satır satır okunabilen salt okunur kısa metin: parça bilgileri ve Dinlet hakkında. Uzun metinler: <see cref="PageDialog"/>.</summary>
internal sealed class TextDialog : DialogBase
{
    public TextDialog(string title, string text) : base(title, new Size(680, 500), true)
    {
        var box = new TextBox
        {
            AccessibleName = title,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            Text = text.ReplaceLineEndings("\r\n"),
        };
        Theme.StyleInput(box);
        Theme.DarkScrollBars(box);
        Button close = Theme.DialogButton("Kapa&t", DialogResult.Cancel);
        FlowLayoutPanel buttons = ButtonRow(close);
        Controls.AddRange([box, buttons]);
        box.TabIndex = 0; buttons.TabIndex = 1;
        CancelButton = close;
        Shown += (_, _) => { box.Select(0, 0); box.Focus(); };
    }
}
