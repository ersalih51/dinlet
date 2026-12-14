using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace Dinlet;

/// <summary>
/// Başlıklı uzun metin: kılavuz ve kısayol listesi. Metin web sayfası olarak gösterilir; böylece ekran okuyucu başlıkları
/// gerçek başlık olarak tanır ve H, 1, 2, 3 tuşlarıyla aralarında gezdirir. Windows'un kendi sayfa göstericisi kullanılır;
/// yalnızca Dinlet'in kendi metni gösterilir, sayfa hiçbir adrese gidemez.
/// </summary>
internal sealed class PageDialog : DialogBase
{
    private readonly Page _page = new()
    {
        Dock = DockStyle.Fill,
        ScriptErrorsSuppressed = true,
        IsWebBrowserContextMenuEnabled = false,
        WebBrowserShortcutsEnabled = false,
        AllowWebBrowserDrop = false,
        // Odak metne geçerken bu kutudan geçer. NVDA adsız bir kutuda "pano" der; görünmez bir ad onu susturur (bkz. PlayerView).
        AccessibleName = "\0",
        AccessibleRole = AccessibleRole.Pane,
    };
    private readonly TaskCompletionSource _ready = new();
    private readonly System.Windows.Forms.Timer _focusAgain = new() { Interval = 250 };

    /// <param name="text">Her satırı bir paragraf olan metin; # işaretleri başlık, - işareti liste öğesidir.</param>
    public PageDialog(string title, string text) : base(title, new Size(760, 600), true)
    {
        Button close = Theme.DialogButton("Kapa&t", DialogResult.Cancel);
        FlowLayoutPanel buttons = ButtonRow(close);
        Controls.AddRange([_page, buttons]);
        _page.TabIndex = 0; buttons.TabIndex = 1;
        CancelButton = close;
        _page.DocumentCompleted += (_, _) =>
        {
            // İlk bildirim, metin yerleşmeden önceki boş sayfa için de gelebilir.
            if (_page.Document?.GetElementsByTagName("h1").Count is not > 0) return;
            _page.AllowNavigation = false;
            _ready.TrySetResult();
        };
        // Odak kutunun kendisinde kalmasın; ekran okuyucu ancak metnin içindeyken sayfayı gezdirir.
        _page.GotFocus += (_, _) => EnterText();
        _page.PreviewKeyDown += (_, e) =>
        {
            if (e.KeyData == (Keys.Control | Keys.C)) _page.Document?.ExecCommand("Copy", false, null!);
            else if (e.KeyData == (Keys.Control | Keys.A)) _page.Document?.ExecCommand("SelectAll", false, null!);
        };
        _focusAgain.Tick += (_, _) => { _focusAgain.Stop(); RepeatFocus(); };
        Shown += (_, _) => _focusAgain.Start();
        _page.DocumentText = ToHtml(title, text, DeviceDpi / 96.0);
    }

    /// <summary>
    /// Sayfa hazır olunca biter; pencere ondan önce gösterilmemeli. NVDA sayfayı odak geldiği anda belleğine alır:
    /// odak boş ya da yarım sayfaya gelirse metni değil, yalnızca pencerenin adını okur ve öyle kalır.
    /// </summary>
    public Task Ready => Task.WhenAny(_ready.Task, Task.Delay(5000));

    private void EnterText()
    {
        if (!IsDisposed && _page.ContainsFocus) _page.Document?.Body?.Focus();
    }

