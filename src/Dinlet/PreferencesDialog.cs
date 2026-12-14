using System.Diagnostics;
using Dinlet.Core;
using Dinlet.Core.Audio;

namespace Dinlet;

/// <summary>
/// Ctrl+P: tercihler. NVDA'nın ayarları gibi çalışır: solda oklarla gezilen kategori listesi vardır, Tab seçili
/// kategorinin ayarlarına geçer. Ctrl+Tab nerede olunursa olunsun kategori değiştirir.
/// Değişiklikler Tamam ya da Uygula denince geçerli olur.
/// </summary>
internal sealed class PreferencesDialog : DialogBase
{
    protected override bool AnnounceWhenAccepted => true;

    private readonly ListBox _categories = new()
    {
        AccessibleName = "Kategoriler",
        Dock = DockStyle.Fill,
        IntegralHeight = false,
        BorderStyle = BorderStyle.FixedSingle,
    };
    private readonly Panel _pages = new() { Dock = DockStyle.Fill };
    private readonly List<Action> _save = [];
    private readonly Action<string, bool> _setWindows;

    /// <param name="apply">Ayarlar değişince çağrılır.</param>
    /// <param name="readWindows">Windows'taki durumu okur: "baslangic" ya da "klasik".</param>
    /// <param name="setWindows">Windows kayıtlarını değiştirir: bunlar ya da "menu", "birlikte-ac".</param>
    /// <param name="editShortcuts">Kısayol penceresini açar; doğruysa genel kısayolları.</param>
    /// <param name="backUp">Ayarları ve yer imlerini dosyaya yazar.</param>
    /// <param name="restore">Yedekten geri yükler. Yüklendiyse doğru döner; pencere o zaman kapanır.</param>
    /// <param name="clean">Birikmiş bilgileri temizleme penceresini açar.</param>
    public PreferencesDialog(Settings settings, Action apply, Func<string, bool> readWindows, Action<string, bool> setWindows, Action<bool> editShortcuts,
        Action<Form> backUp, Func<Form, bool> restore, Action<Form> clean)
        : base("Tercihler", new Size(760, 620), true)
    {
        _setWindows = setWindows;
        MinimumSize = new Size(640, 620);

        // İlk seçenek Windows'un varsayılanıdır. Seçili aygıt o an takılı değilse de listede kalır ki ayar sessizce kaybolmasın.
        List<AudioDevices.Device> devices = AudioDevices.List();
        if (settings.OutputDevice is { } chosen && devices.All(d => d.Id != chosen))
            devices.Add(new(chosen, $"{settings.OutputDeviceName ?? "Seçili aygıt"}, şu anda takılı değil"));

        string? recordFolder = settings.RecordFolder;
        Button records = LinkButton("", () => { });
        void ShowRecordFolder() => records.Text = $"Yayın kayıtla&rının klasörü: {Path.GetFileName((recordFolder ?? PlayerController.DefaultRecordFolder).TrimEnd('\\')).Replace("&", "&&")}...";
        ShowRecordFolder();
        records.Click += (_, _) =>
        {
            string now = recordFolder ?? PlayerController.DefaultRecordFolder;
            using var dialog = new FolderBrowserDialog
            {
                Description = "Yayın kayıtlarının klasörü",
                UseDescriptionForTitle = true,
                InitialDirectory = Directory.Exists(now) ? now : Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            recordFolder = dialog.SelectedPath == PlayerController.DefaultRecordFolder ? null : dialog.SelectedPath;
            ShowRecordFolder();
        };
        _save.Add(() => settings.RecordFolder = recordFolder);

        CheckBox WindowsCheck(string text, string what)
        {
            bool now = readWindows(what);
            return Check(text, () => now, v => { ChangeWindows(what, now, v); now = readWindows(what); });
        }

        AddPage("Genel", [
            Check("Parça adlarını dosya &etiketlerinden al", () => settings.UseTags, v => settings.UseTags = v),
            Check("&Windows bağlam menüsünde göster", () => settings.ExplorerMenu, v => ChangeWindows("menu", settings.ExplorerMenu, v)),
            // Windows 10'da yeni menü yoktur; Dinlet'in öğeleri zaten doğrudan görünür.
            .. ClassicMenu.IsSupported ? [WindowsCheck("&Dinlet menülerine doğrudan ulaşmak için klasik bağlam menüsünü kullan", "klasik")] : Array.Empty<Control>(),
            Check("&Birlikte aç listesinde göster", () => settings.OpenWith == true, v => ChangeWindows("birlikte-ac", settings.OpenWith == true, v)),
            WindowsCheck("Windows açılınca Dinlet'i &sistem tepsisinde başlat", "baslangic"),
            Check("Pencere &kapatılınca Dinlet arka planda çalışsın", () => settings.RunInBackground, v => settings.RunInBackground = v),
            Check("Pencereyi &her zaman üstte tut", () => settings.AlwaysOnTop, v => settings.AlwaysOnTop = v),
            Check("Güncellemeleri &otomatik denetle", () => settings.CheckUpdates, v => settings.CheckUpdates = v),
            LinkButton("&Varsayılan ses çalar olarak seç...", () =>
            {
                // Windows, varsayılan uygulamanın yalnızca kendi ayarlarından seçilmesine izin verir.
                if (settings.OpenWith != true) _setWindows("birlikte-ac", true);
                OpenDefaultApps();
            })]);
        AddPage("Oynatma",
            Check("&Dinlet açılınca çalmaya başla", () => settings.PlayOnStart, v => settings.PlayOnStart = v),
            Choice("&Kaldığı yeri hatırla", [-1, 0, 5, 10, 20, 30], m => m switch
            {
                < 0 => "Hiçbir parçada, hep baştan başlasın",
                0 => "Bütün parçalarda",
                _ => $"{m} dakika ve daha uzun parçalarda",
            }, () => settings.RememberMinutes, v => settings.RememberMinutes = v),
            Choice("&Parçalar arası geçiş", [0, 1, 2, 3, 4, 5, 6, 8, 10, 12],
                s => s == 0 ? "Kapalı, parça bitince sıradaki başlar" : $"{s} saniye üst üste",
                () => settings.CrossfadeSeconds, v => settings.CrossfadeSeconds = v),
            Choice("Ses çıkış &aygıtı", [.. Enumerable.Range(0, devices.Count + 1)],
                i => i == 0 ? "Windows'un varsayılan aygıtı" : devices[i - 1].Name,
                () => devices.FindIndex(d => d.Id == settings.OutputDevice) + 1, i =>
                {
                    if (i > 0 && devices[i - 1].Id == settings.OutputDevice) return;
                    (settings.OutputDevice, settings.OutputDeviceName) = i == 0 ? (null, null) : (devices[i - 1].Id, devices[i - 1].Name);
                }),
            Choice("&Ses tuşlarının adımı", [1, 2, 5, 10], p => $"Yüzde {p}", () => settings.VolumeStep, v => settings.VolumeStep = v),
            Check("Dinlet kapanınca &hız ayarını da hatırla", () => settings.KeepSpeed, v => settings.KeepSpeed = v),
            records);
        AddPage("Erişilebilirlik",
            Check("Par&ça değiştirince adını söyle", () => settings.AnnounceTrack, v => settings.AnnounceTrack = v),
            Check("Çalma listesinde dolaşırken sıra &numarasını da söyle", () => settings.AnnounceNumber, v => settings.AnnounceNumber = v),
            Check("&Sıradaki parçaya kendiliğinden geçince adını söyle", () => settings.AnnounceNextTrack, v => settings.AnnounceNextTrack = v),
            Check("Canlı yayın akışında parça değişince adını söy&le", () => settings.AnnounceStreamTitle, v => settings.AnnounceStreamTitle = v),
            Check("Kaldığı &yerden sürerken zamanını söyle", () => settings.AnnounceResume, v => settings.AnnounceResume = v),
            Check("Ses &düzeyi değişince söyle", () => settings.AnnounceVolume, v => settings.AnnounceVolume = v),
            Check("&Tekrar kipi değişince söyle", () => settings.AnnounceRepeat, v => settings.AnnounceRepeat = v),
            Check("Karıştırma açılıp ka&panınca söyle", () => settings.AnnounceShuffle, v => settings.AnnounceShuffle = v),
            Check("Duraklatma, sürdürme &ve durdurmayı söyle", () => settings.AnnouncePause, v => settings.AnnouncePause = v),
            Check("Dinlet arka plana geçince &bildir", () => settings.AnnounceBackground, v => settings.AnnounceBackground = v));

        AddPage("Kısayollar",
            LinkButton("&Kısayolları özelleştir...", () => editShortcuts(false)),
            Check("&Başka bir pencere öndeyken de Dinlet'i kısayollarla yönet", () => settings.GlobalKeys, v => settings.GlobalKeys = v),
            LinkButton("Ge&nel kısayolları özelleştir...", () => editShortcuts(true)),
            Check("Klavyedeki çal, sonraki ve önceki &tuşlarını kullan", () => settings.MediaKeys, v => settings.MediaKeys = v));

        AddPage("Gelişmiş",
            LinkButton("&Yedekle...", () => backUp(this)),
            LinkButton("Yedekten geri yük&le...", () => { if (restore(this)) DialogResult = DialogResult.Cancel; }),
            LinkButton("&Temizle...", () => clean(this)));

        Button ok = Theme.DialogButton("Ta&mam", DialogResult.OK), cancel = Theme.DialogButton("Va&zgeç", DialogResult.Cancel),
            applyNow = Theme.DialogButton("&Uygula");
        void Commit()
        {
            foreach (Action save in _save) save();
            apply();
        }
        ok.Click += (_, _) => Commit();
        applyNow.Click += (_, _) => Commit();
        AcceptButton = ok;
        CancelButton = cancel;

        Theme.StyleInput(_categories);
        var caption = new Label { Text = "Kate&goriler", AccessibleName = _categories.AccessibleName, AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
        TableLayoutPanel left = Stack(caption, _categories);
        left.Dock = DockStyle.Left;
        left.Width = 200;
        FlowLayoutPanel buttons = ButtonRow(ok, cancel, applyNow);
        Controls.AddRange([_pages, left, buttons]);
        left.TabIndex = 0; _pages.TabIndex = 1; buttons.TabIndex = 2;

        _categories.SelectedIndexChanged += (_, _) =>
        {
            for (int i = 0; i < _pages.Controls.Count; i++) _pages.Controls[i].Visible = i == _categories.SelectedIndex;
        };
        _categories.SelectedIndex = 0;
        ActiveControl = _categories;
    }

    private void ChangeWindows(string what, bool now, bool wanted)
    {
        if (now != wanted) _setWindows(what, wanted);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if ((keyData & ~Keys.Shift) == (Keys.Control | Keys.Tab))
        {
            int count = _categories.Items.Count, step = keyData.HasFlag(Keys.Shift) ? count - 1 : 1;
            _categories.SelectedIndex = (_categories.SelectedIndex + step) % count;
            _categories.Focus();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void AddPage(string title, params Control[] rows)
    {
        TableLayoutPanel page = Stack(rows);
        page.AccessibleName = title;
        page.AccessibleRole = AccessibleRole.PropertyPage;
        page.Padding = new Padding(24, 22, 0, 0);
        page.Visible = false;
        _pages.Controls.Add(page);
        _categories.Items.Add(title);
    }

    private CheckBox Check(string text, Func<bool> read, Action<bool> write)
    {
        var box = new CheckBox { Text = text, Checked = read(), AutoSize = true, Margin = new Padding(0, 0, 0, 12) };
        _save.Add(() => write(box.Checked));
        return box;
    }

    /// <summary>Açıklamasıyla birlikte bir açılır liste.</summary>
    private Control Choice(string text, int[] values, Func<int, string> describe, Func<int> read, Action<int> write)
    {
        int current = read();
        // Ayar dosyasında elle yazılmış bir değer varsa listede o da görünsün.
        int[] all = values.Contains(current) ? values : [.. values.Append(current).Order()];
        Control pair = LabeledList(text, [.. all.Select(describe)], Array.IndexOf(all, current), 300, out ComboBox box);
        _save.Add(() => write(all[box.SelectedIndex]));
        return pair;
    }

    private static Button LinkButton(string text, Action run)
    {
        Button button = Theme.DialogButton(text);
        button.Margin = new Padding(0, 4, 0, 18);
        button.Click += (_, _) => run();
        return button;
    }

    private void OpenDefaultApps()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=Dinlet") { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { Announcer.Say(this, "Windows ayarları açılamadı", true); }
    }
}
