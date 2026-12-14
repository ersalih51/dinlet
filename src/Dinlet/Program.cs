using System.Runtime.InteropServices;
using Dinlet.Core;

namespace Dinlet;

internal static class Program
{
    public const string PlayArgument = "--yurut", AddArgument = "--ekle", HiddenArgument = "--baslangic";

    [STAThread]
    private static void Main(string[] args)
    {
        // Kurulum programının komutları dosya yolu taşımaz ve pencere açmaz.
        var storage = new Storage();
        string mutexName = @"Local\Dinlet." + storage.InstanceKey;
        if (Removal.Handle(args, mutexName, storage)) return;

        string[] paths = args.Where(a => a is not (PlayArgument or AddArgument or HiddenArgument)).Select(Path.GetFullPath).ToArray();
        LeaveFolder();
        Verb verb = args switch
        {
            [AddArgument, ..] => Verb.Add,
            [HiddenArgument] => Verb.StartHidden,
            [] => Verb.Activate,
            _ => Verb.Play,         // "Birlikte aç" ile yalnızca dosya yolu da gelebilir
        };
        var request = new Request(verb, paths);

        if (verb == Verb.Add)
        {
            // Ekleme için pencere açılmaz: Dinlet açıksa ona iletilir, kapalıysa kayıtlı listeye yazılır.
            if (Mutex.TryOpenExisting(mutexName, out Mutex? running))
            {
                running.Dispose();
                if (InstanceChannel.Send(storage.InstanceKey, request)) return;
            }
            InitializeUi();
            AddQuietly(storage, paths);
            return;
        }

        using var single = new Mutex(true, mutexName, out bool first);
        if (!first)
        {
            if (verb == Verb.StartHidden) return;
            AllowSetForegroundWindow(-1); // açık pencere öne gelebilsin
            if (!InstanceChannel.Send(storage.InstanceKey, request))
                MessageBox.Show("Dinlet zaten açık ama yanıt vermiyor.", "Dinlet", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        InitializeUi();
        Application.ThreadException += (_, e) => TellError(e.Exception, storage.Folder);
        using var form = new MainForm(storage, request);
        using var quit = new EventWaitHandle(false, EventResetMode.AutoReset, Removal.QuitEventName(storage.InstanceKey));
        RegisteredWaitHandle waiting = ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => form.ExitFromSetup(), null, -1, false);
        if (verb == Verb.StartHidden)
        {
            using var hidden = new ApplicationContext(); // form burada verilirse Windows Forms onu hemen gösterir
            form.FormClosed += (_, _) => hidden.ExitThread();
            form.StartHidden();
            Application.Run(hidden);
        }
        else Application.Run(form);
        waiting.Unregister(null);
    }

    private static bool _telling;

    /// <summary>
    /// Öngörülmemiş bir hata programı kapatmaz; Windows'un karışık penceresi yerine anlaşılır bir ileti gösterilir.
    /// Ayrıntısı yalnızca bu bilgisayarda, ayarların yanındaki hata.txt dosyasında saklanır.
    /// </summary>
    private static void TellError(Exception error, string folder)
    {
        if (_telling) return; // yinelenen bir hata üst üste pencere açmasın
        _telling = true;
        string note = "";
        try
        {
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, "hata.txt");
            File.WriteAllText(file, $"Dinlet {Application.ProductVersion}, {DateTime.Now}\r\n{error}");
            note = $"\n\nHatanın ayrıntısı şu dosyada: {file}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        MessageBox.Show(Form.ActiveForm, "Beklenmeyen bir hata oldu, son yaptığınız işlem tamamlanamadı. Dinlet çalışmayı sürdürüyor." + note,
            "Dinlet", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        _telling = false;
    }

    /// <summary>
    /// Windows, dosyanın açıldığı klasörü programın "çalışma klasörü" yapar ve program kapanana kadar meşgul sayar.
    /// Öyle kalsaydı USB disk, parça durdurulsa bile "aygıt kullanımda" uyarısı yüzünden çıkarılamazdı.
    /// </summary>
    internal static void LeaveFolder() => Environment.CurrentDirectory = Environment.SystemDirectory;

    private static void InitializeUi()
    {
        ApplicationConfiguration.Initialize();
        Application.SetColorMode(SystemColorMode.Dark);
    }

    /// <summary>Dinlet'in penceresini açmadan listeye ekler ve bir Windows bildirimiyle haber verir.</summary>
    private static void AddQuietly(Storage storage, string[] paths)
    {
        List<string> files = AudioFiles.Expand(paths);
        int total = files.Count > 0 ? storage.AppendToPlaylist(files) : 0;
        if (files.Count > 0)
        {
            // Birden çok dosya seçildiyse Windows her biri için ayrı bir Dinlet başlatır; yalnızca en sonuncusu haber versin.
            Thread.Sleep(900);
            if (storage.LoadPlaylist().Paths.Count != total) return;
        }
        using var toast = new Toast();
        toast.Finished += Application.ExitThread;
        toast.Show(AddedText(files.Count, total));
        Application.Run();
    }

    public static string AddedText(int added, int total) => added == 0
        ? "Ses dosyası bulunamadı."
        : $"Çalma listesine eklendi. Listede {total} parça var.";

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
