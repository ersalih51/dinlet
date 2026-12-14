namespace Dinlet;

/// <summary>Kısayolu değiştirilebilen bir işlev.</summary>
internal sealed class ShortcutEntry(string id, string name, Keys[] defaults, Keys[] keys)
{
    public string Id => id;
    public string Name => name;
    public Keys[] Defaults => defaults;
    public Keys[] Keys { get; set; } = keys;

    public override string ToString() => $"{name}: {(Keys.Length == 0 ? "kısayol yok" : KeyText.Describe(Keys))}";
}

/// <summary>
/// Kısayolları özelleştirme. Oklarla işlev seçilir, Enter yeni tuşu sorar, Delete kısayolu kaldırır.
/// Her değişiklik hemen geçerli olur.
/// </summary>
internal sealed class ShortcutsDialog : DialogBase
{
    private readonly ShortcutEntry[] _entries;
    private readonly Action _changed;
    private readonly bool _global;
    private readonly ListBox _list = new()
    {
        AccessibleName = "İşlevler",
        Dock = DockStyle.Fill,
        IntegralHeight = false,
        BorderStyle = BorderStyle.FixedSingle,
        Margin = new Padding(0, 0, 0, 10),
    };

    /// <param name="global">Başka pencereler öndeyken de çalışacak kısayollar; bunlarda Ctrl, Alt ya da Shift'ten ikisi aranır.</param>
    /// <param name="changed">Her değişiklikten sonra çağrılır.</param>
    public ShortcutsDialog(string title, ShortcutEntry[] entries, bool global, Action changed) : base(title, new Size(700, 520), true)
    {
        _entries = entries;
        _global = global;
        _changed = changed;
        Theme.StyleInput(_list);
        Theme.DarkScrollBars(_list);
        _list.Items.AddRange(entries);
        _list.SelectedIndex = 0;

        Button change = Theme.DialogButton("&Değiştir..."), add = Theme.DialogButton("&Ek kısayol..."), remove = Theme.DialogButton("&Sil"),
            reset = Theme.DialogButton("&Varsayılan"), all = Theme.DialogButton("&Hepsini sıfırla..."), close = Theme.DialogButton("Kapa&t", DialogResult.Cancel);
        reset.AccessibleName = "Varsayılana döndür";
        change.Click += (_, _) => Ask(replace: true);
        add.Click += (_, _) => Ask(replace: false);
        remove.Click += (_, _) => Remove();
        reset.Click += (_, _) => Reset();
        all.Click += (_, _) => ResetAll();
        _list.DoubleClick += (_, _) => Ask(replace: true);
        _list.KeyDown += (_, e) =>
        {
            if (e.KeyData != Keys.Delete) return;
            e.Handled = true;
            Remove();
        };
        TableLayoutPanel body = Stack(_list);
        FlowLayoutPanel buttons = ButtonRow(change, add, remove, reset, all, close);
        Controls.AddRange([body, buttons]);
        body.TabIndex = 0; buttons.TabIndex = 1;
        AcceptButton = change;
        CancelButton = close;
        ActiveControl = _list;
    }

    private ShortcutEntry Selected => _entries[_list.SelectedIndex];

    private void Ask(bool replace)
    {
        ShortcutEntry entry = Selected;
        using var dialog = new KeyDialog(entry.Name, _global);
        if (dialog.ShowDialog(this) == DialogResult.OK && Claim(entry, dialog.Pressed))
        {
            // Değiştirme yalnızca menüde yazan ilk kısayolu değiştirir; sayısal tuşlar gibi ötekiler kalır.
            entry.Keys = [dialog.Pressed, .. (replace ? entry.Keys.Skip(1) : entry.Keys).Where(k => k != dialog.Pressed)];
            if (!replace && entry.Keys.Length > 1) entry.Keys = [.. entry.Keys.Skip(1), entry.Keys[0]];
            Refill();
        }
        _list.Focus();
    }

