using System.Windows.Forms.Automation;

namespace Dinlet;

/// <summary>
/// Ekran okuyucuya metin gönderir (UI Automation bildirimi). NVDA ve Ekran Okuyucusu bunu kullanıcının
/// kendi sesi ve hızıyla okur. Ekran okuyucu yoksa hiçbir şey olmaz.
/// </summary>
internal static class Announcer
{
    /// <param name="interrupt">Doğruysa yalnızca en son bildirim okunur; ses tuşu basılı tutulunca yığılma olmaz.</param>
    public static bool Say(Control source, string text, bool interrupt) =>
        source.IsHandleCreated && source.AccessibilityObject.RaiseAutomationNotification(
            AutomationNotificationKind.Other,
            interrupt ? AutomationNotificationProcessing.ImportantMostRecent : AutomationNotificationProcessing.ImportantAll,
            text);
}
