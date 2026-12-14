using System.Diagnostics;
using Dinlet.Core;
using Dinlet.Core.Audio;

namespace Dinlet;

/// <summary>
/// Ana pencere. Klavye odağı iki yerden birindedir: oynatıcı (oklar sesi ayarlar) ya da çalma listesi (oklar listede gezer).
/// Tab tuşu bilerek işlevsizdir; her şey menüden, kısayollardan ve bağlam menüsünden yapılır.
/// </summary>
internal sealed partial class MainForm : Form
{
    private readonly PlayerController _player;
    private readonly PlayerView _view;
    private readonly PlaylistView _list;
    private readonly MenuStrip _menu = new() { AccessibleName = "Menü", TabStop = false };
    private readonly ContextMenuStrip _context = new();
    private readonly InstanceChannel _channel;
    private readonly System.Windows.Forms.Timer _clock = new() { Interval = 250 };
    private readonly System.Windows.Forms.Timer _saveSoon = new() { Interval = 2000 };
    private readonly System.Windows.Forms.Timer _addedNotice = new() { Interval = 900 };
    private readonly System.Windows.Forms.Timer _openSoon = new() { Interval = 200 };
    private readonly List<string> _toOpen = [];
    private readonly string _dataFolder;
    private WindowsIntegration? _windows;
    private Toast? _toast;
    private CancellationTokenSource? _linkRequest;
    private bool _menuOpen;
    private int _openNumber;
    private readonly AltKey _altKey;
    private PlayState _shownState;

    public MainForm(Storage storage, Request request)
    {
        _player = new PlayerController(storage, Post);
        _dataFolder = storage.Folder;
        Theme.Apply(this);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(820, 560);
        MinimumSize = new Size(620, 400);
        StartPosition = FormStartPosition.CenterScreen;
        AllowDrop = true;
        TopMost = _player.Settings.AlwaysOnTop;

        _view = new PlayerView(_player) { Dock = DockStyle.Top, Height = 206, ContextMenuStrip = _context };
        _list = new PlaylistView(_player) { Dock = DockStyle.Fill, ContextMenuStrip = _context };
        BuildCommands();
        BuildMenus();
        PrepareScreenReader();
        _altKey = new AltKey(this, _menu, () => _menuOpen);
        Application.AddMessageFilter(_altKey);
        Controls.AddRange([_list, _view, _menu]);
        MainMenuStrip = _menu;

        _player.Say += (text, interrupt) => Announcer.Say(ActiveForm ?? this, text, interrupt);
        _player.TrackChanged += () =>
        {
            // Kullanıcı listede geziniyorsa altından seçimi kaydırma.
            if (!_list.Focused) _player.SelectedIndex = _player.Playlist.CurrentIndex;
            _list.Sync(keep: true);
        };
        _player.Updated += RefreshView;
        _player.Playlist.Changed += () => { _list.Sync(); _saveSoon.Stop(); _saveSoon.Start(); };
        _list.DoubleClick += (_, _) => _player.PlaySelected();
        _clock.Tick += (_, _) =>
        {
            _player.Tick();
            if (_player.State != _shownState) RefreshView();
            else if (_player.State == PlayState.Playing && WindowState != FormWindowState.Minimized) _view.Invalidate();
        };
        _saveSoon.Tick += (_, _) => { _saveSoon.Stop(); _player.SaveInBackground(); };
        _openSoon.Tick += (_, _) =>
        {
            _openSoon.Stop();
            string[] paths = [.. _toOpen];
            _toOpen.Clear();
            LoadFiles(paths, _player.OpenFromWindows, notePlaces: true);
        };
        _addedNotice.Tick += (_, _) =>
        {
            _addedNotice.Stop();
            (_toast ??= new Toast()).Show(Program.AddedText(1, _player.Playlist.Count));
        };
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnPreferenceChanged;

        _list.Sync();
        RefreshView();
        ActiveControl = _view;
        _ = Handle; // başka iş parçacıklarından gelen istekler pencere görünmeden de kabul edilsin
        _player.StartTags();
        _channel = new InstanceChannel(storage.InstanceKey, r => Post(() => HandleRequest(r, true)));
        Shown += (_, _) =>
        {
            _view.Focus();
            StartRunning();
            if (request.Verb == Verb.Play) HandleRequest(request, false);
            else
            {
                AskExplorerMenuOnce();
                // Windows ile sessizce başladıysa kullanıcı Dinlet'i ilk şimdi açıyor; dosya açmak için gelmediyse çalabilir.
                if (_toOpen.Count == 0) _player.PlayOnStart();
            }
            KeepWindowsCurrent();
        };
    }

