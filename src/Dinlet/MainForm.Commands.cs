using Dinlet.Core;

namespace Dinlet;

/// <summary>Bütün işlevler, kısayolları ve menülerdeki yerleri.</summary>
internal sealed partial class MainForm
{
    private const Keys Ctrl = Keys.Control, Shift = Keys.Shift, Alt = Keys.Alt;

    private const string RecordText = "Canlı &yayını kaydet", UpdateText = "Gü&ncellemeleri denetle...";

    private readonly Dictionary<string, Command> _commands = [];
    private readonly Dictionary<Keys, Command> _shortcuts = [];

    internal IReadOnlyDictionary<string, Command> Commands => _commands;
    internal IReadOnlyDictionary<Keys, Command> Shortcuts => _shortcuts;
    internal MenuStrip MenuBar => _menu;
    internal ToolStripItemCollection ContextItems => _context.Items;

    private void BuildCommands()
    {
        // Dosya
        Define("dosya-ac", "&Dosya aç...", [Keys.L, Ctrl | Keys.O, Keys.NumPad0], () => ChooseFiles(false));
        Define("klasor-ac", "&Klasör aç...", [Shift | Keys.L], () => ChooseFolder(false));
        Define("baglanti-ac", "&Bağlantı aç...", [Ctrl | Keys.L], OpenLink);
        Define("liste-ac", "Liste &aç...", [Ctrl | Shift | Keys.O], OpenPlaylistFile);
        Define("dosya-ekle", "&Listeye dosya ekle...", [Ctrl | Keys.E], () => ChooseFiles(true));
        Define("klasor-ekle", "Listeye klasö&r ekle...", [Ctrl | Shift | Keys.E], () => ChooseFolder(true));
        Define("liste-kaydet", "Listeyi ka&ydet...", [Ctrl | Keys.S], SavePlaylistFile);
        Define("son-acilanlar", "&Son açılanlar...", [Keys.H], ShowRecent);
        // Alt+F4 burada yok: onu Windows pencereye kapatma isteği olarak gönderir, ne olacağı tercihe bağlıdır.
        Define("cikis", "&Çıkış", [Ctrl | Keys.Q], Exit, name: "Dinlet'i tamamen kapat");

        // Oynat
        Define("onceki", "&Önceki", [Keys.Z, Keys.NumPad4], _player.Previous);
        Define("cal", "&Çal", [Keys.X, Keys.NumPad5], _player.Play);
        Define("cal-duraklat", "Çal &veya duraklat", [Keys.Space], _player.PlayOrPause);
        Define("duraklat", "D&uraklat veya devam et", [Keys.C], _player.TogglePause);
        Define("durdur", "&Durdur", [Keys.V], () => _player.Stop());
        Define("sonraki", "&Sonraki", [Keys.B, Keys.NumPad6], _player.Next);
        Define("seciliyi-cal", "S&eçili parçayı çal", [Keys.Enter], _player.PlaySelected);
        Define("yavasca-durdur", "&Yavaşça kısıp durdur", [Shift | Keys.V], () => _player.Stop(slowly: true));
        Define("bitince-dur", "Bu parça &bitince dur", [Ctrl | Keys.V], _player.ToggleStopAfterCurrent, () => _player.StopAfterCurrent);
        Define("zamana-atla", "&Zamana atla...", [Ctrl | Keys.J], ShowTimeJump);

        DefineSeek("5sn", "&5 saniye", Keys.None, TimeSpan.FromSeconds(5));
        DefineSeek("30sn", "&30 saniye", Ctrl, TimeSpan.FromSeconds(30));
        DefineSeek("1dk", "&1 dakika", Shift, TimeSpan.FromMinutes(1));
        DefineSeek("5dk", "5 &dakika", Ctrl | Shift, TimeSpan.FromMinutes(5));
        DefineSeek("10dk", "10 d&akika", Ctrl | Alt | Shift, TimeSpan.FromMinutes(10));

        Define("ses-ac", "Sesi &aç", [Keys.Up, Keys.NumPad8], () => _player.ChangeVolume(+1), repeats: true);
        Define("ses-kis", "Sesi &kıs", [Keys.Down, Keys.NumPad2], () => _player.ChangeVolume(-1), repeats: true);
        Define("hizlandir", "&Hızlandır", [Ctrl | Keys.Up], () => _player.ChangeSpeed(+1), repeats: true);
        Define("yavaslat", "&Yavaşlat", [Ctrl | Keys.Down], () => _player.ChangeSpeed(-1), repeats: true);
        Define("normal-hiz", "&Normal hız", [Ctrl | Keys.D0], () => _player.SetSpeed(1));
        Define("uyku", "&Özel süre...", [Keys.U], ShowSleep, name: "Uyku zamanlayıcısı");
        Define("uyku-kapat", "Zamanlayıcıyı &kapat", [Shift | Keys.U], _player.CancelSleep, name: "Uyku zamanlayıcısını kapat");
        Define("sure-soyle", "Geçen ve kalan s&üreyi söyle", [Keys.T], _player.SayTime);
        // Türkçe klavyede I ile İ ayrı tuşlardır; ikisi de çalışır.
        Define("ad-soyle", "Parçanın adı&nı söyle", [Keys.I, Keys.Oem7], _player.SayName);

        Define("denge-sol", "&Sola kaydır", [Alt | Keys.Left], () => _player.ChangeBalance(-1), repeats: true, name: "Sesi sola kaydır");
        Define("denge-sag", "S&ağa kaydır", [Alt | Keys.Right], () => _player.ChangeBalance(+1), repeats: true, name: "Sesi sağa kaydır");
        Define("denge-orta", "&Ortala", [Alt | Keys.D0], () => _player.SetBalance(0), name: "Sağ sol dengeyi ortala");

        Define("arka-plan", "&Aç veya kapat", [Keys.A], ToggleAmbience, () => _player.AmbienceOn, name: "Arka plan sesini aç veya kapat");
        Define("arka-plan-sec", "&Ses seç...", [Shift | Keys.A], ChooseAmbience, name: "Arka plan sesi seç");
        Define("arka-plan-ac", "Sesini a&rtır", [Shift | Keys.Up], () => _player.ChangeAmbienceVolume(+1), repeats: true, name: "Arka plan sesini artır");
        Define("arka-plan-kis", "Sesini a&zalt", [Shift | Keys.Down], () => _player.ChangeAmbienceVolume(-1), repeats: true, name: "Arka plan sesini azalt");

        // Liste
        Define("siraya-al", "Sıraya al veya sıradan &çıkar", [Keys.Q], () => _player.ToggleQueue(_list.Selection()));
        Define("sirayi-soyle", "Sıradakileri &söyle", [Shift | Keys.Q], _player.SayQueue, name: "Sıraya alınan parçaları söyle");
        Define("sirayi-bosalt", "Sırayı &boşalt", [Ctrl | Shift | Keys.Q], _player.ClearQueue);
        Define("listeye-git", "Çalma &listesine git", [Alt | Keys.E], FocusList);
        Define("ara", "Listede &ara...", [Keys.J, Ctrl | Keys.F], ShowSearch);
        Define("yer-imi-ekle", "Yer imi &ekle...", [Keys.Y], AddBookmark);
        Define("yer-imleri", "Yer imleri &listesi...", [Ctrl | Keys.Y], ShowBookmarks);
        Define("onceki-yer-imi", "&Önceki yer imi", [Keys.PageUp], () => _player.StepBookmark(false));
        Define("sonraki-yer-imi", "&Sonraki yer imi", [Keys.PageDown], () => _player.StepBookmark(true));
        Define("karistir", "&Karıştır", [Keys.S], _player.ToggleShuffle, () => _player.Playlist.Shuffle);
        Define("tekrar", "Sonraki kipe &geç", [Keys.R], _player.CycleRepeat, name: "Tekrar kipini değiştir");
        Define("ilk-kayit", "&İlk parçaya git", [Ctrl | Keys.Z], () => _player.Jump(-1_000_000_000));
        Define("son-kayit", "Son &parçaya git", [Ctrl | Keys.B], () => _player.Jump(1_000_000_000));
        Define("10-geri", "10 parça &geri", [Ctrl | Keys.PageUp, Keys.NumPad1], () => _player.Jump(-10));
        Define("10-ileri", "10 parça il&eri", [Ctrl | Keys.PageDown, Keys.NumPad3], () => _player.Jump(10));
        Define("yukari-tasi", "&Yukarı taşı", [Alt | Keys.Up], () => _player.Move(-1), repeats: true);
        Define("asagi-tasi", "A&şağı taşı", [Alt | Keys.Down], () => _player.Move(+1), repeats: true);
        Define("sirala-ad", "&Ada göre sırala", [Ctrl | Shift | Keys.D1], () => _player.Sort(ListOrder.Name));
        Define("sirala-klasor", "&Klasöre göre sırala", [Ctrl | Shift | Keys.D2], () => _player.Sort(ListOrder.Path));
        Define("sirala-rastgele", "&Rastgele sırala", [Ctrl | Shift | Keys.D3], _player.Randomize);
        Define("sirala-ters", "&Sırayı ters çevir", [Ctrl | Shift | Keys.D4], () => _player.Sort(null));
        Define("kaldir", "Listeden kal&dır", [Keys.Delete], RemoveSelected);
        Define("temizle", "Listeyi &temizle...", [Ctrl | Shift | Keys.Delete], ClearList);
        Define("bulunamayanlar", "B&ulunamayan dosyaları kaldır...", [Alt | Keys.Delete], RemoveMissing);
        Define("dosya-konumu", "D&osya konumunu aç", [Ctrl | Shift | Keys.F], ShowFileLocation);
        Define("bilgiler", "&Bilgileri göster...", [Alt | Keys.Enter, Alt | Keys.D3], ShowDetails);

        // Efektler: hepsi Shift ile bir harftir
        Define("ekolayzer", "&Ekolayzer...", [Alt | Keys.G], ShowEqualizer);
        foreach (Effect effect in Effect.All)
            Define("efekt-" + effect.Id, "Sonrakine &geç", [effect.Key], () => _player.CycleEffect(effect), name: effect.Name + " düzeyini değiştir");
        Define("mono", "&Mono, iki kulakta aynı ses", [Shift | Keys.M], _player.ToggleMono, () => _player.Effects.Mono);
        Define("efektleri-soyle", "&Açık efektleri söyle", [Shift | Keys.I, Shift | Keys.Oem7], _player.SayEffects);
        Define("efektleri-kapat", "Efektleri &kapat", [Shift | Keys.K], _player.TurnOffEffects);

        // Araçlar
        Define("yayini-kaydet", RecordText, [Ctrl | Keys.R], _player.ToggleRecording, name: "Canlı yayını kaydet veya kaydı bitir",
            menuText: () => _player.IsRecording ? "Kaydı &bitir" : RecordText, enabled: () => _player.CanRecord);
        Define("tercihler", "&Tercihler...", [Ctrl | Keys.P], ShowPreferences);
        Define("kisayol-ayar", "&Kısayolları özelleştir...", [Ctrl | Keys.K], EditShortcuts);
        Define("ad-okuma", "Parça adı okumayı aç veya kapat", [Ctrl | Shift | Keys.S], _player.ToggleAnnounceTrack, inPreferences: true);
        Define("ses-okuma", "Ses düzeyini söylemeyi aç veya kapat", [Ctrl | Keys.D], _player.ToggleAnnounceVolume, inPreferences: true);

        // Yardım
        Define("kisayollar", "&Kısayol listesi", [Keys.F1], () => ShowPage("Kısayol listesi", ShortcutList()));
        Define("kilavuz", "K&ullanım kılavuzu", [Shift | Keys.F1], () => ShowPage("Kullanım kılavuzu", Guide()));
        Define("guncelleme", UpdateText, [Ctrl | Shift | Keys.U], CheckUpdates,
            menuText: () => KnownUpdate is { } version ? $"Yeni sürümü kur: Di&nlet {version}..." : UpdateText);
        Define("geri-bildirim", "&Geri bildirim gönder...", [Ctrl | Shift | Keys.F1], SendFeedback);
        Define("hakkinda", "&Hakkında", [Ctrl | Keys.F1], () => ShowText("Dinlet hakkında", AboutText));
    }

