using System.Globalization;
using System.Runtime.InteropServices;

namespace Dinlet.Core.Audio;

/// <summary>
/// Canlı yayını dosyaya kaydeder. Yayına kendi bağlantısını açar; bu yüzden duraklatma, ses düzeyi ve efektler kaydı
/// etkilemez. Ses yeniden kodlanmaz, yayından geldiği gibi yazılır: MP3 yayın .mp3, AAC yayın .m4a olur.
/// Bağlantı koparsa bir süre yeniden bağlanmayı dener. Olaylar kaydın kendi iş parçacığından gelir.
/// </summary>
public sealed class StreamRecorder
{
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(20);
    private const int FlushInterval = 5000, MostUnknownBytes = 400_000;
    private const uint SystemRequired = 1;

    /// <summary>Yeniden denemenin yararı olmayan bir sorun: diske yazılamıyor ya da biçim tanınmıyor.</summary>
    private sealed class HopelessException(string message, Exception? inner = null) : Exception(message, inner);

    private readonly CancellationTokenSource _stop = new();
    private readonly string _folder, _name;
    private readonly TimeSpan _giveUp;
    private readonly AudioFrames _frames = new();
    private FileStream? _file;
    private AudioFrames.Header _format;
    private long _samples, _flushed;
    private long _nextSegment = -1;

    /// <param name="giveUp">Yayın bu kadar süre geri gelmezse kayıt biter.</param>
    public StreamRecorder(string link, string name, string folder, TimeSpan? giveUp = null)
    {
        (Link, _name, _folder) = (link, name, folder);
        _giveUp = giveUp ?? TimeSpan.FromMinutes(5);
    }

    public string Link { get; }
    /// <summary>Kaydın dosyası; ses gelmeye başlayınca belli olur.</summary>
    public string? FilePath { get; private set; }
    public bool HasStarted => Volatile.Read(ref _samples) > 0;
    public TimeSpan Length => HasStarted ? TimeSpan.FromSeconds((double)Volatile.Read(ref _samples) / _format.SampleRate) : TimeSpan.Zero;
    /// <summary>Dosya tamamlanınca biter.</summary>
    public Task Finished { get; private set; } = Task.CompletedTask;

    public event Action? Started;
    /// <summary>Kayıt istenmeden bitti; nedeni söylenir.</summary>
    public event Action<string>? Failed;

    public void Start() =>
        Finished = Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>Kaydı bitirir. Dosya arkada tamamlanır, bkz. <see cref="Finished"/>.</summary>
    public void Stop() => _stop.Cancel();

    private void Run()
    {
        string? error = null;
        long lastSound = Environment.TickCount64;
        int tries = 0;
        while (!_stop.IsCancellationRequested)
        {
            long before = _samples;
            try { Receive(); }
            catch (HopelessException e) { error = e.Message; }
            catch (Exception) { /* ağ sorunu ya da durdurma: aşağıda bakılır */ }
            if (error is not null || _stop.IsCancellationRequested) break;

            _frames.Reset();
            if (_samples > before) (lastSound, tries) = (Environment.TickCount64, 0);
            if (!HasStarted && tries >= 2) error = "Yayına ulaşılamadı";
            else if (Environment.TickCount64 - lastSound > _giveUp.TotalMilliseconds) error = "Yayın kesildi";
            if (error is not null) break;
            _stop.Token.WaitHandle.WaitOne(Math.Min(15_000, 500 << Math.Min(tries++, 5)));
        }
        try { Finish(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { error ??= "Kayıt dosyası tamamlanamadı"; }
        if (error is not null) Failed?.Invoke(error);
    }

    /// <summary>Bağlanır ve yayın kopana kadar gelen sesi yazar.</summary>
    private void Receive()
    {
        Links.Probe source = Wait(RemoteSource.FindAsync(Link, _stop.Token));
        if (source.Kind == Links.Kind.Hls)
        {
            using HlsSource hls = Wait(HlsSource.OpenAsync(source.Address, source.Text!, _stop.Token, _stop.Token));
            if (_nextSegment >= 0) hls.ContinueFrom(_nextSegment);
            while (hls.Next() is { } part)
            {
                Write(part.Aac);
                _nextSegment = hls.NextNumber;
            }
            return;
        }

        using Stream stream = Wait(Connect(source.Address));
        var buffer = new byte[16384];
        while (true)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            timeout.CancelAfter(ReadTimeout);
            int n = Wait(stream.ReadAsync(buffer, timeout.Token).AsTask());
            if (n == 0) return;
            Write(buffer.AsSpan(0, n));
        }

        async Task<Stream> Connect(Uri address)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            timeout.CancelAfter(ReadTimeout);
            return await Links.OpenStreamAsync(address, timeout.Token);
        }
    }

