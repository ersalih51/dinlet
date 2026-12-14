using System.Media;

namespace Dinlet;

/// <summary>
/// Dinlet'in bütün soruları ve uyarıları. Windows'un hazır kutusunda metin, ekran okuyucuda "nesne açıklamaları" kapalıysa
/// hiç okunmuyor; yalnızca düğme duyuluyor. Burada metin, pencere açılınca odaktaki düğmenin adında söylenir.
/// </summary>
internal sealed class MessageDialog : DialogBase
{
    private const int TextWidth = 500, MostText = 420;

    private MessageDialog(string text, string title, bool question, bool no) : base(title, new Size(TextWidth + 32, 120), false)
    {
        TextBox body = Message(text);
        float scale = DeviceDpi / 96f;
        int wanted = (int)(TextRenderer.MeasureText(text, Font, new Size((int)((TextWidth - 12) * scale), 0),
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height / scale) + 8;
        if (wanted > MostText) body.ScrollBars = ScrollBars.Vertical;
        ClientSize = new Size(TextWidth + 32, Math.Min(wanted, MostText) + 32 + 54);

        Button accept = Theme.DialogButton(question ? "&Evet" : "Tamam", question ? DialogResult.Yes : DialogResult.OK);
        Button? refuse = question ? Theme.DialogButton("&Hayır", DialogResult.No) : null;
        FlowLayoutPanel buttons = ButtonRow(refuse is null ? [accept] : [accept, refuse]);
        Controls.AddRange([body, buttons]);
        body.TabIndex = 0; buttons.TabIndex = 1;
        CancelButton = refuse ?? accept;
        Button first = no && refuse is not null ? refuse : accept;
        ActiveControl = first;
        SayOnOpen(first, text);
    }

    /// <summary>Uyarıda Tamam'dan sonra da ana pencereye dönülür; sorunun Evet'i ise kendi sonucunu söyler.</summary>
    protected override bool AnnounceWhenAccepted => CancelButton is Button { DialogResult: DialogResult.OK };

    /// <param name="no">Doğruysa odak Hayır düğmesinde başlar; geri alınamayan işlerde.</param>
    public static bool Ask(Form? owner, string text, string title, bool no = false) => Open(owner, text, title, true, no) == DialogResult.Yes;

    public static void Warn(Form? owner, string text, string title)
    {
        SystemSounds.Exclamation.Play();
        Tell(owner, text, title);
    }

    public static void Tell(Form? owner, string text, string title) => Open(owner, text, title, false, false);

    private static DialogResult Open(Form? owner, string text, string title, bool question, bool no)
    {
        using var dialog = new MessageDialog(text, title, question, no);
        if (owner is { Visible: true }) return dialog.ShowDialog(owner);
        // Arkasında Dinlet penceresi yok: kendisi öne gelmeli ve görev çubuğunda bulunmalı.
        dialog.StartPosition = FormStartPosition.CenterScreen;
        dialog.ShowInTaskbar = dialog.TopMost = true;
        dialog.Shown += (_, _) => { ClassicMenu.BringToFront(dialog.Handle); dialog.Activate(); };
        return dialog.ShowDialog();
    }
}
