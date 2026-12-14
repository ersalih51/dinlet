using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Dinlet;

/// <summary>
/// Windows 11'in klasik bağlam menüsü için Gezgin'i yeniden başlatma. Gezgin bu ayarı yalnızca açılırken okur.
/// Ayarın kendisi WindowsIntegration içindedir.
/// </summary>
internal static class ClassicMenu
{
    public static bool IsSupported => Environment.OSVersion.Version.Build >= 22000;

    /// <summary>Bu oturumdaki Gezgin'i kapatır ve yeniden açılmasını bekler. Birkaç saniye sürer; arka planda çağrılmalıdır.</summary>
    public static void RestartExplorer()
    {
        int session;
        using (Process self = Process.GetCurrentProcess()) session = self.SessionId;
        foreach (Process p in Process.GetProcessesByName("explorer"))
            using (p)
                try
                {
                    if (p.SessionId != session) continue;
                    p.Kill();
                    p.WaitForExit(5000);
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }

        // Windows Gezgin'i çoğu zaman kendisi başlatır.
        bool started = false;
        for (int i = 0; i < 20 && !started; i++)
        {
            Thread.Sleep(250);
            foreach (Process p in Process.GetProcessesByName("explorer"))
                using (p)
                    try { started |= p.SessionId == session; } catch (InvalidOperationException) { }
        }
        if (!started) Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))?.Dispose();
        for (int i = 0; i < 40 && FindWindow("Shell_TrayWnd", null) == 0; i++) Thread.Sleep(250);
        Thread.Sleep(1500); // yeni görev çubuğu açılırken öne geçiyor
    }

    /// <summary>Gezgin yeniden açılınca masaüstü öne gelir. Windows öne geçmeye yalnızca öndeki pencerenin iş parçacığında izin verir.</summary>
    public static void BringToFront(nint window)
    {
        nint front = GetForegroundWindow();
        if (front == window) return;
        uint other = GetWindowThreadProcessId(front, 0), own = GetCurrentThreadId();
        bool joined = other != 0 && other != own && AttachThreadInput(own, other, true);
        BringWindowToTop(window);
        SetForegroundWindow(window);
        if (joined) AttachThreadInput(own, other, false);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowW")]
    private static extern nint FindWindow(string className, string? title);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, nint process);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint thread, uint to, bool attach);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(nint window);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);
}