    private void Define(string id, string text, Keys[] keys, Action run, Func<bool>? isChecked = null, bool repeats = false,
        bool inPreferences = false, string? name = null, Func<string>? menuText = null, Func<bool>? enabled = null)
    {
        var command = new Command(id, text, keys, run)
        { Checked = isChecked, Repeats = repeats, InPreferences = inPreferences, ListName = name!, MenuText = menuText, Enabled = enabled };
        _commands.Add(id, command);
        foreach (Keys key in keys) _shortcuts.Add(key, command); // iki işlev aynı varsayılanı alırsa burada hata çıkar
    }

    private void DefineSeek(string id, string amountText, Keys modifiers, TimeSpan amount)
    {
        bool plain = modifiers == Keys.None;
        Define("ileri-" + id, amountText + " ileri", plain ? [Keys.Right, Keys.NumPad9] : [modifiers | Keys.Right],
            () => _player.SeekBy(amount), repeats: true);
        Define("geri-" + id, amountText + " geri", plain ? [Keys.Left, Keys.NumPad7] : [modifiers | Keys.Left],
            () => _player.SeekBy(-amount), repeats: true);
    }

    private void BuildMenus()
    {
        var renderer = new MenuRenderer();
        _menu.Renderer = renderer;
        _context.Renderer = renderer;
        _menu.Padding = new Padding(8, 4, 0, 4);

        ToolStripMenuItem repeat = Group("Tek&rarla",
            Choice("&Kapalı", () => _player.Playlist.Repeat == RepeatMode.Off, () => _player.SetRepeat(RepeatMode.Off)),
            Choice("&Bütün liste", () => _player.Playlist.Repeat == RepeatMode.All, () => _player.SetRepeat(RepeatMode.All)),
            Choice("&Tek parça", () => _player.Playlist.Repeat == RepeatMode.One, () => _player.SetRepeat(RepeatMode.One)),
            null, "tekrar");

        ToolStripMenuItem speed = Group("&Hız", ["hizlandir", "yavaslat", "normal-hiz", null,
            .. new[] { 0.5, 0.75, 1.25, 1.5, 2, 3 }.Select((s, i) => Choice($"&{i + 1}. {PlayerController.SpeedText(s)} kat",
                () => _player.Speed == s, () => _player.SetSpeed(s)))]);
        ToolStripMenuItem sleep = Group("&Uyku zamanlayıcısı", [
            .. new[] { (15, "&15"), (30, "&30"), (45, "&45"), (60, "&60") }.Select(m => Choice(m.Item2 + " dakika", () => false, () => _player.SetSleep(m.Item1))),
            "uyku", null, "uyku-kapat"]);

        ToolStripMenuItem balance = Group("Sağ so&l denge", "denge-sol", "denge-sag", "denge-orta");
        balance.Tag = () => _player.Settings.Balance == 0 ? "Sağ so&l denge" : $"Sağ so&l denge: {_player.BalanceText()}";

        ToolStripMenuItem ambience = Group("Arka &plan sesi", "arka-plan", "arka-plan-sec", null, "arka-plan-ac", "arka-plan-kis");
        ambience.Tag = () => _player.AmbienceOn ? $"Arka &plan sesi: {_player.AmbienceName?.Replace("&", "&&")}" : "Arka &plan sesi";

        _menu.Items.AddRange([
            Group("&Dosya", "dosya-ac", "klasor-ac", "baglanti-ac", "liste-ac", null, "dosya-ekle", "klasor-ekle", null,
                "liste-kaydet", "son-acilanlar", null, "cikis"),
            Group("&Oynat", "onceki", "cal", "cal-duraklat", "duraklat", "durdur", "sonraki", null,
                "seciliyi-cal", "yavasca-durdur", "bitince-dur", null,
                Group("&Geri sar", "geri-5sn", "geri-30sn", "geri-1dk", "geri-5dk", "geri-10dk"),
                Group("&İleri sar", "ileri-5sn", "ileri-30sn", "ileri-1dk", "ileri-5dk", "ileri-10dk"),
                "zamana-atla", Group("Yer i&mleri", "yer-imi-ekle", "yer-imleri", null, "onceki-yer-imi", "sonraki-yer-imi"), null,
                speed, null, "ses-ac", "ses-kis", null, "sure-soyle", "ad-soyle"),
            Group("&Liste", "listeye-git", "ara", null,
                Group("So&nra çalacaklar", "siraya-al", "sirayi-soyle", "sirayi-bosalt"), null, "karistir", repeat, null,
                Group("Parçaya &git", "ilk-kayit", "son-kayit", "10-geri", "10-ileri"),
                "yukari-tasi", "asagi-tasi", Group("&Sırala", "sirala-ad", "sirala-klasor", "sirala-rastgele", "sirala-ters"), null,
                "kaldir", "bulunamayanlar", "temizle", null, "dosya-konumu", "bilgiler"),
            Group("E&fektler", ["ekolayzer", .. Effect.All.Select(EffectGroup), "mono", balance, null, ambience, null, "efektleri-soyle", "efektleri-kapat"]),
            Group("&Araçlar", "yayini-kaydet", sleep, null, "kisayol-ayar", "tercihler"),
            Group("&Yardım", "kisayollar", "kilavuz", null, "guncelleme", "geri-bildirim", "hakkinda"),
        ]);
        ApplyShortcuts();
        foreach (ToolStripItem item in _menu.Items) _ = item.AccessibilityObject; // bkz. ToItem
        _menu.MenuActivate += (_, _) => _menuOpen = true;
        _menu.MenuDeactivate += (_, _) => _menuOpen = false;

        _context.Items.AddRange(new[] { "dosya-ac", "klasor-ac", "seciliyi-cal", "siraya-al", "yer-imi-ekle", "kaldir", null, "dosya-konumu", "bilgiler" }
            .Select(ToItem).ToArray());
        ShowContextItems();
        _context.Opening += (_, e) => { ShowContextItems(); e.Cancel = false; };
        _context.Opened += (_, _) =>
        {
            _menuOpen = true;
            // Menü açılınca hiçbir öğe seçili olmadığı için ekran okuyucu susuyordu.
            BeginInvoke(() => Announcer.Say(this, "Bağlam menüsü", false));
        };
        _context.Closed += (_, _) => _menuOpen = false;
    }

