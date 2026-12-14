namespace Dinlet;

/// <summary>Dinlet'in biriktirdiği bir bilgi türü: adı, kaç tane olduğu ve nasıl silineceği.</summary>
internal sealed record Leftover(string Text, int Count, int Pinned, Action Clear);

/// <summary>Temizle: hangi bilgilerin silineceği tek tek işaretlenir. Hiçbiri hazır işaretli gelmez.</summary>
internal sealed class CleanDialog : DialogBase
{
    private readonly List<(CheckBox Box, Leftover Item)> _rows = [];

    public CleanDialog(IReadOnlyList<Leftover> items) : base("Temizle", new Size(560, 130 + items.Count * 34), false)
    {
        foreach (Leftover item in items)
        {
            string text = $"{item.Text}, {item.Count} tane" + (item.Pinned > 0 ? $", {item.Pinned} sabitlenmiş" : "");
            _rows.Add((new CheckBox { Text = text, AutoSize = true, Margin = new Padding(0, 0, 0, 10) }, item));
        }
        TableLayoutPanel body = Stack([.. _rows.Select(r => (Control)r.Box)]);
        Button clean = Theme.DialogButton("&Temizle"), cancel = Theme.DialogButton("Va&zgeç", DialogResult.Cancel);
        clean.Click += (_, _) => Confirm();
        FlowLayoutPanel buttons = ButtonRow(clean, cancel);
        Controls.AddRange([body, buttons]);
        body.TabIndex = 0; buttons.TabIndex = 1;
        AcceptButton = clean;
        CancelButton = cancel;
        ActiveControl = _rows[0].Box;
    }

    public IEnumerable<Leftover> Chosen => _rows.Where(r => r.Box.Checked).Select(r => r.Item);

    private void Confirm()
    {
        if (!Chosen.Any())
        {
            Announcer.Say(this, "Önce silinecekleri boşluk tuşuyla işaretleyin", true);
            _rows[0].Box.Focus();
            return;
        }
        string list = string.Join('\n', _rows.Where(r => r.Box.Checked).Select(r => r.Box.Text.Replace("&&", "&")));
        if (MessageBox.Show(this, $"Şunlar silinsin mi?\n\n{list}\n\nBu işlem geri alınamaz. Ses dosyalarınıza dokunulmaz.", Text,
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes) DialogResult = DialogResult.OK;
    }
}