    /// <summary>
    /// Pencere öne gelirken oluşan odak olayını NVDA eleyebilir: sayfa o anda henüz odaklı görünmez. Olay pencere yerleşince
    /// bir kez daha bildirilir; ilkini almış olan NVDA aynı nesnenin ikinci olayını kendisi ayıklar.
    /// </summary>
    private void RepeatFocus()
    {
        if (!IsDisposed && _page.ContainsFocus) NotifyWinEvent(0x8005, GetFocus(), -4, 0); // EVENT_OBJECT_FOCUS, OBJID_CLIENT
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _focusAgain.Dispose();
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")]
    private static extern void NotifyWinEvent(uint type, nint window, int objectId, int childId);

    [DllImport("user32.dll")]
    private static extern nint GetFocus();

    /// <summary>
    /// Sayfa göstericisi Alt+F4'ü kendine alıp yok sayar; pencereye burada iletilir. Kutu ekran okuyucuya yalnızca MSAA ile
    /// tanıtılır: UI Automation yolunda susturucu ad kayboluyor ve NVDA yine "pano" diyordu. Sayfanın kendisi etkilenmez.
    /// </summary>
    private sealed class Page : WebBrowser
    {
        private const int WM_SYSKEYDOWN = 0x104, WM_GETOBJECT = 0x3D, UiaRootObjectId = -25;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_GETOBJECT && (int)m.LParam == UiaRootObjectId) { m.Result = 0; return; }
            base.WndProc(ref m);
        }

        public override bool PreProcessMessage(ref Message msg)
        {
            if (msg.Msg != WM_SYSKEYDOWN || (Keys)(int)msg.WParam != Keys.F4) return base.PreProcessMessage(ref msg);
            FindForm()?.Close();
            return true;
        }
    }

    internal static string ToHtml(string title, string text, double scale = 1)
    {
        var body = new StringBuilder();
        bool inList = false;
        foreach (string line in text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            bool item = line.StartsWith("- ", StringComparison.Ordinal);
            if (item != inList) body.Append(item ? "<ul>\n" : "</ul>\n");
            inList = item;
            int level = line.TakeWhile(c => c == '#').Count();
            string tag = item ? "li" : level is >= 1 and <= 3 ? $"h{level}" : "p";
            string words = item ? line[2..] : tag[0] == 'h' ? line[level..].Trim() : line;
            body.Append($"<{tag}>{WebUtility.HtmlEncode(words)}</{tag}>\n");
        }
        if (inList) body.Append("</ul>\n");

        string Px(double pixels) => FormattableString.Invariant($"{pixels * scale:0.#}px");
        return $$"""
            <!DOCTYPE html>
            <html lang="tr"><head><meta http-equiv="X-UA-Compatible" content="IE=edge"><meta charset="utf-8">
            <title>{{WebUtility.HtmlEncode(title)}}</title>
            <style>
            html { scrollbar-face-color: {{Css(Theme.Raised)}}; scrollbar-track-color: {{Css(Theme.Back)}}; scrollbar-arrow-color: {{Css(Theme.Muted)}}; scrollbar-shadow-color: {{Css(Theme.Back)}}; scrollbar-highlight-color: {{Css(Theme.Back)}}; }
            body { margin: 0; padding: {{Px(8)}} {{Px(20)}}; background: {{Css(Theme.Back)}}; color: {{Css(Theme.Text)}}; font-family: "Segoe UI", sans-serif; font-size: {{Px(16)}}; line-height: 1.55; outline: none; }
            h1, h2, h3 { font-weight: 600; line-height: 1.3; margin: {{Px(22)}} 0 {{Px(8)}}; }
            h1 { font-size: {{Px(25)}}; color: {{Css(Theme.Accent)}}; margin-top: {{Px(34)}}; }
            h1:first-child { margin-top: {{Px(6)}}; }
            h2 { font-size: {{Px(19)}}; }
            h3 { font-size: {{Px(16)}}; color: {{Css(Theme.Muted)}}; }
            p, ul { margin: 0 0 {{Px(10)}}; }
            ul { padding: 0 0 0 {{Px(16)}}; list-style: none; }
            li { margin: 0 0 {{Px(4)}}; }
            </style></head><body>
            {{body}}</body></html>
            """;
    }

    private static string Css(Color color) => $"#{color.R:x2}{color.G:x2}{color.B:x2}";
}
