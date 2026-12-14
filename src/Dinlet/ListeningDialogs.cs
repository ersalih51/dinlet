using Dinlet.Core;

namespace Dinlet;

/// <summary>Tek satırlık bir bilgi soran pencere: yer imi adı, dakika, bağlantı adresi.</summary>
internal class InputDialog : DialogBase
{
    protected readonly TextBox Input = new() { Dock = DockStyle.Top, Margin = Padding.Empty };
    private readonly Func<string, string?> _validate;

    /// <param name="label">Kutunun yazısı ve ekran okuyucudaki adı.</param>
    /// <param name="info">Pencere açılınca okunacak ek bilgi; boş olabilir.</param>
    /// <param name="validate">Giriş hatalıysa söylenecek metni, doğruysa null döndürür.</param>
    /// <param name="extra">Tamam ile Vazgeç arasına konacak ek düğmeler.</param>
    public InputDialog(string title, string label, string value, string accept, Func<string, string?> validate,
        string? info = null, params Button[] extra) : base(title, new Size(480, info is null ? 140 : 170), false)
    {
        _validate = validate;
        Input.AccessibleName = label.Replace("&", "");
        Theme.StyleInput(Input);
        Input.Text = value;
        Input.SelectAll();
        var caption = new Label { Text = label, AccessibleName = Input.AccessibleName, AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
        TableLayoutPanel body;
        if (info is null) body = Stack(caption, Input);
        else
        {
            TextBox note = Message(info);
            note.Dock = DockStyle.Top;
            note.Height = 22;
            note.ForeColor = Theme.Muted;
            note.Margin = new Padding(0, 0, 0, 10);
            body = Stack(note, caption, Input);
            SayOnOpen(Input, info);
        }
        Button ok = Theme.DialogButton(accept), cancel = Theme.DialogButton("Va&zgeç", DialogResult.Cancel);
        ok.Click += (_, _) => Accept(DialogResult.OK);
        FlowLayoutPanel buttons = ButtonRow([ok, .. extra, cancel]);
        Controls.AddRange([body, buttons]);
        body.TabIndex = 0; buttons.TabIndex = 1;
        AcceptButton = ok;
        CancelButton = cancel;
    }

    public string Value => Input.Text.Trim();

    protected void Accept(DialogResult result)
    {
        if (_validate(Value) is not { } problem) { DialogResult = result; return; }
        MessageDialog.Warn(this, problem, Text);
        Input.Focus();
        Input.SelectAll();
    }
}

/// <summary>
/// Ctrl+L: internet bağlantısı. "Çal" eski listenin yerine geçer, "Listeye ekle" sona ekler.
/// Altta son açılan bağlantılar durur; seçilenin adresi kutuya yazılır, böylece iki düğme de onunla çalışır.
/// </summary>
internal sealed class LinkDialog : InputDialog
{
    private readonly ListBox _recent = new()
    {
        AccessibleName = "Son bağlantılar",
        Dock = DockStyle.Fill,
        IntegralHeight = false,
        BorderStyle = BorderStyle.FixedSingle,
        Margin = Padding.Empty,
    };
    private readonly Button _forget = Theme.DialogButton("Bağlantı&yı sil");
    private readonly Button _pin = Theme.DialogButton("Sabi&tle");
    private readonly List<RecentLink> _links = [];

    private LinkDialog(string suggestion, Button add) : base("Bağlantı aç", "&Bağlantı adresi", suggestion, "&Çal",
        text => text.Length == 0 ? "Bir bağlantı adresi yazın ya da yapıştırın." : null, null, add) =>
        add.Click += (_, _) => Accept(DialogResult.Yes);