    /// <summary>Tuş başka bir işlevdeyse sorar; kabul edilirse ondan alır.</summary>
    private bool Claim(ShortcutEntry entry, Keys key)
    {
        if (_entries.FirstOrDefault(e => e != entry && e.Keys.Contains(key)) is not { } other) return true;
        if (MessageBox.Show(this, $"{KeyText.Describe(key)} şu anda \"{other.Name}\" işlevinin kısayolu. \"{entry.Name}\" işlevine verilsin mi?",
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
        other.Keys = [.. other.Keys.Where(k => k != key)];
        return true;
    }

    private void Remove()
    {
        Selected.Keys = [];
        Refill(); // satır "kısayol yok" diye yeniden okunur; ayrıca söylemeye gerek yok
        _list.Focus();
    }

    private void Reset()
    {
        ShortcutEntry entry = Selected;
        foreach (Keys key in entry.Defaults) if (!Claim(entry, key)) { _list.Focus(); return; }
        entry.Keys = entry.Defaults;
        Refill();
        _list.Focus();
    }

    private void ResetAll()
    {
        if (MessageBox.Show(this, "Bütün kısayollar ilk haline dönsün mü?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes)
        {
            foreach (ShortcutEntry entry in _entries) entry.Keys = entry.Defaults;
            Refill();
        }
        _list.Focus();
    }

    private void Refill()
    {
        _changed();
        int index = _list.SelectedIndex;
        _list.BeginUpdate();
        _list.Items.Clear();
        _list.Items.AddRange(_entries);
        _list.SelectedIndex = index;
        _list.EndUpdate();
    }
}

/// <summary>Yeni kısayolu bekler. Basılan ilk uygun tuş kabul edilir ve pencere kapanır; Escape vazgeçer.</summary>
internal sealed class KeyDialog : DialogBase
{
    private readonly bool _global;

    public KeyDialog(string name, bool global) : base(name, new Size(460, 110), false)
    {
        _global = global;
        var box = new TextBox
        {
            ReadOnly = true,
            Text = "Yeni kısayola basın",
            AccessibleName = "Yeni kısayola basın, vazgeçmek için Escape",
            Dock = DockStyle.Top,
            Margin = Padding.Empty,
        };
        Theme.StyleInput(box);
        TableLayoutPanel body = Stack(box, new Label { Text = "Vazgeçmek için Escape", ForeColor = Theme.Muted, AutoSize = true, Margin = new Padding(0, 12, 0, 0) });
        Controls.Add(body);
        Shown += (_, _) => box.Select(0, 0);
    }

    public Keys Pressed { get; private set; }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        Keys code = keyData & Keys.KeyCode;
        // Pencereyi açan Enter hâlâ basılıysa onu sayma. Tek başına Ctrl, Alt, Shift henüz kısayol değildir.
        bool held = (msg.LParam.ToInt64() & 0x40000000) != 0;
        if (held || code is Keys.ControlKey or Keys.ShiftKey or Keys.Menu) return true;
        if (keyData == Keys.Escape) { DialogResult = DialogResult.Cancel; return true; }
        if (Problem(keyData, _global) is { } problem) { Announcer.Say(this, problem, true); return true; }
        Pressed = keyData;
        DialogResult = DialogResult.OK;
        return true;
    }

    /// <summary>Kısayol olamayacak tuşlar: Windows'un, ekran okuyucunun ve pencerelerin kendi kullandıkları.</summary>
    internal static string? Problem(Keys keys, bool global)
    {
        Keys code = keys & Keys.KeyCode;
        int modifiers = (keys.HasFlag(Keys.Control) ? 1 : 0) + (keys.HasFlag(Keys.Alt) ? 1 : 0) + (keys.HasFlag(Keys.Shift) ? 1 : 0);
        if (code is Keys.Tab or Keys.Escape or Keys.F10 or Keys.Apps or Keys.LWin or Keys.RWin or Keys.CapsLock or Keys.NumLock or Keys.Scroll
                or Keys.Insert or Keys.PrintScreen or Keys.Packet or Keys.ProcessKey or Keys.None
            || keys == (Keys.Alt | Keys.F4) || keys == (Keys.Alt | Keys.Space))
            return "Bu tuş kullanılamaz, başka bir tuşa basın";
        // Tek tuş ya da Shift ile harf, bütün programlarda yazı yazmayı bozar.
        if (global && modifiers < 2 && code is not (>= Keys.BrowserBack and <= Keys.LaunchApplication2))
            return "Genel kısayolda Ctrl, Alt ve Shift tuşlarından en az ikisi olmalı";
        return null;
    }
}
