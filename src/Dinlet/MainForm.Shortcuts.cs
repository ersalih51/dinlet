namespace Dinlet;

/// <summary>Kısayolların kullanıcıya göre değişmesi ve başka pencereler öndeyken çalışan genel kısayollar.</summary>
internal sealed partial class MainForm
{
    /// <summary>
    /// Genel kısayollar: Winamp harfleri, Ctrl+Alt+Shift ile. Ctrl+Alt+oklar NVDA'nın tablo gezinmesidir, Ctrl+Alt+harf ise
    /// Türkçe klavyede @, € gibi işaretleri yazar; ikisine de dokunulmaz.
    /// </summary>
    private static readonly (string Command, Keys Key)[] GlobalDefaults =
    [
        ("onceki", Keys.Z), ("cal", Keys.X), ("duraklat", Keys.C), ("durdur", Keys.V), ("sonraki", Keys.B),
        ("ses-ac", Keys.Up), ("ses-kis", Keys.Down), ("ileri-5sn", Keys.Right), ("geri-5sn", Keys.Left),
    ];

    private readonly List<(ToolStripMenuItem Item, Command Command)> _commandItems = [];
    private GlobalHotKeys? _global;

    // ---- Pencere içindeki kısayollar ----

    /// <summary>Kullanıcının seçtiği kısayolları işler; tuş tablosunu ve menü yazılarını yeniler.</summary>
    internal void ApplyShortcuts()
    {
        _shortcuts.Clear();
        Dictionary<string, string[]> own = _player.Settings.Shortcuts;
        // Önce kullanıcının seçtikleri: sonraki sürümde eklenen bir varsayılan onların yerini almasın.
        foreach (Command command in _commands.Values.OrderBy(c => own.ContainsKey(c.Id) ? 0 : 1))
        {
            Keys[] wanted = own.TryGetValue(command.Id, out string[]? saved) ? KeyText.Parse(saved) : command.DefaultKeys;
            command.Keys = [.. wanted.Where(key => _shortcuts.TryAdd(key, command))];
        }
        foreach ((ToolStripMenuItem item, Command command) in _commandItems)
            item.ShortcutKeyDisplayString = command.Keys.Length > 0 ? KeyText.Describe(command.Keys[0]) : "";
    }

    private void EditShortcuts()
    {
        ShortcutEntry[] entries = [.. _commands.Values.Select(c => new ShortcutEntry(c.Id, c.ListName, c.DefaultKeys, c.Keys))];
        Edit("Kısayolları özelleştir", entries, _player.Settings.Shortcuts, global: false, ApplyShortcuts);
    }

    // ---- Genel kısayollar ----

    private ShortcutEntry[] GlobalEntries() =>
    [
        .. GlobalDefaults.Select(g => Entry(g.Command, _commands[g.Command].ListName, g.Key)),
        Entry("one-getir", "Dinlet'i öne getir", Keys.D),
    ];

    private ShortcutEntry Entry(string id, string name, Keys key)
    {
        Keys[] defaults = [Ctrl | Alt | Shift | key];
        return new(id, name, defaults, _player.Settings.GlobalShortcuts.TryGetValue(id, out string[]? saved) ? KeyText.Parse(saved) : defaults);
    }

    private void EditGlobalShortcuts() =>
        Edit("Genel kısayolları özelleştir", GlobalEntries(), _player.Settings.GlobalShortcuts, global: true, () => { });

    private void Edit(string title, ShortcutEntry[] entries, Dictionary<string, string[]> saved, bool global, Action changed)
    {
        // Yeni tuş sorulurken genel kısayollar araya girmesin.
        _global?.Clear();
        using (var dialog = new ShortcutsDialog(title, entries, global, () =>
        {
            foreach (ShortcutEntry e in entries)
                if (e.Keys.SequenceEqual(e.Defaults)) saved.Remove(e.Id); else saved[e.Id] = KeyText.Format(e.Keys);
            changed();
        })) dialog.ShowDialog(ActiveForm ?? this);
        _player.Save();
        ApplyGlobalKeys(tell: global);
    }

    /// <param name="tell">Başka programın kullandığı tuşlar varsa kullanıcıya bildir.</param>
    private void ApplyGlobalKeys(bool tell)
    {
        _global ??= new GlobalHotKeys(Handle);
        _global.Clear();
        var taken = new List<string>();
        if (_player.Settings.GlobalKeys)
            foreach (ShortcutEntry entry in GlobalEntries())
            {
                Command? command = _commands.GetValueOrDefault(entry.Id);
                foreach (Keys key in entry.Keys)
                    if (!_global.Register(key, command?.Run ?? BringToFrontNow, command?.Repeats == true))
                        taken.Add($"{entry.Name}: {KeyText.Describe(key)}");
            }
        if (_player.Settings.MediaKeys)
        {
            Action stop = () => _player.Stop();
            foreach ((Keys key, Action run) in new[] { (Keys.MediaPlayPause, _player.PlayOrPause), (Keys.MediaNextTrack, _player.Next),
                (Keys.MediaPreviousTrack, _player.Previous), (Keys.MediaStop, stop) })
                if (!_global.Register(key, run, false)) taken.Add("Klavyedeki " + KeyText.Describe(key).ToLower());
        }
        if (!tell || taken.Count == 0) return;
        MessageBox.Show(ActiveForm ?? this, "Şu genel kısayolları başka bir program kullanıyor:\n" + string.Join('\n', taken)
            + "\n\nGenel kısayolları özelleştirerek başka tuşlar seçebilirsiniz.", "Dinlet", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void OnGlobalKey(int id)
    {
        if (_global?.Find(id) is not { } hit) return;
        // Dinlet öndeyken aynı tuş pencerenin kendi kısayoluysa o çalışır (örneğin 10 dakikalık sarma).
        if (ActiveForm == this && !_menuOpen && _shortcuts.TryGetValue(hit.Keys, out Command? own)) own.Run(); else hit.Run();
    }
}