    /// <param name="links">Son bağlantılar; Delete ile silinen buradan da çıkar.</param>
    public LinkDialog(List<RecentLink> links) : this(FromClipboard(), Theme.DialogButton("&Listeye ekle"))
    {
        _links = links;
        if (links.Count == 0) return;
        ClientSize = new Size(560, 420);
        Theme.StyleInput(_recent);
        Theme.DarkScrollBars(_recent);
        var caption = new Label { Text = "&Son bağlantılar", AccessibleName = _recent.AccessibleName, AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
        _recent.Margin = new Padding(0, 0, 0, 10);
        _forget.Click += (_, _) => Forget();
        _pin.Click += (_, _) => TogglePin();
        _forget.Visible = _pin.Visible = false; // bir bağlantı seçilince görünür
        _forget.Margin = new Padding(0, 0, 8, 0);
        _pin.Margin = Padding.Empty;
        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        actions.Controls.AddRange([_forget, _pin]);
        TableLayoutPanel lower = Stack(caption, _recent, actions);
        lower.Dock = DockStyle.Bottom;
        lower.Height = 276;
        lower.Padding = new Padding(0, 0, 0, 16);
        Controls.Add(lower);
        Controls.SetChildIndex(lower, 1);
        lower.TabIndex = 1;
        Controls[2].TabIndex = 2;

        Fill(-1);
        _recent.SelectedIndexChanged += (_, _) =>
        {
            if (_recent.SelectedIndex < 0) return;
            Input.Text = _links[_recent.SelectedIndex].Address;
            _forget.Visible = _pin.Visible = true;
            _pin.Text = _links[_recent.SelectedIndex].Pinned ? "Sabi&tlemeyi kaldır" : "Sabi&tle";
        };
        _recent.Enter += (_, _) => { if (_recent.SelectedIndex < 0 && _links.Count > 0) _recent.SelectedIndex = 0; };
        _recent.DoubleClick += (_, _) => { if (_recent.SelectedIndex >= 0) Accept(DialogResult.OK); };
        _recent.KeyDown += (_, e) => { if (e.KeyData == Keys.Delete) { Forget(); e.Handled = true; } };
        // Tek satırlık kutuda aşağı ok bir işe yaramaz; aramadaki gibi listeye geçirir.
        Input.KeyDown += (_, e) => { if (e.KeyData == Keys.Down && _links.Count > 0) { _recent.Focus(); e.Handled = true; } };
    }

    private void Fill(int select)
    {
        _recent.Items.Clear();
        _recent.Items.AddRange(_links.Select(l => (object)Describe(l)).ToArray());
        _recent.SelectedIndex = select;
    }

    /// <summary>Yalnızca ad; adres zaten yazı alanında görünür. Aynı adı taşıyan başka bağlantı varsa karışmasın diye site de yazılır.</summary>
    private string Describe(RecentLink link)
    {
        string name = NameOf(link);
        return _links.Count(l => NameOf(l) == name) == 1 || !Uri.TryCreate(link.Address, UriKind.Absolute, out Uri? uri) ? name : $"{name}, {uri.Host}";
        static string NameOf(RecentLink l) => string.IsNullOrWhiteSpace(l.Name) ? Links.NameOf(l.Address) : l.Name;
    }

    private void TogglePin()
    {
        int index = _recent.SelectedIndex;
        if (index < 0) return;
        int place = Settings.TogglePin(_links, index);
        Fill(place);
        _recent.Focus();
        Announcer.Say(this, _links[place].Pinned ? "Sabitlendi" : "Sabitleme kaldırıldı", false);
    }

    private void Forget()
    {
        int index = _recent.SelectedIndex;
        if (index < 0) return;
        string name = Describe(_links[index]);
        _links.RemoveAt(index);
        Fill(Math.Min(index, _links.Count - 1));
        if (_links.Count > 0) { _recent.Focus(); Announcer.Say(this, $"Silindi: {name}", false); return; }
        Input.Clear();
        Input.Focus();
        _forget.Visible = _pin.Visible = _recent.TabStop = false; // boş listede yapacak bir şey yok
        Announcer.Say(this, "Silindi. Son bağlantı kalmadı", false);
    }

    public bool AddToList => DialogResult == DialogResult.Yes;

    /// <summary>Panoda bir bağlantı varsa kutuya hazır yazılır. Pano başka hiçbir yere gönderilmez.</summary>
    private static string FromClipboard()
    {
        try
        {
            string text = Clipboard.GetText().Trim();
            return text.Length < 2000 && Links.IsLink(text) && !text.Any(char.IsWhiteSpace) ? text : "";
        }
        catch (System.Runtime.InteropServices.ExternalException) { return ""; }
    }
}

/// <summary>U: uyku zamanlayıcısı için özel süre.</summary>
internal sealed class SleepDialog : InputDialog
{
    private SleepDialog(int minutes, string? info, Button[] extra) : base("Uyku zamanlayıcısı", "&Kaç dakika sonra durulsun",
        minutes.ToString(), "&Başlat", text => TryParse(text, out _) ? null : "1 ile 1440 arasında bir sayı yazın.", info, extra)
    {
        foreach (Button button in extra) button.Click += (_, _) => DialogResult = DialogResult.Abort;
    }

