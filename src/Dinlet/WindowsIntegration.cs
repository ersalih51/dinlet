using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Dinlet.Core;
using Microsoft.Win32;

namespace Dinlet;

/// <summary>
/// Dinlet'i Windows'a tanıtır: dosya ve klasörlerin bağlam menüsü ile "Birlikte aç" listesi.
/// Yalnızca bu kullanıcının kayıt defteri kullanılır; yönetici izni gerekmez, kaldırınca iz kalmaz.
/// Varsayılan çaları kullanıcı seçer; Dinlet bunu kendiliğinden değiştirmez (Windows da izin vermez).
/// </summary>
/// <param name="helperFolder">Gezgin yardımcısının (DinletKabuk.dll) konacağı klasör.</param>
/// <param name="root">Testler başka bir kök kullanır.</param>
/// <param name="hive">Kaldırırken başka kullanıcıların kayıtlarına da bakılabilir.</param>
/// <param name="name">Kayıtların ortak adı. Testler kullanıcının gerçek kayıtlarına dokunmasın diye değişebilir.</param>
internal sealed class WindowsIntegration(string exePath, string helperFolder, string root = "Software", string name = "Dinlet",
    RegistryKey? hive = null)
{
    private readonly RegistryKey _hive = hive ?? Registry.CurrentUser;

    /// <summary>kabuk.cpp içindeki HelperId ile aynıdır.</summary>
    public const string HelperId = "{7C0B6B0E-5E0B-4C55-9B57-6D1B0C7F2D11}";

    /// <summary>Kayıtların biçimi değişince artırılır; eski kayıtlar ilk açılışta yenilenir.</summary>
    private const string Layout = "3";
    /// <summary>"&amp;" işaretinden sonraki harf, menü açıkken o öğeyi doğrudan çalıştırır: Y ve E.</summary>
    private const string PlayTitle = "Dinlet ile &yürüt", AddTitle = "Dinlet çalma listesine &ekle";

    // Windows öğeleri anahtar adına göre sıralar; rakamlar "yürüt"ün üstte kalmasını sağlar.
    private string PlayKey => name + ".1Yurut";
    private string AddKey => name + ".2Ekle";
    private string[] OldKeys => [name + ".Yurut", name + ".Ekle"];
    private string Classes => root + @"\Classes";
    private string Own => $@"{root}\{name}";
    private string AppKey => $@"{Classes}\Applications\{Path.GetFileName(exePath)}";
    private string FolderShell => $@"{Classes}\Directory\shell";
    private string ProgId(string extension) => $"{name}.Ses{extension}";
    private string FileShell(string extension) => $@"{Classes}\SystemFileAssociations\{extension}\shell";

    private static string ExtensionList => string.Join(';', AudioFiles.Extensions);
    private string Stamp => $"{Layout}|{exePath}|{ExtensionList}";

    // ---- Bağlam menüsü ----

    public bool IsMenuCurrent => ReadStamp("Menu") == Stamp && File.Exists(ReadHelperPath());

    public void InstallMenu()
    {
        RemoveMenuKeys();
        foreach (string extension in AudioFiles.Extensions)
        {
            WriteVerb(FileShell(extension), PlayKey, PlayTitle, Program.PlayArgument);
            WriteVerb(FileShell(extension), AddKey, AddTitle, Program.AddArgument);
        }

        // Klasörlerde öğeler yalnızca içeride ses dosyası varsa görünür; buna yardımcı karar verir.
        using (RegistryKey helper = _hive.CreateSubKey($@"{Classes}\CLSID\{HelperId}"))
        {
            helper.SetValue(null, "Dinlet Gezgin yardımcısı");
            helper.SetValue("Uzantilar", ExtensionList);
            using RegistryKey server = helper.CreateSubKey("InprocServer32");
            server.SetValue(null, ExtractHelper());
            server.SetValue("ThreadingModel", "Apartment");
        }
        WriteVerb(FolderShell, PlayKey, PlayTitle, Program.PlayArgument, onlyWithAudio: true);
        WriteVerb(FolderShell, AddKey, AddTitle, Program.AddArgument, onlyWithAudio: true);
        WriteStamp("Menu");
        NotifyShell();
    }

    public void RemoveMenu()
    {
        RemoveMenuKeys();
        _hive.DeleteSubKeyTree($@"{Classes}\CLSID\{HelperId}", false);
        ClearStamp("Menu");
        NotifyShell();
    }

    private void RemoveMenuKeys()
    {
        foreach (string shell in AudioFiles.Extensions.Select(FileShell).Append(FolderShell))
            foreach (string key in OldKeys.Append(PlayKey).Append(AddKey))
                _hive.DeleteSubKeyTree($@"{shell}\{key}", false);
    }

    // ---- Birlikte aç ve varsayılan uygulama ----

    public bool IsOpenWithCurrent => ReadStamp("BirlikteAc") == Stamp;

    public void InstallOpenWith()
    {
        using (RegistryKey app = _hive.CreateSubKey(AppKey))
        {
            app.SetValue("FriendlyAppName", name);
            // SupportedTypes yazılmaz: türler aşağıda tek tek tanıtılıyor, ikisi birden olunca Dinlet listede iki kez çıkıyor.
            WriteOpen(app);
        }

        using RegistryKey capabilities = _hive.CreateSubKey($@"{Own}\Capabilities");
        capabilities.SetValue("ApplicationName", name);
        capabilities.SetValue("ApplicationDescription", "Erişilebilir, sade ses çalar");
        capabilities.SetValue("ApplicationIcon", $"\"{exePath}\",0");
        using RegistryKey associations = capabilities.CreateSubKey("FileAssociations");

        foreach (string extension in AudioFiles.Extensions)
        {
            string id = ProgId(extension), shell = $@"{Classes}\{id}\shell";
            using (RegistryKey type = _hive.CreateSubKey($@"{Classes}\{id}"))
            {
                type.SetValue(null, extension.TrimStart('.').ToUpperInvariant() + " ses dosyası");
                using (RegistryKey icon = type.CreateSubKey("DefaultIcon")) icon.SetValue(null, $"\"{exePath}\",0");
                // Kimi programlar dosyayı doğrudan "open" adıyla açar; bu ad menüde ayrıca görünmez.
                WriteOpen(type);
                using RegistryKey open = type.CreateSubKey(@"shell\open");
                open.SetValue("ProgrammaticAccessOnly", "");
            }
            // Dinlet varsayılan çalar seçilince menünün ilk ve varsayılan öğesi bu olur. Adı bağlam menüsündekiyle
            // aynı olduğu için Windows ikisini tek öğe sayar.
            WriteVerb(shell, PlayKey, PlayTitle, Program.PlayArgument);
            using (RegistryKey verbs = _hive.CreateSubKey(shell)) verbs.SetValue(null, PlayKey);
            using (RegistryKey with = _hive.CreateSubKey($@"{Classes}\{extension}\OpenWithProgids"))
                with.SetValue(id, Array.Empty<byte>(), RegistryValueKind.None);
            associations.SetValue(extension, id);
        }
        using (RegistryKey apps = _hive.CreateSubKey($@"{root}\RegisteredApplications"))
            apps.SetValue(name, $@"{Own}\Capabilities");
        WriteStamp("BirlikteAc");
        NotifyShell();
    }

    public void RemoveOpenWith()
    {
        using (RegistryKey? apps = _hive.OpenSubKey($@"{root}\RegisteredApplications", true))
            apps?.DeleteValue(name, false);
        _hive.DeleteSubKeyTree($@"{Own}\Capabilities", false);
        _hive.DeleteSubKeyTree(AppKey, false);
        foreach (string extension in AudioFiles.Extensions)
        {
            using (RegistryKey? with = _hive.OpenSubKey($@"{Classes}\{extension}\OpenWithProgids", true))
                with?.DeleteValue(ProgId(extension), false);
            _hive.DeleteSubKeyTree($@"{Classes}\{ProgId(extension)}", false);
        }
        ClearStamp("BirlikteAc");
        NotifyShell();
    }

    // ---- Windows ile başlama ----

    private string RunKey => $@"{root}\Microsoft\Windows\CurrentVersion\Run";
    /// <summary>Görev Yöneticisi'nin Başlangıç uygulamaları sayfasındaki açma kapama burada durur; ilk baytı tekse kapalıdır.</summary>
    private string ApprovedKey => $@"{root}\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private string StartCommand => $"\"{exePath}\" {Program.HiddenArgument}";

    public bool StartsWithWindows
    {
        get
        {
            using RegistryKey? run = _hive.OpenSubKey(RunKey), approved = _hive.OpenSubKey(ApprovedKey);
            return run?.GetValue(name) is string && !(approved?.GetValue(name) is byte[] { Length: > 0 } state && (state[0] & 1) == 1);
        }
        set
        {
            using (RegistryKey? approved = _hive.OpenSubKey(ApprovedKey, true)) approved?.DeleteValue(name, false);
            using RegistryKey run = _hive.CreateSubKey(RunKey);
            if (value) run.SetValue(name, StartCommand); else run.DeleteValue(name, false);
        }
    }

    /// <summary>Dinlet başka klasöre taşındıysa ya da kurulduysa Windows yeni yerdekini başlatsın.</summary>
    public void KeepStartCurrent()
    {
        using RegistryKey? run = _hive.OpenSubKey(RunKey, true);
        if (run?.GetValue(name) is string command && command != StartCommand) run.SetValue(name, StartCommand);
    }

    // ---- Windows 11'in klasik bağlam menüsü ----

    /// <summary>Windows 11'in yeni menüsünün sınıfı; kullanıcının kaydında boş bırakılınca Gezgin eski menüyü açar.</summary>
    private string NewMenuKey => $@"{Classes}\CLSID\{{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}}";
    /// <summary>Klasik menüyü Dinlet açtıysa durur; kaldırırken yalnızca o zaman geri alınır.</summary>
    private const string ClassicMark = "KlasikMenu";

    /// <summary>Hangi programla açılmış olursa olsun Windows'taki durumu bildirir. Gezgin yeniden açılınca geçerli olur.</summary>
    public bool UsesClassicMenu
    {
        get
        {
            using RegistryKey? key = _hive.OpenSubKey(NewMenuKey + @"\InprocServer32");
            return key is not null && key.GetValue(null) is null or "";
        }
        set
        {
            if (value == UsesClassicMenu) return;
            if (value)
            {
                using (RegistryKey key = _hive.CreateSubKey(NewMenuKey + @"\InprocServer32")) key.SetValue(null, "");
                using RegistryKey own = _hive.CreateSubKey(Own);
                own.SetValue(ClassicMark, "1");
            }
            else
            {
                _hive.DeleteSubKeyTree(NewMenuKey, false);
                ClearStamp(ClassicMark);
            }
        }
    }

    // ---- Kaldırma ----

    /// <summary>Dinlet'in yazdıklarını ve Windows'un Dinlet için tuttuğu belli başlı kayıtları siler.</summary>
    public void RemoveEverything()
    {
        RemoveMenu();
        RemoveOpenWith();
        if (ReadStamp(ClassicMark) is not null) UsesClassicMenu = false;
        StartsWithWindows = false;
        _hive.DeleteSubKeyTree(Own, false);
        foreach (string extension in AudioFiles.Extensions)
        {
            DeleteIfEmpty($@"{Classes}\{extension}\OpenWithProgids");
            DeleteIfEmpty($@"{Classes}\{extension}");
            DeleteIfEmpty(FileShell(extension));
            DeleteIfEmpty($@"{Classes}\SystemFileAssociations\{extension}");
            ForgetChoices($@"{root}\Microsoft\Windows\CurrentVersion\Explorer\FileExts\{extension}", extension);
        }
        DeleteIfEmpty(FolderShell);

        string exe = Path.GetFileName(exePath);
        ForgetValues($@"{root}\Microsoft\Windows\CurrentVersion\ApplicationAssociationToasts",
            v => v.StartsWith($"{name}.Ses.", StringComparison.OrdinalIgnoreCase) || v.StartsWith($@"Applications\{exe}_", StringComparison.OrdinalIgnoreCase));
        ForgetValues($@"{Classes}\Local Settings\Software\Microsoft\Windows\Shell\MuiCache", v => v.Contains($@"\{exe}.", StringComparison.OrdinalIgnoreCase));
        ForgetValues($@"{root}\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store",
            v => v.EndsWith($@"\{exe}", StringComparison.OrdinalIgnoreCase));
        ForgetTrayIcon(exe);
        NotifyShell();
    }

    /// <summary>Kullanıcı Dinlet'i varsayılan çalar seçtiyse seçim de kalkar; yoksa Windows olmayan bir programı arar.</summary>
    private void ForgetChoices(string path, string extension)
    {
        string exe = Path.GetFileName(exePath);
        ForgetValues(path + @"\OpenWithProgids", v => v.Equals(ProgId(extension), StringComparison.OrdinalIgnoreCase));
        using (RegistryKey? list = _hive.OpenSubKey(path + @"\OpenWithList", true))
            foreach (string letter in list?.GetValueNames().Where(v => v.Length == 1 && exe.Equals(list.GetValue(v) as string, StringComparison.OrdinalIgnoreCase)) ?? [])
            {
                if (list!.GetValue("MRUList") is string order) list.SetValue("MRUList", order.Replace(letter, ""));
                list.DeleteValue(letter, false);
            }
        try
        {
            bool ours;
            using (RegistryKey? choice = _hive.OpenSubKey(path + @"\UserChoice"))
                ours = choice?.GetValue("ProgId") is string id
                    && (id.Equals(ProgId(extension), StringComparison.OrdinalIgnoreCase) || id.Equals($@"Applications\{exe}", StringComparison.OrdinalIgnoreCase));
            if (!ours) return;
            _hive.DeleteSubKeyTree(path + @"\UserChoice", false);
            _hive.DeleteSubKeyTree(path + @"\UserChoiceLatest", false);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException) { } // Windows izin vermezse seçim ekranını kendisi açar
    }

    /// <summary>Görev çubuğu ayarlarındaki simge listesi.</summary>
    private void ForgetTrayIcon(string exe)
    {
        string icons = root[..(root.LastIndexOf('\\') + 1)] + @"Control Panel\NotifyIconSettings";
        string[] ids;
        using (RegistryKey? key = _hive.OpenSubKey(icons)) ids = key?.GetSubKeyNames() ?? [];
        foreach (string id in ids)
        {
            bool ours;
            using (RegistryKey? icon = _hive.OpenSubKey($@"{icons}\{id}"))
                ours = icon?.GetValue("ExecutablePath") is string file && file.EndsWith($@"\{exe}", StringComparison.OrdinalIgnoreCase);
            if (ours) _hive.DeleteSubKeyTree($@"{icons}\{id}", false);
        }
    }

    private void ForgetValues(string path, Func<string, bool> ours)
    {
        using RegistryKey? key = _hive.OpenSubKey(path, true);
        foreach (string value in key?.GetValueNames().Where(ours) ?? []) key!.DeleteValue(value, false);
    }

    private void DeleteIfEmpty(string path)
    {
        using (RegistryKey? key = _hive.OpenSubKey(path))
            if (key is null || key.ValueCount > 0 || key.SubKeyCount > 0) return;
        _hive.DeleteSubKey(path, false);
    }

    // ---- Ortak parçalar ----

    private string CommandLine(string argument) => $"\"{exePath}\" {argument} \"%1\"";

    private void WriteVerb(string shell, string key, string title, string argument, bool onlyWithAudio = false)
    {
        using RegistryKey verb = _hive.CreateSubKey($@"{shell}\{key}");
        verb.SetValue("MUIVerb", title);
        verb.SetValue("Icon", $"\"{exePath}\"");
        verb.SetValue("MultiSelectModel", "Player"); // 15'ten çok dosya seçilince de görünsün
        if (onlyWithAudio) verb.SetValue("CommandStateHandler", HelperId);
        using RegistryKey command = verb.CreateSubKey("command");
        command.SetValue(null, CommandLine(argument));
    }

    private void WriteOpen(RegistryKey parent)
    {
        using RegistryKey command = parent.CreateSubKey(@"shell\open\command");
        command.SetValue(null, CommandLine(Program.PlayArgument));
    }

    private string? ReadStamp(string value)
    {
        using RegistryKey? key = _hive.OpenSubKey(Own);
        return key?.GetValue(value) as string;
    }

    private void WriteStamp(string value)
    {
        using RegistryKey key = _hive.CreateSubKey(Own);
        key.SetValue(value, Stamp);
    }

    private void ClearStamp(string value)
    {
        using (RegistryKey? key = _hive.OpenSubKey(Own, true))
        {
            if (key is null) return;
            key.DeleteValue(value, false);
            if (key.ValueCount > 0 || key.SubKeyCount > 0) return;
        }
        _hive.DeleteSubKeyTree(Own, false);
    }

    private string? ReadHelperPath()
    {
        using RegistryKey? key = _hive.OpenSubKey($@"{Classes}\CLSID\{HelperId}\InprocServer32");
        return key?.GetValue(null) as string;
    }

    /// <summary>
    /// Yardımcıyı programın içinden çıkarır. Gezgin dosyayı kullanırken üstüne yazılamaz; bu yüzden adı içeriğine göre
    /// değişir ve artık kullanılmayan eski sürümler silinebildiğinde silinir.
    /// </summary>
    private string ExtractHelper()
    {
        using Stream source = typeof(WindowsIntegration).Assembly.GetManifestResourceStream("kabuk")!;
        var bytes = new byte[source.Length];
        source.ReadExactly(bytes);
        Directory.CreateDirectory(helperFolder);
        string file = Path.Combine(helperFolder, $"DinletKabuk-{Convert.ToHexString(SHA256.HashData(bytes))[..8]}.dll");
        if (!File.Exists(file) || !SHA256.HashData(File.ReadAllBytes(file)).SequenceEqual(SHA256.HashData(bytes)))
            File.WriteAllBytes(file, bytes);
        foreach (string old in Directory.GetFiles(helperFolder, "DinletKabuk-*.dll").Where(f => f != file))
            try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return file;
    }

    private static void NotifyShell() => SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
