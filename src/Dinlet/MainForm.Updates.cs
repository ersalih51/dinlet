using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Dinlet.Core;

namespace Dinlet;

/// <summary>
/// Yeni sürüm denetimi. Menüden istenince yapılır; kendiliğinden yalnızca tercih açıksa, günde bir kez. Kendiliğinden hiçbir şey
/// indirilmez ve pencere açılmaz: o sırada basılan bir kısayol yanlışlıkla soruya yanıt olurdu.
/// </summary>
internal sealed partial class MainForm
{
    private readonly System.Windows.Forms.Timer _updateClock = new() { Interval = 15_000 };
    private readonly CancellationTokenSource _updateStop = new();
    private bool _updating;

    internal Updates UpdateSource = new(); // sınamalar başka bir adres verir

    private static string InstalledVersion { get; } = typeof(MainForm).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    /// <summary>Daha önce bulunup henüz kurulmamış sürüm; yoksa null.</summary>
    private string? KnownUpdate => Updates.IsNewer(_player.Settings.FoundVersion, InstalledVersion) ? _player.Settings.FoundVersion : null;

    private void StartUpdateClock()
    {
        _updateClock.Tick += (_, _) =>
        {
            _updateClock.Interval = 3_600_000; // günlerce açık kalabilir
            CheckQuietly();
        };
        _updateClock.Start();
    }

    /// <summary>Yardım menüsündeki Güncellemeleri denetle.</summary>
    private async void CheckUpdates()
    {
        if (_updating) { Announcer.Say(this, "Güncelleme sürüyor", true); return; }
        _updating = true;
        const string title = "Güncellemeleri denetle";
        try
        {
            Announcer.Say(this, "Denetleniyor", false);
            Release release = await UpdateSource.LatestAsync(_updateStop.Token);
            if (IsDisposed) return;
            _player.Settings.FoundVersion = release.Name;
            if (!Updates.IsNewer(release.Name, InstalledVersion))
            {
                MessageDialog.Tell(ActiveForm ?? this, $"Dinlet güncel. Sürümünüz {InstalledVersion}.", title);
                return;
            }
            if (!MessageDialog.Ask(ActiveForm ?? this, $"Yeni sürüm var: Dinlet {release.Name}. Sizdeki sürüm {InstalledVersion}.\n\n"
                    + "Kurulum dosyası indirilip açılacak. Ayarlarınız, çalma listeniz ve yer imleriniz korunur.\n\nŞimdi kurulsun mu?", title)) return;

            Announcer.Say(this, "İndiriliyor", false);
            int told = 0;
            string file = await UpdateSource.DownloadAsync(release, percent =>
            {
                int step = percent / 25 * 25;
                if (step <= told || step >= 100) return;
                told = step;
                Announcer.Say(this, $"Yüzde {step}", true);
            }, _updateStop.Token);
            if (IsDisposed) return;
            Announcer.Say(this, "İndirildi, kurulum açılıyor", false);
            // Dinlet'i, dosyaları değiştireceği sırada kurulumun kendisi kapatır; kurulumdan vazgeçilirse Dinlet açık kalır.
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is UpdateException or System.ComponentModel.Win32Exception)
        {
            if (!IsDisposed) MessageDialog.Warn(ActiveForm ?? this, e is UpdateException ? e.Message : "Kurulum açılamadı: " + e.Message, title);
        }
        finally { _updating = false; }
    }

    /// <summary>Hata olursa sessiz kalır ve sonraki saatte yeniden dener. Aynı sürüm bir kez haber verilir; menüde ise hep görünür.</summary>
    internal async void CheckQuietly()
    {
        string today = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        if (_updating || !_player.Settings.CheckUpdates || _player.Settings.LastUpdateCheck == today) return;
        _updating = true;
        try
        {
            Release release = await UpdateSource.LatestAsync(_updateStop.Token);
            if (IsDisposed) return;
            bool known = _player.Settings.FoundVersion == release.Name;
            (_player.Settings.LastUpdateCheck, _player.Settings.FoundVersion) = (today, release.Name);
            if (known || KnownUpdate is null) return;
            string text = $"Yeni sürüm var: Dinlet {release.Name}. Yardım menüsünden kurabilirsiniz.";
            if (ActiveForm is { } front && ScreenReaderRuns) Announcer.Say(front, text, false);
            else (_toast ??= new Toast()).Show(text);
        }
        catch (Exception e) when (e is UpdateException or OperationCanceledException) { }
        finally { _updating = false; }
    }

    private static bool ScreenReaderRuns => SystemParametersInfo(0x46, 0, out int on, 0) && on != 0; // SPI_GETSCREENREADER

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static extern bool SystemParametersInfo(int action, int parameter, out int value, int flags);
}