    public SleepDialog(int minutes, TimeSpan? left) : this(minutes,
        left is { } t ? $"Zamanlayıcı açık, {TimeText.Spoken(t)} kaldı" : null,
        left is null ? [] : [Theme.DialogButton("Zamanlayıcıyı ka&pat")]) { }

    public int Minutes => TryParse(Value, out int minutes) ? minutes : 0;
    public bool TurnOff => DialogResult == DialogResult.Abort;

    private static bool TryParse(string text, out int minutes) => int.TryParse(text, out minutes) && minutes is >= 1 and <= 1440;
}

/// <summary>Ctrl+Y: yer imleri. Enter seçili yere gider, F2 adını değiştirir, Delete siler.</summary>
internal sealed class BookmarksDialog : DialogBase
{
    private readonly Bookmarks _bookmarks;
    private readonly Action _changed;
    private readonly string? _path;
    private readonly ListBox _list = new()
    {
        AccessibleName = "Yer imleri",
        Dock = DockStyle.Fill,
        IntegralHeight = false,
        BorderStyle = BorderStyle.FixedSingle,
        Margin = new Padding(0, 0, 0, 10),
    };
    private readonly CheckBox _all = new() { Text = "&Bütün parçaların yer imlerini göster", AutoSize = true };
    private List<Bookmark> _shown = [];

    /// <param name="path">Geçerli kaydın yolu; yer imi varsa önce yalnızca onunkiler gösterilir.</param>
    /// <param name="position">Çalan yerin hemen önündeki yer imi seçili gelir.</param>
    public BookmarksDialog(Bookmarks bookmarks, string? path, TimeSpan position, Action changed)
        : base("Yer imleri", new Size(620, 420), true)
    {
        _bookmarks = bookmarks;
        _changed = changed;
        _path = path;
        Theme.StyleInput(_list);
        Theme.DarkScrollBars(_list);
        bool own = path is not null && bookmarks.Of(path).Any();
        _all.Checked = !own;
        Button go = Theme.DialogButton("&Git", DialogResult.OK), rename = Theme.DialogButton("&Yeniden adlandır..."),
            delete = Theme.DialogButton("&Sil"), close = Theme.DialogButton("Kapa&t", DialogResult.Cancel);
        rename.Click += (_, _) => Rename();
        delete.Click += (_, _) => Delete();
        TableLayoutPanel body = own ? Stack(_list, _all) : Stack(_list);
        FlowLayoutPanel buttons = ButtonRow(go, rename, delete, close);
        Controls.AddRange([body, buttons]);
        body.TabIndex = 0; buttons.TabIndex = 1;
        AcceptButton = go;
        CancelButton = close;

        _all.CheckedChanged += (_, _) => Fill(Selected);
        _list.DoubleClick += (_, _) => { if (Selected is not null) DialogResult = DialogResult.OK; };
        _list.KeyDown += (_, e) =>
        {
            if (e.KeyData == Keys.F2) Rename();
            else if (e.KeyData == Keys.Delete) Delete();
            else return;
            e.Handled = true;
        };
        FormClosing += (_, e) => { if (DialogResult == DialogResult.OK && Selected is null) e.Cancel = true; };
        Fill(own ? bookmarks.Of(path!).LastOrDefault(b => b.Time <= position) : null);
        ActiveControl = _list;
    }