    /// <summary>
    /// Liste boşken yalnızca dosya açma öğeleri, doluyken kaydın öğeleri görünür. Yer imi çalan parçaya konduğu için
    /// başka bir parçanın menüsünde yoktur.
    /// </summary>
    internal void ShowContextItems()
    {
        bool empty = _player.Playlist.Count == 0;
        for (int i = 0; i < _context.Items.Count; i++) _context.Items[i].Available = i < 2 == empty;
        if (_player.SelectedIndex != _player.Playlist.CurrentIndex) _context.Items[4].Available = false;
    }

    private ToolStripMenuItem Group(string text, params object?[] items)
    {
        var group = new ToolStripMenuItem(text);
        group.DropDownItems.AddRange(items.Select(ToItem).ToArray());
        group.DropDownOpening += (_, _) =>
        {
            foreach (ToolStripMenuItem item in group.DropDownItems.OfType<ToolStripMenuItem>())
                if (item.Tag is Func<bool> isChecked) item.Checked = isChecked();
                else if (item.Tag is Func<string> text) item.Text = text();
                else if (item.Tag is Command command)
                {
                    if (command.MenuText is { } menuText) item.Text = menuText();
                    if (command.Enabled is { } enabled) item.Enabled = enabled();
                }
        };
        return group;
    }