    private static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private void Write(ReadOnlySpan<byte> bytes)
    {
        var frames = _frames.Push(bytes);
        if (!HasStarted && _frames.Wasted > MostUnknownBytes) throw new HopelessException("Bu yayının ses biçimi kaydedilemiyor");
        if (frames.Count == 0) return;
        bool first = _file is null;
        try
        {
            if (_file is null)
            {
                _format = frames[0].Header;
                _file = Create(_format.IsAac ? ".aac" : ".mp3");
            }
            foreach ((AudioFrames.Header header, ReadOnlyMemory<byte> data) in frames)
            {
                // Reklam arası gibi yerlerde biçim kısa süre değişebilir; tek dosyaya iki biçim yazılamaz.
                if (header.Key != _format.Key || header.IsAac != _format.IsAac) continue;
                _file.Write(data.Span);
                Volatile.Write(ref _samples, _samples + header.Samples);
            }
            if (Environment.TickCount64 - _flushed > FlushInterval)
            {
                // Elektrik kesilse bile yalnızca son birkaç saniye kaybolsun.
                _file.Flush(flushToDisk: true);
                _flushed = Environment.TickCount64;
                // Yayın duraklatılmışken de bilgisayar kendiliğinden uykuya geçmesin.
                _ = SetThreadExecutionState(SystemRequired);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new HopelessException("Kayıt dosyası yazılamadı", e);
        }
        if (first) Started?.Invoke();
    }

    /// <summary>Kayıt dosyasını açar. Aynı adda bir kayıt varsa adın sonuna sayı eklenir.</summary>
    private FileStream Create(string extension)
    {
        Directory.CreateDirectory(_folder);
        string name = Path.Combine(_folder, FileName(_name, DateTime.Now));
        for (int i = 1; ; i++)
        {
            string path = i == 1 ? name : $"{name} ({i})";
            if (new[] { ".mp3", ".m4a", ".aac" }.Any(e => File.Exists(path + e))) continue;
            FilePath = path + extension;
            return new FileStream(FilePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 16);
        }
    }

    /// <summary>"TGRT FM, 14 Aralık 2026, 21.00"</summary>
    internal static string FileName(string name, DateTime time)
    {
        char[] bad = Path.GetInvalidFileNameChars();
        string clean = string.Join(' ', new string([.. name.Select(c => bad.Contains(c) ? ' ' : c)]).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length > 80) clean = clean[..80].Trim();
        if (clean.Length == 0) clean = "Radyo";
        return $"{clean}, {time.ToString("d MMMM yyyy, HH.mm", CultureInfo.GetCultureInfo("tr-TR"))}";
    }

    private void Finish()
    {
        if (_file is null) return;
        _file.Dispose();
        if (!_format.IsAac) return;
        string aac = FilePath!, m4a = Path.ChangeExtension(aac, null) + ".m4a";
        try { M4aFile.FromAac(aac, m4a); }
        catch (Exception)
        {
            // Yer kalmadıysa ya da kayıt olağan dışıysa yalın AAC dosyası kalır; o da çalınır.
            File.Delete(m4a);
            return;
        }
        FilePath = m4a;
        File.Delete(aac);
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}
