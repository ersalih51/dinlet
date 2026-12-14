using Dinlet.Core;
using Microsoft.Win32;

namespace Dinlet.Tests;

public class AppTests
{
    /// <summary>Pencereyi göstermeden kurar ve denetler.</summary>
    private static void WithForm(Action<MainForm> test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            string dir = Directory.CreateTempSubdirectory("dinletform").FullName;
            try
            {
                using var form = new MainForm(new Storage(dir), new Request(Verb.Activate, []));
                test(form);
            }
            catch (Exception e) { error = e; }
            finally { Directory.Delete(dir, true); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    /// <summary>Sonuç listesinde seçim varken yeni harf sonuçları azaltırsa Windows eski satırları sorabiliyor.</summary>
    [Fact]
    public void Arama_sonuclari_azalirken_hata_cikmaz() => WithForm(form =>
    {
        using var window = new Form();
        using var list = new ResultList { Dock = DockStyle.Fill };
        window.Controls.Add(list);
        Assert.True(window.Handle != 0 && list.Handle != 0);
        Assert.Equal(AccessibleRole.List, list.AccessibilityObject.Role);
        foreach (int count in new[] { 500, 40, 3, 0, 7, 1 })
        {
            string[] names = [.. Enumerable.Range(0, count).Select(i => $"Parça {i}")];
            list.Show(i => names[i], count, 0);
            Assert.Equal(count > 0 ? 0 : -1, list.Chosen);
            if (count == 0) continue;
            list.SelectedIndices.Add(count - 1);
            list.FocusedItem = list.Items[count - 1];
        }
    });

    private static IEnumerable<ToolStripItemCollection> Menus(ToolStripItemCollection items) =>
        items.OfType<ToolStripMenuItem>().Where(i => i.HasDropDownItems).SelectMany(i => Menus(i.DropDownItems)).Prepend(items);

    [Fact]
    public void Menu_harfleri_cakismaz_ve_her_islev_menude_kisayoluyla_vardir() => WithForm(form =>
    {
        foreach (ToolStripItemCollection menu in Menus(form.MenuBar.Items))
        {
            string[] texts = menu.OfType<ToolStripMenuItem>().Select(i => i.Text!).ToArray();
            char[] letters = texts.Select(t => t.IndexOf('&') is >= 0 and var i ? char.ToLower(t[i + 1]) : '?').ToArray();
            Assert.True(letters.Distinct().Count() == letters.Length && !letters.Contains('?'), string.Join(" | ", texts));
        }
        string[] shown = Menus(form.MenuBar.Items).SelectMany(m => m.OfType<ToolStripMenuItem>()).Select(i => i.Text!).ToArray();
        foreach (Command command in form.Commands.Values)
        {
            if (!command.InPreferences) Assert.Contains(command.Text, shown);
            Assert.NotEmpty(command.Keys);
        }
    });

    [Fact]
    public void Kisayol_listesi_ve_kilavuz_baslikli_sayfadir() => WithForm(form =>
    {
        string list = form.ShortcutList(), guide = MainForm.Guide();
        // Her işlev tam bir kez ve bir başlığın altında yazar.
        foreach (Command command in form.Commands.Values)
            Assert.Single(list.Split("## Çalma listesinin")[0].Split('\n'), l => l == $"- {KeyText.Describe(command.Keys)}: {command.ListName}");
        foreach (string text in new[] { list, guide })
        {
            int last = 0;
            foreach (string line in text.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith('#')))
            {
                int level = line.IndexOf(' ');
                Assert.True(level is >= 1 and <= 3 && level <= last + 1, line); // başlık düzeyi atlanmaz
                last = level;
            }
        }
        string html = PageDialog.ToHtml("a", "# Bir\n## İki\n- A: <b>\n- B\nDüz & yazı");
        Assert.Contains("<h1>Bir</h1>\n<h2>İki</h2>\n<ul>\n<li>A: &lt;b&gt;</li>\n<li>B</li>\n</ul>\n<p>D&#252;z &amp; yaz", html);
    });

    [Fact]
    public void Baglam_menusunde_yer_imi_yalnizca_calan_parcada_gorunur() => WithForm(form =>
    {
        form.Player.Playlist.Add([@"C:\yok\1.mp3", @"C:\yok\2.mp3"]);
        form.Player.Playlist.SetCurrent(0);
        foreach ((int selected, bool shown) in new[] { (0, true), (1, false) })
        {
            form.Player.SelectedIndex = selected;
            form.ShowContextItems();
            Assert.Equal(shown, form.ContextItems.Cast<ToolStripItem>().Single(i => i.Text == form.Commands["yer-imi-ekle"].Text).Available);
        }
    });

    [Fact]
    public void Winamp_kisayollari_yerinde() => WithForm(form =>
    {
        (Keys Key, string Id)[] expected =
        [
            (Keys.Z, "onceki"), (Keys.X, "cal"), (Keys.C, "duraklat"), (Keys.Space, "cal-duraklat"), (Keys.Control | Keys.P, "tercihler"), (Keys.V, "durdur"), (Keys.B, "sonraki"),
            (Keys.Up, "ses-ac"), (Keys.Down, "ses-kis"), (Keys.J, "ara"), (Keys.Control | Keys.J, "zamana-atla"),
            (Keys.L, "dosya-ac"), (Keys.S, "karistir"), (Keys.R, "tekrar"), (Keys.T, "sure-soyle"), (Keys.I, "ad-soyle"),
            (Keys.Control | Keys.S, "liste-kaydet"), (Keys.Control | Keys.Shift | Keys.S, "ad-okuma"), (Keys.Delete, "kaldir"), (Keys.Enter, "seciliyi-cal"),
            (Keys.Right, "ileri-5sn"), (Keys.Control | Keys.Right, "ileri-30sn"), (Keys.Shift | Keys.Left, "geri-1dk"),
            (Keys.Control | Keys.Shift | Keys.Right, "ileri-5dk"), (Keys.Control | Keys.Shift | Keys.Alt | Keys.Left, "geri-10dk"),
        ];
        foreach ((Keys key, string id) in expected) Assert.Equal(id, form.Shortcuts[key].Id);
    });


    [Fact]
    public void Tercih_harfleri_cakismaz_ve_yazilar_kutularin_hemen_onundedir() => WithForm(form =>
    {
        using var dialog = new PreferencesDialog(new Settings(), () => { }, _ => false, (_, _) => { }, _ => { }, _ => { }, _ => false, _ => { });
        using var equalizer = new EqualizerDialog(new EffectSettings(), (_, _) => { });
        using var time = new TimeDialog(TimeSpan.FromSeconds(804), TimeSpan.FromSeconds(2840));
        using var search = new SearchDialog(new Playlist());
        static IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().SelectMany(All).Prepend(c);
        Control[] common = All(dialog).Where(c => c is Button { Parent: FlowLayoutPanel } || c.Text == "Kate&goriler").ToArray();
        foreach (Control page in All(dialog).Where(c => c.AccessibleRole == AccessibleRole.PropertyPage))
        {
            string[] texts = All(page).Concat(common).Where(c => c is ButtonBase or Label && c.Text.Contains('&')).Select(c => c.Text).ToArray();
            char[] letters = texts.Select(t => char.ToLower(t[t.IndexOf('&') + 1])).ToArray();
            Assert.True(letters.Distinct().Count() == letters.Length, string.Join(" | ", texts));
        }
        // Yazı ile kutunun adı aynı ve yan yana olmalı; yoksa NVDA yazıyı iki kez okur.
        foreach (Control input in new Control[] { dialog, time, search, equalizer }.SelectMany(All).Where(c => c is TextBox or ComboBox))
        {
            Control label = input.Parent!.Controls[input.Parent.Controls.IndexOf(input) - 1];
            Assert.Equal(input.AccessibleName, label.AccessibleName);
        }
        TextBox clock = All(time).OfType<TextBox>().Single();
        Assert.Equal("13:24", clock.Text);
        Assert.Contains(All(time), c => c.Text == "Toplam süre 47:20");
    });

    [Fact]
    public void Kullanicinin_kisayollari_gecerli_olur_ve_cakismaz() => WithForm(form =>
    {
        var own = form.Player.Settings.Shortcuts;
        own["sonraki"] = ["N, Control", "B"];
        own["durdur"] = [];
        own["cal"] = ["bozuk yazı", "Z"];       // Z "önceki"nin varsayılanıdır; kullanıcının seçtiği kazanır
        form.ApplyShortcuts();
        Assert.Equal("sonraki", form.Shortcuts[Keys.Control | Keys.N].Id);
        Assert.Equal("sonraki", form.Shortcuts[Keys.B].Id);
        Assert.False(form.Shortcuts.ContainsKey(Keys.V));
        Assert.Equal("cal", form.Shortcuts[Keys.Z].Id);
        Assert.Equal([Keys.NumPad4], form.Commands["onceki"].Keys);
        ToolStripMenuItem next = Menus(form.MenuBar.Items).SelectMany(m => m.OfType<ToolStripMenuItem>()).First(i => i.Text == "&Sonraki");
        Assert.Equal("Ctrl+N", next.ShortcutKeyDisplayString);
        own.Clear();
        form.ApplyShortcuts();
        Assert.Equal("onceki", form.Shortcuts[Keys.Z].Id);
        Assert.All(form.Commands.Values, c => Assert.Equal(c.DefaultKeys, c.Keys));

        Assert.NotNull(KeyDialog.Problem(Keys.Tab, false));
        Assert.NotNull(KeyDialog.Problem(Keys.Shift | Keys.A, true));
        Assert.Null(KeyDialog.Problem(Keys.Control | Keys.Alt | Keys.Shift | Keys.A, true));
        Assert.Null(KeyDialog.Problem(Keys.Q, false));
        foreach (Keys keys in form.Shortcuts.Keys) Assert.Equal([keys], KeyText.Parse(KeyText.Format([keys])));
    });

    [Fact]
    public void Efekt_menusu_ve_kisayollari_ayari_degistirir() => WithForm(form =>
    {
        var said = new List<string>();
        form.Player.Say += (text, _) => said.Add(text);
        form.Shortcuts[Keys.Shift | Keys.B].Run();
        form.Shortcuts[Keys.Shift | Keys.Y].Run();
        form.Shortcuts[Keys.Shift | Keys.Y].Run();
        form.Shortcuts[Keys.Shift | Keys.M].Run();
        form.Shortcuts[Keys.Shift | Keys.E].Run();
        form.Shortcuts[Keys.Shift | Keys.I].Run();
        Assert.Equal((1, 2, true, "konusma"), (form.Player.Effects.Bass, form.Player.Effects.Echo, form.Player.Effects.Mono, form.Player.Effects.Equalizer));
        Assert.Equal(["Bas güçlendirme: hafif", "Yankı: kısa", "Yankı: orta", "Mono açık", "Ekolayzer: konuşma",
            "Ekolayzer: konuşma, Bas güçlendirme: hafif, Yankı: orta, Mono"], said);
        form.Shortcuts[Keys.Shift | Keys.K].Run();
        Assert.False(form.Player.Effects.AnyOn());
        foreach (Effect effect in Effect.All)
            for (int i = 0; i < effect.Levels.Length; i++) { effect.Set(form.Player.Effects, i); Assert.Equal(i, effect.Get(form.Player.Effects)); }
    });

    [Fact]
    public void Liste_satirlari_ayni_nesne_kalir_ki_ekran_okuyucu_okusun() => WithForm(form =>
    {
        form.Player.Playlist.Add([@"C:\yok\bir.mp3", @"C:\yok\iki.mp3"]);
        PlaylistView list = form.Controls.OfType<PlaylistView>().Single();
        list.Sync();
        Assert.Equal("iki", list.Items[1].Text);
        Assert.Same(list.Items[1], list.Items[1]);
        Assert.NotSame(list.Items[0], list.Items[1]);
    });

    [Fact]
    public void Alt_yarim_kalsa_da_sonraki_ilk_basista_menu_acilir() => WithForm(form =>
    {
        int opened = 0;
        form.MainMenuStrip!.MenuActivate += (_, _) => opened++;
        var key = new AltKey(form, form.MainMenuStrip, () => opened % 2 == 1);
        Control view = form.Controls.OfType<PlayerView>().Single();
        bool Send(int message, Keys code, long flags = 0)
        {
            var m = Message.Create(view.Handle, message, (nint)code, (nint)flags);
            return key.PreFilterMessage(ref m);
        }
        Assert.True(Send(0x104, Keys.Menu));                // Alt+Tab: bırakılış gelmez
        key.Forget();
        Assert.False(Send(0x105, Keys.Menu));
        Assert.True(Send(0x104, Keys.Menu));                // Alt+E: menü açılmaz
        Assert.False(Send(0x104, Keys.E));
        Assert.True(Send(0x105, Keys.Menu));
        Assert.Equal(0, opened);
        Assert.True(Send(0x104, Keys.Menu));
        Assert.True(Send(0x105, Keys.Menu));
        Assert.Equal(1, opened);
    });

    [Fact]
    public void Siraya_alinan_once_calar_sonra_liste_surer()
    {
        var list = new Playlist(new Random(1));
        list.Replace(["a.mp3", "b.mp3", "c.mp3", "d.mp3", "e.mp3"]);
        string Go() { int i = list.FindNext(true); if (i < 0) return "-"; list.SetCurrent(i); return list.Current!.Name; }
        Assert.Equal(1, list.ToggleQueue(3));
        Assert.Equal(2, list.ToggleQueue(4));
        Assert.Equal(3, list.ToggleQueue(2));
        Assert.Equal(0, list.ToggleQueue(2));
        Assert.Equal(["d", "e", "b", "c", "d"], Enumerable.Range(0, 5).Select(_ => Go()));

        // Sıradaki çalarken Z, araya girilen yere döner; tek parça tekrarı da sıradakine takılmaz.
        list.SetCurrent(0);
        list.ToggleQueue(3); Go();
        Assert.Equal(0, list.FindPrevious());
        list.Repeat = RepeatMode.One;
        Assert.Equal("a", Go());
        Assert.Equal("a", Go());
        list.Repeat = RepeatMode.Off;

        // Sıra varken kullanıcı başka parçaya giderse liste oradan sürer. Silinen parça sıradan da çıkar.
        list.ToggleQueue(3); list.ToggleQueue(4);
        list.Remove([3]);
        Assert.Equal("e", Go());
        list.SetCurrent(1);
        Assert.Equal("c", Go());

        list.Randomize();
        Assert.Equal((0, "c", 4), (list.CurrentIndex, list.Current!.Name, list.Count));
    }

    [Fact]
    public void Etiketteki_ad_kullanilir_ve_dosya_adiyla_da_aranir()
    {
        var track = new Track(@"C:\x\dosya 7.mp3");
        Assert.Equal("dosya 7", track.Name);
        track.TagName = "Sanatçı - Şarkı";
        Assert.Equal("Sanatçı - Şarkı", track.Name);
        Assert.Equal([0], TextSearch.Find([track], "şarkı"));
        Assert.Equal([0], TextSearch.Find([track], "dosya"));
    }

    [Fact]
    public void Son_acilan_yerler_kalinan_parcayla_saklanir()
    {
        var settings = new Settings();
        settings.RememberPlace(@"D:\Kitap");
        settings.RememberPlace(@"D:\Müzik");
        settings.RecentPlaces[1] = settings.RecentPlaces[1] with { Track = @"D:\Kitap\5.mp3" };
        settings.RememberPlace(@"d:\kitap"); // yeniden açılınca başa gelir, kalınan parça durur
        Assert.Equal([new RecentPlace(@"D:\Kitap", @"D:\Kitap\5.mp3"), new RecentPlace(@"D:\Müzik")], settings.RecentPlaces);
        Assert.Equal(0, Settings.TogglePin(settings.RecentPlaces, 1));
        for (int i = 0; i < 30; i++) settings.RememberPlace($@"D:\{i}");
        Assert.Equal(Settings.MaxRecentPlaces + 1, settings.RecentPlaces.Count);
        Assert.Equal(new RecentPlace(@"D:\Müzik", null, true), settings.RecentPlaces[0]);

        Assert.True(settings.RecentPlaces[0].MayContain(@"D:\müzik\a\1.mp3"));
        Assert.False(settings.RecentPlaces[0].MayContain(@"D:\Müzik 2\1.mp3"));
        Assert.True(new RecentPlace(@"E:\").MayContain(@"E:\1.mp3"));

        settings.RecentPlaces.Add(new RecentPlace("goreli"));
        string dir = Directory.CreateTempSubdirectory("dinlet").FullName;
        try
        {
            new Storage(dir).SaveSettings(settings);
            Assert.Equal(settings.RecentPlaces.SkipLast(1), new Storage(dir).LoadSettings().RecentPlaces);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Sabitlenen_baglanti_basta_kalir_ve_silinmez()
    {
        var settings = new Settings();
        settings.RememberLink("https://a.example/a", "A");
        settings.RememberLink("https://a.example/b", "B");
        Assert.Equal(0, Settings.TogglePin(settings.RecentLinks, 1));           // A sabitlendi
        for (int i = 0; i < 30; i++) settings.RememberLink($"https://a.example/{i}", $"{i}");
        Assert.Equal(Settings.MaxRecentLinks + 1, settings.RecentLinks.Count);
        Assert.Equal("A", settings.RecentLinks[0].Name);
        Assert.Equal("29", settings.RecentLinks[1].Name);

        Assert.Equal(1, Settings.TogglePin(settings.RecentLinks, 5));
        settings.RememberLink("https://a.example/a", "A yeni");
        Assert.Equal([("A yeni", true), ("25", true), ("29", false)], settings.RecentLinks.Take(3).Select(l => (l.Name!, l.Pinned)));
        string dir = Directory.CreateTempSubdirectory("dinlet").FullName;
        try
        {
            new Storage(dir).SaveSettings(settings);
            Assert.Equal(settings.RecentLinks, new Storage(dir).LoadSettings().RecentLinks);
        }
        finally { Directory.Delete(dir, true); }
        Assert.Equal(1, Settings.TogglePin(settings.RecentLinks, 0));           // A bırakıldı: öteki sabitin altına iner
        Assert.Equal(["25", "A yeni", "29"], settings.RecentLinks.Take(3).Select(l => l.Name!));
    }

    [Fact]
    public void Son_baglantilar_yenisi_basta_tekrarsiz_ve_en_cok_yirmi_tane_saklanir()
    {
        string dir = Directory.CreateTempSubdirectory("dinletbag").FullName;
        try
        {
            var settings = new Settings();
            for (int i = 0; i < 25; i++) settings.RememberLink($"https://a.example/{i}", $"Radyo {i}");
            settings.RememberLink("https://a.example/10", "Yeni ad");
            settings.RecentLinks.Add(new RecentLink("file:///C:/x.exe", "kotu"));
            new Storage(dir).SaveSettings(settings);
            List<RecentLink> links = new Storage(dir).LoadSettings().RecentLinks;
            Assert.Equal(20, links.Count);
            Assert.Equal(new RecentLink("https://a.example/10", "Yeni ad"), links[0]);
            Assert.Single(links, l => l.Address.EndsWith("/10"));
            Assert.All(links, l => Assert.StartsWith("https://", l.Address));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Pencere_kapatilinca_tercihe_gore_gizlenir_ya_da_kapanir() => WithForm(form =>
    {
        form.Player.Settings.ExplorerMenu = false; // sınama Windows kayıtlarına yazmasın
        form.Player.Settings.OpenWith = false;
        form.Player.Settings.AnnounceBackground = false;
        bool closed = false;
        form.FormClosed += (_, _) => closed = true;
        form.Opacity = 0;
        form.Show();
        form.Player.Settings.RunInBackground = true;
        form.Close();
        Assert.False(closed);
        Assert.False(form.Visible);
        var exit = form.MainMenuStrip!.Items.OfType<ToolStripMenuItem>().First().DropDownItems.OfType<ToolStripMenuItem>().Last();
        Assert.Equal("&Çıkış", exit.Text);
        form.Show();
        exit.PerformClick();
        Assert.True(closed);
    });

    [Fact]
    public void Yedek_ayarlari_geri_getirir_yer_imlerini_ekler_windows_kayitlarina_dokunmaz() => WithForm(form =>
    {
        string file = Path.GetTempFileName();
        try
        {
            Settings own = form.Player.Settings;
            own.VolumeStep = 10; own.Balance = 20; own.RunInBackground = true; own.Shortcuts["cal"] = ["N, Control"]; own.ExplorerMenu = true;
            form.Player.Bookmarks.Add(new Bookmark(@"C:\a.mp3", "a", "bir", 5));
            own.RememberPlace(@"C:\Kitap");
            var places = new Positions([new SavedPosition(@"C:\a.mp3", 100, DateTime.UtcNow)]);
            Backup.Create(form.Player.Bookmarks, own, places).Save(file);
            own.RecentPlaces.Clear();

            own.VolumeStep = 2; own.Balance = 0; own.RunInBackground = false; own.Shortcuts = []; own.ExplorerMenu = false;
            form.Player.Bookmarks.Add(new Bookmark(@"C:\a.mp3", "a", "iki", 9));
            form.RestoreBackup(Backup.Load(file));
            Assert.Equal((10, 20, true, false), (own.VolumeStep, own.Balance, own.RunInBackground, own.ExplorerMenu));
            Assert.Equal("cal", form.Shortcuts[Keys.Control | Keys.N].Id);
            Assert.Equal(["bir", "iki"], form.Player.Bookmarks.Items.Select(b => b.Name));

            foreach (string bad in new[] { "", "[]", "{}", "{\"Program\":\"Dinlet\"}", "{\"Program\":\"Baska\",\"Bookmarks\":[]}", "\0\0bozuk" })
            {
                File.WriteAllText(file, bad);
                Assert.Throws<InvalidDataException>(() => Backup.Load(file));
            }
            // Eksik ve bozuk girdiler programı düşürmez, atlanır.
            File.WriteAllText(file, "{\"Program\":\"Dinlet\",\"Bookmarks\":[null,{\"Path\":\"\"},{\"Path\":\"C:\\\\b.mp3\",\"Track\":\"b\",\"Name\":\"uc\",\"Seconds\":3}]}");
            Assert.Equal(1, form.Player.Restore(Backup.Load(file)));

            Assert.Equal([1, 3, 1], form.Player.Leftovers().Select(l => l.Count));
            foreach (Leftover item in form.Player.Leftovers()) item.Clear();
            Assert.True(form.Player.SaveCleaned());
            Assert.Empty(form.Player.Leftovers());
            Assert.Equal(10, own.VolumeStep); // tercihler kalır
        }
        finally { File.Delete(file); }
    });

    [Fact]
    public void Kullanilamayan_menu_ogesi_secilir_ama_calismaz() => WithForm(_ =>
    {
        int runs = 0;
        using var menu = new ContextMenuStrip();
        var item = new CommandMenuItem("Deneme", (_, _) => runs++) { Enabled = false };
        menu.Items.Add(item);
        Assert.False(item.Usable);
        item.PerformClick();
        item.Select();
        Assert.True(item.Selected);
        Assert.True(item.AccessibilityObject.State.HasFlag(AccessibleStates.Unavailable));
        item.PerformClick();
        Assert.Equal(0, runs);
        item.Enabled = true;
        item.PerformClick();
        Assert.Equal(1, runs);
    });

    [Theory]
    [InlineData("Bir.\n\nİki", "Bir. İki")]
    [InlineData("Silinsin mi?\n\nListe, 3 tane\nYer imi\n\nGeri alınamaz.", "Silinsin mi? Liste, 3 tane, Yer imi, Geri alınamaz.")]
    public void Uyari_metni_tek_satirda_okunur(string text, string spoken) => Assert.Equal(spoken, DialogBase.OneLine(text));

    /// <summary>Windows'un hazır kutusundaki metin her ekran okuyucu ayarında okunmuyor; Dinlet'te hiç kullanılmamalı.</summary>
    [Fact]
    public void Hazir_uyari_kutusu_kullanilmaz()
    {
        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "Dinlet.slnx"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        foreach (string file in Directory.GetFiles(Path.Combine(root, "src", "Dinlet"), "*.cs"))
            Assert.DoesNotContain("MessageBox.Show", File.ReadAllText(file));
    }

    [Fact]
    public void Geri_bildirim_adresi_kisisel_bilgi_tasimaz()
    {
        string address = Uri.UnescapeDataString(MainForm.FeedbackAddress());
        Assert.StartsWith("https://github.com/ersalih51/dinlet/issues/new?", address);
        Assert.Contains(", Windows 10.0", address);
        Assert.DoesNotContain(@"\" + Environment.UserName, address, StringComparison.Ordinal);
        Assert.DoesNotContain(Environment.MachineName, address);
    }

    [Fact]
    public void Windows_kayitlari_yazilir_ve_iz_birakmadan_kalkar()
    {
        string root = @"Software\DinletTest" + Guid.NewGuid().ToString("N");
        string folder = Directory.CreateTempSubdirectory("dinletkabuk").FullName;
        try
        {
            var windows = new WindowsIntegration(@"D:\Program klasörü\Dinlet.exe", folder, root);
            Assert.False(windows.IsMenuCurrent);
            // Eski sürümün kayıtları yenilenirken silinmeli
            Registry.CurrentUser.CreateSubKey(root + @"\Classes\Directory\shell\Dinlet.Ekle").Dispose();
            windows.InstallMenu();
            windows.InstallOpenWith();
            Assert.True(windows.IsMenuCurrent);
            Assert.True(windows.IsOpenWithCurrent);
            Assert.False(new WindowsIntegration(@"C:\başka\Dinlet.exe", folder, root).IsMenuCurrent);
            using (RegistryKey shell = Registry.CurrentUser.OpenSubKey(root + @"\Classes\Directory\shell")!)
                Assert.Equal(["Dinlet.1Yurut", "Dinlet.2Ekle"], shell.GetSubKeyNames());
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(root + @"\Classes\SystemFileAssociations\.mp3\shell\Dinlet.2Ekle\command")!)
                Assert.Equal("\"D:\\Program klasörü\\Dinlet.exe\" --ekle \"%1\"", key.GetValue(null));
            Assert.Single(Directory.GetFiles(folder, "*.dll"));
            windows.RemoveMenu();
            windows.RemoveOpenWith();
            string[] values = [];
            void Walk(string path)
            {
                using RegistryKey key = Registry.CurrentUser.OpenSubKey(path)!;
                values = [.. values, .. key.GetValueNames().Select(v => path + ":" + v)];
                foreach (string sub in key.GetSubKeyNames()) { Assert.DoesNotContain("Dinlet", sub); Walk(path + "\\" + sub); }
            }
            Walk(root);
            Assert.Empty(values);

            // Kaldırma: Windows'un Dinlet için tuttukları da gider, başka programlarınki kalır.
            windows.InstallMenu();
            windows.InstallOpenWith();
            const string exts = @"\Microsoft\Windows\CurrentVersion\Explorer\FileExts\";
            void Set(string path, string value, string data) { using RegistryKey k = Registry.CurrentUser.CreateSubKey(root + path); k.SetValue(value, data); }
            Set(exts + @".mp3\UserChoice", "ProgId", "Dinlet.Ses.mp3");
            Set(exts + @".wav\UserChoice", "ProgId", "Baska.wav");
            Set(exts + @".mp3\OpenWithList", "a", "Dinlet.exe");
            Set(exts + @".mp3\OpenWithList", "b", "baska.exe");
            Set(exts + @".mp3\OpenWithList", "MRUList", "ab");
            Set(@"\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache", @"C:\Program Files\Dinlet\Dinlet.exe.FriendlyAppName", "Dinlet");
            Set(@"\Classes\.flac", "", "baska");
            Assert.False(windows.StartsWithWindows);
            windows.StartsWithWindows = true;
            Assert.True(windows.StartsWithWindows);
            const string approved = @"\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(root + approved)) k.SetValue("Dinlet", new byte[] { 3, 0, 0, 0 }); // Görev Yöneticisi'nden kapatıldı
            Assert.False(windows.StartsWithWindows);
            windows.StartsWithWindows = true;
            new WindowsIntegration(@"C:\yeni\Dinlet.exe", folder, root).KeepStartCurrent();
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(root + @"\Microsoft\Windows\CurrentVersion\Run")!)
                Assert.Equal("\"C:\\yeni\\Dinlet.exe\" --baslangic", k.GetValue("Dinlet"));
            Assert.False(windows.UsesClassicMenu);
            windows.UsesClassicMenu = true;
            Assert.True(windows.UsesClassicMenu);
            windows.RemoveEverything();
            Assert.False(windows.UsesClassicMenu); // Dinlet açmıştı, geri alır
            values = [];
            Walk(root);
            Assert.Equal(4, values.Length); // .wav seçimi, "b", MRUList, .flac
            using (RegistryKey list = Registry.CurrentUser.OpenSubKey(root + exts + @".mp3\OpenWithList")!) Assert.Equal("b", list.GetValue("MRUList"));
            Assert.Null(Registry.CurrentUser.OpenSubKey(root + exts + @".mp3\UserChoice"));
            Assert.Null(Registry.CurrentUser.OpenSubKey(root + @"\Classes\.mp3"));

            // Klasik menüyü başka program açtıysa Dinlet onu görür ama kaldırılırken dokunmaz.
            Registry.CurrentUser.CreateSubKey(root + @"\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32").Dispose();
            Assert.True(windows.UsesClassicMenu);
            windows.RemoveEverything();
            Assert.True(windows.UsesClassicMenu);

            File.WriteAllText(Path.Combine(folder, "ayarlar.json"), "{}");
            Removal.RemoveFolder(folder, withData: false);
            Assert.Equal(["ayarlar.json"], Directory.GetFiles(folder).Select(Path.GetFileName));
            Removal.RemoveFolder(folder, withData: true);
            Assert.False(Directory.Exists(folder));
            Directory.CreateDirectory(folder);
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(root, false); Directory.Delete(folder, true); }
    }
}