    /// <summary>Bir efektin alt menüsü. Açık olan düzey menü yazısında da görünür: "Yankı: orta".</summary>
    private ToolStripMenuItem EffectGroup(Effect effect)
    {
        ToolStripMenuItem group = Group(effect.MenuText, [
            .. effect.Levels.Select((text, i) => Choice(text, () => effect.Get(_player.Effects) == i, () => _player.SetEffect(effect, i))),
            null, "efekt-" + effect.Id]);
        group.Tag = () => effect.Get(_player.Effects) == 0 ? effect.MenuText : $"{effect.MenuText}: {effect.LevelName(_player.Effects)}";
        return group;
    }

    private ToolStripMenuItem Choice(string text, Func<bool> isChecked, Action run) =>
        new(text, null, (_, _) => { _menuRan = true; run(); }) { Tag = isChecked };

    private ToolStripItem ToItem(object? item)
    {
        ToolStripItem result = item switch
        {
            null => new ToolStripSeparator(),
            string id => CommandItem(_commands[id]),
            ToolStripItem ready => ready,
            _ => throw new ArgumentException("Bilinmeyen menü öğesi"),
        };
        // Windows Forms, erişilebilirlik nesnesi henüz oluşmamış bir öğeye gelindiğinde ekran okuyucuya haber vermez.
        // Nesneyi baştan oluşturmak, menü ilk açıldığında da öğelerin okunmasını sağlar.
        _ = result.AccessibilityObject;
        return result;
    }