    public Bookmark? Selected => _list.SelectedIndex >= 0 ? _shown[_list.SelectedIndex] : null;

    private void Fill(Bookmark? select)
    {
        _shown = (_all.Checked ? _bookmarks.Items : _bookmarks.Of(_path!)).ToList();
        _list.BeginUpdate();
        _list.Items.Clear();
        _list.Items.AddRange(_shown.Select(b => (object)(_all.Checked
            ? $"{b.Track}: {b.Name}, {TimeText.Clock(b.Time)}" : $"{b.Name}, {TimeText.Clock(b.Time)}")).ToArray());
        if (_shown.Count > 0) _list.SelectedIndex = Math.Max(0, select is null ? 0 : _shown.IndexOf(select));
        _list.EndUpdate();
    }

    private void Rename()
    {
        if (Selected is not { } bookmark) return;
        using var dialog = new InputDialog("Yer imini yeniden adlandır", "Yer iminin &adı", bookmark.Name, "Ta&mam",
            text => text.Length == 0 ? "Yer imine bir ad yazın." : null);
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            Fill(_bookmarks.Rename(bookmark, dialog.Value));
            _changed();
        }
        _list.Focus();
    }

    private void Delete()
    {
        if (Selected is not { } bookmark) return;
        int index = _list.SelectedIndex;
        _bookmarks.Remove(bookmark);
        _changed();
        Fill(index + 1 < _shown.Count ? _shown[index + 1] : index > 0 ? _shown[index - 1] : null);
        _list.Focus();
        Announcer.Say(this, _shown.Count == 0 ? "Silindi. Yer imi kalmadı" : $"Silindi: {bookmark.Name}", false);
    }
}

/// <summary>H: son açılan klasörler ve listeler. Enter kaldığı parçadan açar, Delete listeden çıkarır.</summary>
internal sealed class RecentDialog : DialogBase
{
    private readonly List<RecentPlace> _places;
    private readonly ListBox _list = new()
    {
        AccessibleName = "Son açılanlar",
        Dock = DockStyle.Fill,
        IntegralHeight = false,
        HorizontalScrollbar = true,
        BorderStyle = BorderStyle.FixedSingle,
        Margin = new Padding(0, 0, 0, 10),
    };
    private readonly Button _pin = Theme.DialogButton("Sabi&tle");

    /// <param name="places">Son açılanlar; sabitlenen ve silinen burada da değişir.</param>
    public RecentDialog(List<RecentPlace> places) : base("Son açılanlar", new Size(620, 420), true)
    {
        _places = places;
        Theme.StyleInput(_list);
        Theme.DarkScrollBars(_list);
        Button open = Theme.DialogButton("&Aç", DialogResult.OK), remove = Theme.DialogButton("&Listeden çıkar"),
            cancel = Theme.DialogButton("Va&zgeç", DialogResult.Cancel);
        _pin.Click += (_, _) => TogglePin();
        remove.Click += (_, _) => Remove();
        TableLayoutPanel body = Stack(_list);
        FlowLayoutPanel buttons = ButtonRow(open, _pin, remove, cancel);
        Controls.AddRange([body, buttons]);
        body.TabIndex = 0; buttons.TabIndex = 1;
        AcceptButton = open;
        CancelButton = cancel;

        _list.SelectedIndexChanged += (_, _) => _pin.Text = Selected?.Pinned == true ? "Sabi&tlemeyi kaldır" : "Sabi&tle";
        _list.DoubleClick += (_, _) => { if (Selected is not null) DialogResult = DialogResult.OK; };
        _list.KeyDown += (_, e) => { if (e.KeyData == Keys.Delete) { Remove(); e.Handled = true; } };
        Fill(0);
        ActiveControl = _list;
    }

    public RecentPlace? Selected => _list.SelectedIndex >= 0 ? _places[_list.SelectedIndex] : null;

    private void Fill(int select)
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        _list.Items.AddRange(_places.Select(p => (object)Describe(p)).ToArray());
        _list.SelectedIndex = Math.Min(select, _places.Count - 1);
        _list.EndUpdate();
    }

