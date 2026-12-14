using System.Diagnostics;
using System.Runtime.InteropServices;
using Dinlet.Core;
using Microsoft.Win32;

namespace Dinlet;

/// <summary>
/// Kurulum programının kullandığı işler: açık Dinlet'i kapatmak ve kaldırırken bilgisayardaki izleri silmek.
/// Ses dosyalarına, yedeklere ve yayın kayıtlarına dokunulmaz; onlar kullanıcınındır.
/// </summary>
internal static class Removal
{
    public const string QuitArgument = "--kapat", RemoveArgument = "--kaldir", DataArgument = "--ayarlar", AllUsersArgument = "--tum";

    private const string ProfileList = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";

    /// <summary>Açık Dinlet bu olayla kapanır. İleti kanalı yetmez: yönetici haklı kurulum oraya bağlanamıyor.</summary>
    public static string QuitEventName(string instanceKey) => @"Local\Dinlet.Kapat." + instanceKey;

    /// <returns>Komut kurulum programından geldiyse ve yapıldıysa true.</returns>
    public static bool Handle(string[] args, string mutexName, Storage storage)
    {
        if (args is not [QuitArgument or RemoveArgument, ..]) return false;
        Quit(mutexName, storage);
        if (args[0] == RemoveArgument)
            Remove(storage, args.Contains(DataArgument), args.Contains(AllUsersArgument));
        return true;
    }

    private static void Quit(string mutexName, Storage storage)
    {
        if (EventWaitHandle.TryOpenExisting(QuitEventName(storage.InstanceKey), out EventWaitHandle? quit))
        {
            using (quit) quit.Set();
            for (int i = 0; i < 80 && Mutex.TryOpenExisting(mutexName, out Mutex? running); i++)
            {
                running.Dispose();
                Thread.Sleep(100);
            }
        }
        // Yanıt vermeyen ya da başka oturumda açık kalan kopya dosyaları kilitli tutar.
        foreach (Process other in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Environment.ProcessPath)))
            using (other)
                try
                {
                    if (other.Id == Environment.ProcessId || !SamePath(other.MainModule?.FileName, Environment.ProcessPath)) continue;
                    if (other.WaitForExit(2000)) continue;
                    other.Kill();
                    other.WaitForExit(3000);
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private static bool SamePath(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static void Remove(Storage storage, bool withData, bool allUsers)
    {
        string exe = Environment.ProcessPath!;
        // Sınamalar gerçek kayıtlara dokunmasın diye başka bir kök gösterebilir.
        string root = Environment.GetEnvironmentVariable("DINLET_KAYIT") is { Length: > 0 } custom ? custom : "Software";
        Try(() => new WindowsIntegration(exe, storage.Folder, root).RemoveEverything());
        RemoveFolder(storage.Folder, withData);
        if (!allUsers) return;

        // Dinlet herkes için kurulmuştu: bilgisayarın öteki kullanıcılarındaki izler de kalkar.
        foreach (string sid in Registry.Users.GetSubKeyNames().Where(s => s.StartsWith("S-1-") && s.Length > 20 && !s.EndsWith("_Classes")))
            Try(() => new WindowsIntegration(exe, storage.Folder, $@"{sid}\{root}", hive: Registry.Users).RemoveEverything());
        if (root != "Software") return;
        using RegistryKey? profiles = Registry.LocalMachine.OpenSubKey(ProfileList);
        foreach (string sid in profiles?.GetSubKeyNames().Where(s => s.Length > 20) ?? [])
        {
            using RegistryKey? profile = profiles!.OpenSubKey(sid);
            if (profile?.GetValue("ProfileImagePath") is string { Length: > 3 } home)
                RemoveFolder(Path.Combine(home, "AppData", "Roaming", "Dinlet"), withData);
        }
    }

    /// <summary>Gezgin yardımcısı her durumda, ayarlar istenirse silinir.</summary>
    internal static void RemoveFolder(string folder, bool withData) => Try(() =>
    {
        if (!Directory.Exists(folder)) return;
        foreach (string helper in Directory.GetFiles(folder, "DinletKabuk-*.dll")) Try(() => DeleteHelper(helper));
        if (withData) Directory.Delete(folder, true);
        else if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    });

    /// <summary>
    /// Gezgin yardımcıyı bir süre daha bellekte tutabilir; kullanılan dosya silinemez ama taşınabilir.
    /// O zaman geçici klasöre alınır ve Windows yeniden açılırken silinir.
    /// </summary>
    private static void DeleteHelper(string file)
    {
        try { File.Delete(file); return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        string parked = Path.Combine(Path.GetTempPath(), $"Dinlet-{Guid.NewGuid():N}.tmp");
        File.Move(file, parked);
        if (MoveFileEx(parked, null, 4)) return; // MOVEFILE_DELAY_UNTIL_REBOOT, yönetici izni ister
        using RegistryKey once = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\RunOnce");
        once.SetValue("DinletTemizlik", $"cmd.exe /c del /f /q \"{parked}\"");
    }

    /// <summary>Bir iz silinemezse ötekiler yine silinsin.</summary>
    private static void Try(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) { }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "MoveFileExW")]
    private static extern bool MoveFileEx(string from, string? to, int flags);
}