    private ToolStripMenuItem CommandItem(Command command)
    {
        var item = new CommandMenuItem(command.Text, (_, _) => { _menuRan = true; command.Run(); })
        { Tag = command.Checked ?? (object)command };
        _commandItems.Add((item, command));
        return item;
    }

    /// <summary>Kısayolları menülerdeki yerlerine göre başlıklara ayırır; yeni eklenen işlev kendiliğinden doğru başlığa girer.</summary>
    internal string ShortcutList()
    {
        Dictionary<ToolStripMenuItem, Command> commands = _commandItems.ToDictionary(c => c.Item1, c => c.Item2);
        var lines = new List<string>
        {
            "# Dinlet kısayol listesi",
            "Bu kısayollar Dinlet penceresi öndeyken çalışır. Ekran okuyucunuzda H sonraki, Shift+H önceki başlığa gider.",
        };
        foreach (ToolStripMenuItem menu in _menu.Items.OfType<ToolStripMenuItem>())
        {
            lines.Add("## " + Title(menu));
            var direct = new List<Command>();
            var groups = new List<(string Title, Command[] Commands)>();
            foreach (ToolStripMenuItem item in menu.DropDownItems.OfType<ToolStripMenuItem>())
            {
                if (commands.TryGetValue(item, out Command? command)) { direct.Add(command); continue; }
                Command[] inside = [.. item.DropDownItems.OfType<ToolStripMenuItem>().Where(commands.ContainsKey).Select(i => commands[i])];
                // Tek kısayolu olan alt menüye ayrı başlık gerekmez.
                if (inside.Length == 1) direct.Add(inside[0]); else if (inside.Length > 1) groups.Add((Title(item), inside));
            }
            lines.AddRange(direct.Select(Line));
            foreach ((string title, Command[] inside) in groups) { lines.Add("### " + title); lines.AddRange(inside.Select(Line)); }
        }
        lines.Add("## Söylenecekleri açıp kapatma");
        lines.AddRange(_commands.Values.Where(c => c.InPreferences).Select(Line));
        lines.AddRange([
            "## Çalma listesinin içinde",
            "Alt+E ile listeye girince şu tuşlar kullanılır:",
            "- Yukarı ve aşağı ok, Home, End, Page Up, Page Down: Parçalar arasında gez",
            "- Shift ile oklar: Birden çok parça seç",
            "- Ctrl+A: Hepsini seç",
            "- Enter: Seçili parçayı çal",
            "- Delete: Seçili parçaları listeden kaldır",
            "- Uygulama tuşu ya da Shift+F10: Seçili parçanın bağlam menüsü",
            "- Escape: Listeden çık",
            "## Başka pencereler öndeyken",
            _player.Settings.GlobalKeys ? "Bu kısayollar şu an açık." : "Bu kısayollar şu an kapalı. Tercihler penceresinin Kısayollar kategorisinden açılır.",
        ]);
        lines.AddRange(GlobalEntries().Select(e => Row(e.Keys, e.Name)));
        lines.AddRange([
            "## Pencereyi kapatma",
            _player.Settings.RunInBackground ? "- Alt+F4: Pencereyi kapat, Dinlet arka planda sürer" : "- Alt+F4: Dinlet'i kapat",
        ]);
        return string.Join('\n', lines);

        static string Line(Command command) => Row(command.Keys, command.ListName);
        static string Row(Keys[] keys, string name) => $"- {(keys.Length == 0 ? "Kısayol yok" : KeyText.Describe(keys))}: {name}";
        static string Title(ToolStripMenuItem item) => item.Text!.Split(':')[0].Replace("&", ""); // "Arka plan sesi: yağmur" olabilir
    }

    private static string AboutText =>
        $"""
        Dinlet {Application.ProductVersion.Split('+')[0]}
        Dinlet'te dinleyin, dinlerken dinlenin.

        Erişilebilir, sade ses çalar.

        Dinlet kişisel veri toplamaz. İnternete yalnızca sizin açtığınız bağlantılar ve güncelleme denetimi için bağlanır.

        Kullanılan açık kaynak kitaplıklar:
        NAudio, MIT lisansı
        NVorbis, MIT lisansı
        Concentus, BSD lisansı
        SoundTouch.Net, LGPL 2.1 lisansı
        """;
}