    /// <summary>"Nutuk, son parça Bölüm 12". Aynı adı taşıyan başka bir yer varsa karışmasın diye bulunduğu klasör de yazılır.</summary>
    private string Describe(RecentPlace place)
    {
        string text = NameOf(place);
        if (_places.Count(p => NameOf(p).Equals(text, StringComparison.CurrentCultureIgnoreCase)) > 1
            && Path.GetDirectoryName(place.Path) is { } parent) text += ", " + parent;
        if (place.IsList) text += ", liste";
        if (place.Track is { } track && !Links.IsLink(track)) text += ", son parça " + new Track(track).PlainName;
        return text;

        static string NameOf(RecentPlace p)
        {
            string name = p.IsList ? Path.GetFileNameWithoutExtension(p.Path) : Path.GetFileName(p.Path);
            return name.Length > 0 ? name : p.Path; // sürücünün kendisi: D:\
        }
    }

    private void TogglePin()
    {
        if (_list.SelectedIndex < 0) return;
        int place = Settings.TogglePin(_places, _list.SelectedIndex);
        Fill(place);
        _list.Focus();
        Announcer.Say(this, _places[place].Pinned ? "Sabitlendi" : "Sabitleme kaldırıldı", false);
    }

    private void Remove()
    {
        int index = _list.SelectedIndex;
        if (index < 0) return;
        string name = Describe(_places[index]);
        _places.RemoveAt(index);
        Fill(index);
        _list.Focus();
        Announcer.Say(this, _places.Count == 0 ? "Çıkarıldı. Son açılan kalmadı" : $"Çıkarıldı: {name}", false);
    }
}

/// <summary>Bir internet sayfasında bulunan yayınlardan ya da ses dosyalarından hangisinin açılacağını sorar.</summary>
internal sealed class StreamsDialog : DialogBase
{
    private readonly IReadOnlyList<Track> _streams;
    private readonly ListBox _list = new()
    {
        Dock = DockStyle.Fill,
        IntegralHeight = false,
        BorderStyle = BorderStyle.FixedSingle,
        Margin = new Padding(0, 0, 0, 10),
    };

    /// <param name="add">Yayın listeye eklenecek; düğmenin yazısı buna göre değişir.</param>
    /// <param name="live">Canlı yayınlar; değilse ses dosyaları.</param>
    public StreamsDialog(IReadOnlyList<Track> streams, bool add, bool live)
        : base(live ? $"Sayfada {streams.Count} yayın bulundu" : $"Sayfada canlı yayın yok, {streams.Count} ses dosyası bulundu", new Size(620, 380), true)
    {
        _list.AccessibleName = live ? "Yayınlar" : "Ses dosyaları";
        _streams = streams;
        Theme.StyleInput(_list);
        Theme.DarkScrollBars(_list);
        _list.Items.AddRange(streams.Select(s => (object)Describe(s)).ToArray());
        _list.SelectedIndex = 0;
        Button accept = Theme.DialogButton(add ? "&Listeye ekle" : "&Çal", DialogResult.OK), cancel = Theme.DialogButton("Va&zgeç", DialogResult.Cancel);
        TableLayoutPanel body = Stack(_list);
        FlowLayoutPanel buttons = ButtonRow(accept, cancel);
        Controls.AddRange([body, buttons]);
        body.TabIndex = 0; buttons.TabIndex = 1;
        AcceptButton = accept;
        CancelButton = cancel;
        _list.DoubleClick += (_, _) => DialogResult = DialogResult.OK;
        ActiveControl = _list;
    }

    public Track Selected => _streams[_list.SelectedIndex];

    /// <summary>Aynı adı taşıyan yayınlar adresleriyle ayrılır; genellikle biri yüksek, biri düşük kalitedir.</summary>
    private string Describe(Track stream) => _streams.Count(s => s.Name == stream.Name) == 1 || !Uri.TryCreate(stream.Path, UriKind.Absolute, out Uri? uri)
        ? stream.Name : $"{stream.Name}, {uri.Authority}{Uri.UnescapeDataString(uri.PathAndQuery)}";
}