    private bool _running;

    /// <summary>Pencere gösterilmese de gereken işler.</summary>
    private void StartRunning()
    {
        if (_running) return;
        _running = true;
        _clock.Start();
        ApplyGlobalKeys(tell: false);
    }

    internal PlayerController Player => _player;

    /// <summary>Başka iş parçacıklarından gelen işleri pencereye aktarır; pencere kapanırken gelenler yok sayılır.</summary>
    private void Post(Action action)
    {
        try { if (IsHandleCreated && !IsDisposed) BeginInvoke(action); }
        catch (InvalidOperationException) { }
    }

    private void RefreshView()
    {
        _shownState = _player.State;
        string? name = _player.Playlist.Current is null ? null : _player.NameAt(_player.Playlist.CurrentIndex);
        Text = name is null || _shownState == PlayState.Stopped ? "Dinlet"
            : _shownState == PlayState.Paused ? $"{name} (duraklatıldı) - Dinlet" : $"{name} - Dinlet";
        UpdateTrayText();
        _view.Invalidate();
        _list.Invalidate();
    }

    private void OnPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (e.Category is Microsoft.Win32.UserPreferenceCategory.Accessibility or Microsoft.Win32.UserPreferenceCategory.Color)
            Post(() => { BackColor = _list.BackColor = Theme.Back; Invalidate(true); });
    }

    // ---- Klavye ----

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // Menü açıkken harfler ve oklar menüye aittir.
        if (_menuOpen) return base.ProcessCmdKey(ref msg, keyData);

        bool held = (msg.LParam.ToInt64() & 0x40000000) != 0;
        Keys code = keyData & Keys.KeyCode;
        if (_list.Focused)
        {
            if (keyData == Keys.Escape) { FocusList(); return true; }
            if (keyData == (Keys.Control | Keys.A))
            {
                if (!held) Announcer.Say(this, $"{_list.SelectAll()} parça seçildi", true);
                return true;
            }
            if (IsListNavigation(keyData)) return base.ProcessCmdKey(ref msg, keyData);
        }
        if (code == Keys.Tab && !keyData.HasFlag(Keys.Alt)) return true;

        if (_shortcuts.TryGetValue(keyData, out Command? command))
        {
            if (!held || command.Repeats) command.Run();
            return true;
        }
        // Atanmamış harf ve rakamlar listede rastgele bir yere atlatmasın.
        if (keyData is >= Keys.A and <= Keys.Z or >= Keys.D0 and <= Keys.D9) return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private static bool IsListNavigation(Keys keyData) => (keyData & Keys.KeyCode) switch
    {
        Keys.Up or Keys.Down => (keyData & (Keys.Alt | Keys.Control)) == 0,     // Ctrl ile oklar her yerde hızı değiştirir
        Keys.Home or Keys.End => !keyData.HasFlag(Keys.Alt),
        Keys.PageUp or Keys.PageDown => (keyData & (Keys.Alt | Keys.Control)) == 0,
        Keys.Space => keyData == (Keys.Control | Keys.Space), // seçime ekle; yalın boşluk her yerde çalar ya da duraklatır
        _ => false,
    };

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == GlobalHotKeys.Message) { OnGlobalKey(m.WParam.ToInt32()); return; }
        base.WndProc(ref m);
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        Program.LeaveFolder(); // dosya seçme pencereleri gezilen klasörü meşgul bırakır
        if (!_list.Focused && !_view.Focused) _view.Focus(); // odak hiçbir zaman boşta kalmasın
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        _altKey.Forget();
    }

    // ---- Dosya ve klasör açma ----

    private static string FileFilter =>
        "Ses dosyaları|" + string.Join(';', AudioFiles.Extensions.Select(e => "*" + e)) + "|Bütün dosyalar|*.*";

    private void ChooseFiles(bool add)
    {
        using var dialog = new OpenFileDialog
        {
            Title = add ? "Listeye dosya ekle" : "Dosya aç",
            Filter = FileFilter,
            Multiselect = true,
            InitialDirectory = StartFolder(),
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) { AnnounceReturnFromDialog(); return; }
        _player.Settings.LastFolder = Path.GetDirectoryName(dialog.FileName);
        LoadFiles(dialog.FileNames, add ? _player.Add : _player.Open, replaces: !add);
    }

    /// <summary>A: henüz ses seçilmemişse önce seçtirir.</summary>
    private void ToggleAmbience()
    {
        if (!_player.AmbienceOn && _player.AmbienceName is null) ChooseAmbience(); else _player.ToggleAmbience();
    }

    private void ChooseAmbience()
    {
        string? now = _player.Settings.AmbienceFile;
        using var dialog = new OpenFileDialog
        {
            Title = "Arka plan sesi seç",
            Filter = FileFilter,
            InitialDirectory = Path.GetDirectoryName(now) is { } folder && Directory.Exists(folder) ? folder : StartFolder(),
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) { AnnounceReturnFromDialog(); return; }
        _player.ChooseAmbience(dialog.FileName);
    }

    private void ChooseFolder(bool add)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = add ? "Listeye klasör ekle" : "Klasör aç",
            UseDescriptionForTitle = true,
            InitialDirectory = StartFolder(),
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) { AnnounceReturnFromDialog(); return; }
        _player.Settings.LastFolder = dialog.SelectedPath;
        LoadFiles([dialog.SelectedPath], add ? _player.Add : _player.Open, replaces: !add);
    }

    private string StartFolder() => _player.Settings.LastFolder is { } last && Directory.Exists(last)
        ? last
        : Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);

    /// <summary>Klasörler arka planda taranır; büyük arşivlerde pencere donmaz.</summary>
    /// <param name="replaces">Listenin yerine geçecek. Bu sırada başka bir şey açılırsa yavaş kalan ilki sonradan gelip onu ezmesin.</param>
    /// <param name="notePlaces">Açılan klasörler son açılanlara yazılsın; listenin yerine geçenlerde kendiliğinden yazılır.</param>
    private async void LoadFiles(IReadOnlyList<string> paths, Action<IReadOnlyList<string>> then, bool replaces = false, bool notePlaces = false)
    {
        int number = replaces ? ++_openNumber : 0;
        try
        {
            (List<string> files, string[] folders) = await InBackground(() => (AudioFiles.Expand(paths), FoldersIn(paths)), "Dosyalar taranıyor");
            if (IsDisposed || replaces && number != _openNumber) return;
            then(files);
            if ((replaces || notePlaces) && files.Count > 0) _player.NotePlaces(folders);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Announcer.Say(this, "Klasör okunamadı", true);
        }
    }

    private static string[] FoldersIn(IEnumerable<string> paths) =>
        [.. paths.Where(Directory.Exists).Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)))];

    /// <summary>H: son açılan klasörler ve listeler. Seçilen, kaldığı parçadan çalmaya başlar.</summary>
    private void ShowRecent()
    {
        if (_player.Settings.RecentPlaces.Count == 0) { Announcer.Say(this, "Henüz klasör ya da liste açılmadı", true); return; }
        _player.RememberPlaces();
        using var dialog = new RecentDialog(_player.Settings.RecentPlaces);
        if (dialog.ShowDialog(this) == DialogResult.OK && dialog.Selected is { } place) OpenPlace(place);
    }

    private async void OpenPlace(RecentPlace place)
    {
        int number = ++_openNumber;
        try
        {
            (bool found, List<string>? files) = await InBackground(() => Directory.Exists(place.Path)
                ? (true, AudioFiles.Expand([place.Path])) : (File.Exists(place.Path), (List<string>?)null), "Açılıyor");
            if (IsDisposed || number != _openNumber) return;
            if (!found)
            {
                MessageBox.Show(this, $"Bu {(place.IsList ? "liste" : "klasör")} bulunamadı: {place.Path}\n\n"
                    + "Takılı olmayan bir diskteyse önce diski takın. Artık yoksa son açılanlardan çıkarabilirsiniz.",
                    "Son açılanlar", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                AnnounceReturnFromDialog();
            }
            else if (files is null) LoadPlaylistFile(place.Path, place.Track);
            else
            {
                _player.Open(files, place.Track);
                if (files.Count > 0) _player.NotePlaces([place.Path]);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Announcer.Say(this, "Klasör okunamadı", true);
        }
    }

    /// <summary>Uzun işi arka planda yapar; bir buçuk saniyeyi geçerse kullanıcı sessizlikte kalmasın diye ne yaptığını söyler.</summary>
    private async Task<T> InBackground<T>(Func<T> work, string text)
    {
        Task<T> task = Task.Run(work);
        if (await Task.WhenAny(task, Task.Delay(1500)) != task && !IsDisposed) Announcer.Say(this, text, false);
        return await task;
    }

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy;
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        if (e.Data?.GetData(DataFormats.FileDrop) is string[] paths) LoadFiles(paths, _player.Open, replaces: true);
    }

    // ---- Windows menüsünden gelen istekler ----

    private void HandleRequest(Request request, bool fromOtherInstance)
    {
        if (request.Verb == Verb.Add)
        {
            LoadFiles(request.Paths, files =>
            {
                if (files.Count == 0) return;
                _player.Playlist.Add(files);
                _addedNotice.Stop();
                _addedNotice.Start();
            });
            return;
        }
        // Çoklu seçimde dosyalar karışık sırayla, ayrı ayrı gelir. Çok kısa beklenir ki çalma ilk dosyadan başlasın.
        if (request.Verb == Verb.Play) _toOpen.AddRange(request.Paths);
        if (fromOtherInstance) BringToFrontNow();
        if (request.Verb != Verb.Play) return;
        _openSoon.Stop();
        _openSoon.Start();
    }

    private WindowsIntegration Windows => _windows ??= new WindowsIntegration(Environment.ProcessPath!, _dataFolder);

    private void AskExplorerMenuOnce()
    {
        if (_player.Settings.ExplorerMenuAsked) return;
        _player.Settings.ExplorerMenuAsked = true;
        DialogResult answer = MessageBox.Show(this,
            "Dinlet, Windows'ta ses dosyalarının bağlam menüsüne ve \"Birlikte aç\" listesine eklensin mi?\n\n"
            + "Bunu sonra Araçlar menüsündeki Tercihler penceresinden değiştirebilirsiniz.",
            "Dinlet'e hoş geldiniz", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer == DialogResult.Yes && SetWindows("menu", true)) SetWindows("birlikte-ac", true);
        _player.Settings.OpenWith ??= false;
        _player.Save();
    }

    /// <param name="what">
    /// "menu": bağlam menüsü, "birlikte-ac": Birlikte aç listesi ve varsayılan uygulama seçimi, "baslangic": Windows ile
    /// başlama, "klasik": Windows 11'in klasik bağlam menüsü. Son ikisi Windows'tan okunur; başka yerden de değişebilirler.
    /// </param>
    private bool SetWindows(string what, bool install)
    {
        try
        {
            if (what == "menu")
            {
                if (install) Windows.InstallMenu(); else Windows.RemoveMenu();
                _player.Settings.ExplorerMenu = install;
            }
            else if (what == "baslangic") Windows.StartsWithWindows = install;
            else if (what == "klasik")
            {
                Windows.UsesClassicMenu = install;
                _explorerIsStale = true;
            }
            else
            {
                if (install) Windows.InstallOpenWith(); else Windows.RemoveOpenWith();
                _player.Settings.OpenWith = install;
            }
            return true;
        }
        catch (Exception e) when (IsRegistryError(e))
        {
            MessageBox.Show(ActiveForm ?? this, "Windows ayarı değiştirilemedi: " + e.Message, "Dinlet",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }

    private static bool IsRegistryError(Exception e) =>
        e is UnauthorizedAccessException or IOException or System.Security.SecurityException;

    /// <summary>Dinlet.exe taşındıysa ya da yeni sürüm kayıtları değiştirdiyse Windows'taki kayıtları yeniler.</summary>
    private void KeepWindowsCurrent()
    {
        // "Birlikte aç" sonradan eklendi: bağlam menüsünü daha önce kabul etmiş kullanıcıda o da açılır.
        _player.Settings.OpenWith ??= _player.Settings.ExplorerMenu;
        try
        {
            if (_player.Settings.ExplorerMenu && !Windows.IsMenuCurrent) Windows.InstallMenu();
            if (_player.Settings.OpenWith == true && !Windows.IsOpenWithCurrent) Windows.InstallOpenWith();
            Windows.KeepStartCurrent();
        }
        catch (Exception e) when (IsRegistryError(e)) { }
    }

    private bool _explorerIsStale;

    /// <summary>Klasik bağlam menüsü ayarı değiştiyse sorar. Ayar yazılmıştır; Gezgin onu ancak yeniden açılınca görür.</summary>
    private async void OfferExplorerRestart()
    {
        if (!_explorerIsStale) return;
        _explorerIsStale = false;
        string change = Windows.UsesClassicMenu
            ? "Klasik bağlam menüsü açıldı. Dinlet'in öğeleri dosyaların bağlam menüsünde doğrudan görünecek."
            : "Windows 11'in yeni bağlam menüsü geri geldi. Dinlet'in öğeleri \"Diğer seçenekleri göster\" altında olacak.";
        if (MessageBox.Show(ActiveForm ?? this, change + " Bu ayar Windows'un bütün bağlam menülerini değiştirir.\n\n"
                + "Değişikliğin hemen geçerli olması için Dosya Gezgini yeniden başlatılsın mı? Açık klasör pencereleri kapanır. "
                + "Hayır derseniz değişiklik bir sonraki oturum açışınızda geçerli olur.",
                "Dosya Gezgini", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        await Task.Run(ClassicMenu.RestartExplorer);
        if (IsDisposed) return;
        Form front = OwnedForms.FirstOrDefault(f => f.Visible) ?? this;
        ClassicMenu.BringToFront(front.Handle);
        front.Activate();
    }

    private void ShowPreferences()
    {
        using var dialog = new PreferencesDialog(_player.Settings, () => { ApplyPreferences(); OfferExplorerRestart(); },
            what => what == "klasik" ? Windows.UsesClassicMenu : Windows.StartsWithWindows, (what, install) => SetWindows(what, install), global => { if (global) EditGlobalShortcuts(); else EditShortcuts(); },
            SaveBackup, LoadBackup, CleanUp);
        dialog.ShowDialog(this);
    }

    // ---- Pencereler ----

    private bool SayIfEmpty()
    {
        if (_player.Playlist.Count > 0) return false;
        Announcer.Say(this, "Çalma listesi boş", true);
        return true;
    }

    private void ShowSearch()
    {
        if (SayIfEmpty()) return;
        using var dialog = new SearchDialog(_player.Playlist);
        DialogResult answer = dialog.ShowDialog(this);
        if (answer is not (DialogResult.OK or DialogResult.Yes)) return;
        int index = dialog.SelectedIndex;
        if (answer == DialogResult.Yes) { _player.ToggleQueue([index]); return; }
        _player.SelectedIndex = index;
        _list.Sync();
        _player.PlayIndex(index);
    }

    private void ShowEqualizer()
    {
        using var dialog = new EqualizerDialog(_player.Effects, _player.SetEqualizer);
        dialog.ShowDialog(this);
    }

    private void AddBookmark()
    {
        if (_player.BookmarkSpot() is not { } spot) return;
        using var dialog = new InputDialog("Yer imi ekle", "Yer iminin &adı", _player.Bookmarks.SuggestName(spot.Track.Path), "&Ekle",
            text => text.Length == 0 ? "Yer imine bir ad yazın." : null, $"Yeri {TimeText.Clock(spot.Time)}");
        if (dialog.ShowDialog(this) == DialogResult.OK) _player.AddBookmark(spot.Track, spot.Time, dialog.Value);
    }

    private void ShowBookmarks()
    {
        if (_player.Bookmarks.Items.Count == 0) { Announcer.Say(this, "Hiç yer imi yok. Y ile ekleyebilirsiniz", true); return; }
        using var dialog = new BookmarksDialog(_player.Bookmarks, _player.Playlist.Current?.Path, _player.Position, _player.SaveBookmarks);
        if (dialog.ShowDialog(this) == DialogResult.OK && dialog.Selected is { } bookmark) _player.GoToBookmark(bookmark);
    }

    private void ShowSleep()
    {
        using var dialog = new SleepDialog(_player.Settings.SleepMinutes, _player.SleepLeft);
        dialog.ShowDialog(this);
        if (dialog.TurnOff) _player.CancelSleep();
        else if (dialog.DialogResult == DialogResult.OK) _player.SetSleep(dialog.Minutes);
    }

    // ---- Bağlantılar ve liste dosyaları ----

    private async void OpenLink()
    {
        string address;
        bool add;
        using (var dialog = new LinkDialog(_player.Settings.RecentLinks))
        {
            dialog.ShowDialog(this);
            if (dialog.DialogResult is not (DialogResult.OK or DialogResult.Yes)) return;
            address = dialog.Value;
            add = dialog.AddToList;
        }
        // Arka arkaya iki bağlantı istenirse yalnızca sonuncusu sürsün.
        _linkRequest?.Cancel();
        var request = _linkRequest = new CancellationTokenSource();
        Announcer.Say(this, "Bağlantı denetleniyor", false);
        try
        {
            var searching = new Progress<string>(text => { if (!IsDisposed && !request.IsCancellationRequested) Announcer.Say(this, text, false); });
            Links.Resolved result = await Task.Run(() => Links.ResolveAsync(address, request.Token,
                () => ((IProgress<string>)searching).Report("Sayfada yayın aranıyor")));
            if (IsDisposed || request.IsCancellationRequested) return;
            List<Track> tracks = result.Tracks;
            if (result.From != Links.Source.Direct)
            {
                // Tek yayın hemen açılır. Yayın yerine dosya bulunduysa kullanıcı aradığının bu olup olmadığına kendisi karar verir.
                if (tracks.Count > 1 || result.From == Links.Source.PageFiles)
                {
                    using var choice = new StreamsDialog(tracks, add, result.From == Links.Source.PageStreams);
                    if (choice.ShowDialog(this) != DialogResult.OK) return;
                    tracks = [choice.Selected];
                }
                address = tracks[0].Path; // son bağlantılara sayfa değil, yayının kendisi yazılır
            }
            // Başı yazılmadan girilen adres (radyo.com gibi) bulunan tam haliyle saklanır.
            string link = Links.IsLink(address) ? address : tracks.Count == 1 ? tracks[0].Path : "https://" + address;
            _player.Settings.RememberLink(link, tracks.Count == 1 ? tracks[0].Name : Links.NameOf(link));
            if (add) _player.Add(tracks); else { _openNumber++; _player.Open(tracks); }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (IsDisposed || request.IsCancellationRequested) return;
            MessageBox.Show(this, (e is Dinlet.Core.Audio.AudioOpenException ? e.Message : "Bağlantı açılamadı") + ".", "Bağlantı aç",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void OpenPlaylistFile()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Liste aç",
            Filter = "Çalma listeleri|" + string.Join(';', PlaylistFile.Extensions.Select(e => "*" + e)),
            InitialDirectory = StartFolder(),
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) { AnnounceReturnFromDialog(); return; }
        LoadPlaylistFile(dialog.FileName, null);
    }

    /// <param name="from">Varsa bu yoldaki parçadan başlanır.</param>
    private async void LoadPlaylistFile(string file, string? from)
    {
        int number = ++_openNumber;
        try
        {
            PlaylistFile.Result list = await InBackground(() => PlaylistFile.Load(file), "Liste okunuyor");
            if (IsDisposed || number != _openNumber) return;
            if (list.Tracks.Count == 0) { Announcer.Say(this, "Bu listede çalınabilecek parça bulunamadı", true); return; }
            _player.Open(list.Tracks, list.Skipped > 0 ? $"{list.Skipped} parça bulunamadı" : null, from);
            _player.NotePlaces([file]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(this, "Liste açılamadı: " + e.Message, "Liste aç", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private async void SavePlaylistFile()
    {
        if (SayIfEmpty()) return;
        using var dialog = new SaveFileDialog
        {
            Title = "Listeyi kaydet",
            Filter = "Çalma listesi (M3U8)|*.m3u8",
            DefaultExt = "m3u8",
            AddExtension = true,
            FileName = "Listem",
            InitialDirectory = StartFolder(),
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) { AnnounceReturnFromDialog(); return; }
        try
        {
            (string file, Track[] tracks) = (dialog.FileName, [.. _player.Playlist.Items]);
            await InBackground(() => { PlaylistFile.Save(file, tracks); return true; }, "Liste kaydediliyor");
            if (IsDisposed) return;
            _player.NotePlaces([file]);
            Announcer.Say(this, $"Liste kaydedildi: {Path.GetFileNameWithoutExtension(dialog.FileName)}", false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Liste kaydedilemedi: " + e.Message, "Listeyi kaydet", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ShowTimeJump()
    {
        if (_player.State == PlayState.Stopped) { Announcer.Say(this, "Çalan parça yok", true); return; }
        if (_player.IsLive) { Announcer.Say(this, "Canlı yayın sarılamaz", true); return; }
        using var dialog = new TimeDialog(_player.Position, _player.Duration);
        if (dialog.ShowDialog(this) == DialogResult.OK) _player.SeekTo(dialog.Result);
    }

    private Track? SelectedTrack()
    {
        if (SayIfEmpty()) return null;
        return _player.Playlist.Items[Math.Clamp(_player.SelectedIndex, 0, _player.Playlist.Count - 1)];
    }

    private void ShowFileLocation()
    {
        if (SelectedTrack() is not { } track) return;
        if (Links.IsLink(track.Path)) { Announcer.Say(this, "Bu parça bir internet bağlantısı", true); return; }
        if (!File.Exists(track.Path)) { Announcer.Say(this, "Dosya bulunamadı", true); return; }
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{track.Path}\""))?.Dispose();
    }

    private async void ShowDetails()
    {
        if (SelectedTrack() is not { } track) return;
        string text = await Task.Run(() => Describe(track));
        if (!IsDisposed) ShowText("Parça bilgileri", text);
    }

    private static string Describe(Track track)
    {
        if (Links.IsLink(track.Path)) return $"Ad: {track.Name}\nİnternet bağlantısı: {track.Path}";
        var lines = new List<string> { $"Ad: {track.Name}", $"Klasör: {Path.GetDirectoryName(track.Path)}" };
        if (TagReader.Read(track.Path) is { } tags)
        {
            lines[0] = $"Dosya adı: {track.PlainName}";
            if (tags.Album is { } album) lines.Insert(0, $"Albüm: {album}");
            if (tags.Artist is { } artist) lines.Insert(0, $"Sanatçı: {artist}");
            if (tags.Title is { } title) lines.Insert(0, $"Şarkı: {title}");
        }
        try
        {
            using IDecoder decoder = Decoders.Open(track.Path);
            decoder.WaitForExactDuration();
            string channels = decoder.Channels switch { 1 => "mono", 2 => "stereo", var n => $"{n} kanal" };
            lines.Add($"Süre: {TimeText.Spoken(decoder.Duration)}");
            lines.Add($"Biçim: {Path.GetExtension(track.Path).TrimStart('.').ToUpperInvariant()}, {decoder.SampleRate} Hz, {channels}");
            lines.Add($"Boyut: {new FileInfo(track.Path).Length / 1048576.0:0.0} MB");
        }
        catch (AudioOpenException e) { lines.Add(e.Message); }
        catch (IOException) { lines.Add("Dosya okunamadı"); }
        return string.Join('\n', lines);
    }

    private async void RemoveMissing()
    {
        if (SayIfEmpty()) return;
        Track[] all = [.. _player.Playlist.Items];
        List<Track> missing = await InBackground(() => PlayerController.FindMissing(all), "Dosyalar denetleniyor");
        if (IsDisposed) return;
        if (missing.Count == 0) { Announcer.Say(this, "Bütün dosyalar yerinde", true); return; }
        if (MessageBox.Show(this, $"{missing.Count} parçanın dosyası bulunamadı. Bu parçalar listeden kaldırılsın mı?\n\n"
            + "Dosyalar takılı olmayan bir diskteyse önce diski takın.", "Bulunamayan dosyalar",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) _player.RemoveTracks(missing);
        else AnnounceReturnFromDialog();
    }

    /// <summary>Delete. Ctrl+A ile bütün liste seçiliyse yanlışlıkla boşaltılmasın diye önce sorulur.</summary>
    private void RemoveSelected()
    {
        List<int> selected = _list.Selection();
        if (selected.Count > 1 && selected.Count == _player.Playlist.Count) ClearList(); else _player.Remove(selected);
    }

    private void ClearList()
    {
        if (SayIfEmpty()) return;
        if (MessageBox.Show(this, $"Listedeki {_player.Playlist.Count} parça çıkarılsın mı? Dosyalarınız silinmez.", "Listeyi temizle",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) _player.Clear();
    }

    /// <summary>Alt+E: oynatıcı ile liste arasında gidip gelir.</summary>
    private void FocusList()
    {
        if (_list.Focused)
        {
            _view.Focus();
            _list.Sync();
            Announcer.Say(this, WindowText, true);
            return;
        }
        if (SayIfEmpty()) return;
        _list.Sync(select: true);
        _list.Focus();
    }

    private void ShowText(string title, string text)
    {
        using var dialog = new TextDialog(title, text);
        dialog.ShowDialog(this);
    }

    private async void ShowPage(string title, string text)
    {
        if (_openingPage) return; // tuşa üst üste basıldı
        _openingPage = true;
        try
        {
            using var dialog = new PageDialog(title, text);
            await dialog.Ready;
            if (IsDisposed || OwnedForms.Any(f => f.Visible)) return; // bu arada başka bir pencere açıldı
            dialog.ShowDialog(this);
        }
        finally { _openingPage = false; }
        // Sayfanın kapatılması zaman alır; dönüş duyurusu ondan sonra gelsin ki kesilmesin.
        if (!IsDisposed) AnnounceReturnFromDialog();
    }

    private bool _openingPage;

    /// <summary>Dinlet kendisi bir şey göndermez; yalnızca tarayıcıda GitHub'ın yeni kayıt sayfasını açar.</summary>
    private void SendFeedback()
    {
        if (MessageBox.Show(this, "Tarayıcınızda Dinlet'in GitHub sayfası açılacak; hatayı ya da önerinizi oraya yazarsınız. "
                + "Bunun için GitHub hesabınızın olması gerekir ve yazdıklarınızı herkes görebilir.\n\n"
                + "Dinlet ve Windows sürümünüz yazının altına eklenir, başka bilgi eklenmez.\n\nSayfa açılsın mı?",
                "Geri bildirim gönder", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { AnnounceReturnFromDialog(); return; }
        try { Process.Start(new ProcessStartInfo(FeedbackAddress()) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { Announcer.Say(this, "Tarayıcı açılamadı", true); }
    }

    internal static string FeedbackAddress()
    {
        string body = $"Hatayı ya da önerinizi buraya yazın.\n\n\n\nDinlet {Application.ProductVersion}, Windows {Environment.OSVersion.Version}";
        return "https://github.com/ersalih51/dinlet/issues/new?title=" + Uri.EscapeDataString("Geri bildirim") + "&body=" + Uri.EscapeDataString(body);
    }

    internal static string Guide()
    {
        using var reader = new StreamReader(typeof(MainForm).Assembly.GetManifestResourceStream("kilavuz")!);
        return reader.ReadToEnd();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel) return;
        _saveSoon.Stop();
        bool hide = HidesInsteadOfClosing(e.CloseReason);
        bool saved = _player.Save();
        if (hide)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        if (!saved && e.CloseReason == CloseReason.UserClosing)
            MessageBox.Show(this, "Ayarlar ve çalma listesi kaydedilemedi.", "Dinlet", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
            _global?.Dispose();
            _channel.Dispose();
            _linkRequest?.Cancel();
            _clock.Dispose();
            _saveSoon.Dispose();
            _addedNotice.Dispose();
            _openSoon.Dispose();
            _returnNotice.Dispose();
            DisposeTray();
            _menuFocus.Dispose();
            Application.RemoveMessageFilter(_altKey);
            _toast?.Dispose();
            _player.Dispose();
            _context.Dispose();
        }
        base.Dispose(disposing);
    }
}
