using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace Dinlet.Core;

/// <param name="Hash">Kurulum dosyasının GitHub'ın bildirdiği SHA-256 özeti.</param>
public sealed record Release(Version Version, string Name, Uri? Installer, string? Hash);

/// <summary>Kullanıcıya olduğu gibi söylenebilecek güncelleme hatası.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Yeni sürüm denetimi. GitHub'daki herkese açık sürüm bilgisine bakar; kullanıcı ya da bilgisayar hakkında bir şey göndermez.
/// Kurulum dosyası yalnızca Dinlet'in kendi sayfasından indirilir ve özeti tutmuyorsa silinir.
/// </summary>
public sealed class Updates(string latest = "https://api.github.com/repos/ersalih51/dinlet/releases/latest",
    string downloads = "https://github.com/ersalih51/dinlet/releases/download/")
{
    private const string FolderPrefix = "Dinlet-guncelleme-";
    private const long MostBytes = 500_000_000;

    private static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        // Süre sınırı yanıtın başlaması içindir; indirme yavaş bağlantıda uzun sürebilir.
        var client = new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15) }) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Dinlet");
        return client;
    }

    /// <returns>Yayımlanmış en son sürüm.</returns>
    public async Task<Release> LatestAsync(CancellationToken cancel = default)
    {
        try
        {
            using HttpResponseMessage response = await Client.GetAsync(latest, cancel);
            if (response.StatusCode == HttpStatusCode.NotFound) throw new UpdateException("Yayımlanmış bir sürüm bulunamadı.");
            if (!response.IsSuccessStatusCode) throw new UpdateException("GitHub şu anda sürüm bilgisini vermiyor. Biraz sonra yeniden deneyin.");
            return Parse(await response.Content.ReadAsStringAsync(cancel));
        }
        catch (Exception e) when (IsConnection(e, cancel)) { throw NoConnection(e); }
    }

    private Release Parse(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            string name = root.GetProperty("tag_name").GetString() ?? "";
            if (ParseVersion(name) is not { } version) throw new UpdateException("Sürüm bilgisi anlaşılamadı.");
            foreach (JsonElement asset in root.GetProperty("assets").EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() != $"Dinlet-{name}-Kurulum.exe") continue;
                string address = asset.GetProperty("browser_download_url").GetString() ?? "";
                string? digest = asset.TryGetProperty("digest", out JsonElement d) ? d.GetString() : null;
                bool own = address.StartsWith(downloads, StringComparison.Ordinal) && Uri.TryCreate(address, UriKind.Absolute, out _);
                return new Release(version, name, own ? new Uri(address) : null, digest?.StartsWith("sha256:") == true ? digest[7..] : null);
            }
            return new Release(version, name, null, null);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new UpdateException("Sürüm bilgisi okunamadı.", e);
        }
    }

    /// <summary>"2026.12" ile "2026.12.0" aynı sayılır.</summary>
    public static Version? ParseVersion(string? text) =>
        Version.TryParse(text, out Version? v) ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) : null;

    public static bool IsNewer(string? version, string installed) =>
        ParseVersion(version) is { } a && ParseVersion(installed) is { } b && a > b;

    /// <summary>Kurulum dosyasını yeni bir geçici klasöre indirir ve doğrular.</summary>
    /// <param name="progress">İndirilen bölüm, yüzde olarak.</param>
    /// <returns>Dosyanın yeri.</returns>
    public async Task<string> DownloadAsync(Release release, Action<int>? progress = null, CancellationToken cancel = default)
    {
        if (release.Installer is null || release.Hash is null) throw new UpdateException("Bu sürümün kurulum dosyası doğrulanamadı.");
        DeleteDownloads();
        try
        {
            string folder = Directory.CreateTempSubdirectory(FolderPrefix).FullName;
            string file = Path.Combine(folder, $"Dinlet-{release.Name}-Kurulum.exe");
            using (HttpResponseMessage response = await Client.GetAsync(release.Installer, HttpCompletionOption.ResponseHeadersRead, cancel))
            {
                if (!response.IsSuccessStatusCode) throw new UpdateException("Kurulum dosyası indirilemedi.");
                long total = response.Content.Headers.ContentLength ?? 0, done = 0;
                await using Stream source = await response.Content.ReadAsStreamAsync(cancel);
                await using FileStream target = File.Create(file);
                var buffer = new byte[81920];
                while (true)
                {
                    // Bağlantı sessizce koparsa sonsuza dek beklenmez.
                    int read = await source.ReadAsync(buffer, cancel).AsTask().WaitAsync(TimeSpan.FromSeconds(60), cancel);
                    if (read == 0) break;
                    if ((done += read) > MostBytes) throw new UpdateException("Kurulum dosyası beklenenden büyük.");
                    await target.WriteAsync(buffer.AsMemory(0, read), cancel);
                    if (total > 0) progress?.Invoke((int)(done * 100 / total));
                }
            }
            string hash;
            await using (FileStream check = File.OpenRead(file)) hash = Convert.ToHexString(await SHA256.HashDataAsync(check, cancel));
            if (!hash.Equals(release.Hash, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("İndirilen dosya doğrulanamadı ve silindi. Biraz sonra yeniden deneyin.");
            return file;
        }
        catch (Exception e)
        {
            DeleteDownloads();
            if (IsConnection(e, cancel)) throw NoConnection(e);
            if (e is UnauthorizedAccessException or IOException) throw new UpdateException("Kurulum dosyası kaydedilemedi: " + e.Message, e);
            throw;
        }
    }

    /// <summary>Önceki güncellemelerin kurulum dosyalarını siler. Kullanılmakta olan kalır, sonrakinde silinir.</summary>
    public static void DeleteDownloads()
    {
        try
        {
            foreach (string folder in Directory.GetDirectories(Path.GetTempPath(), FolderPrefix + "*"))
                try { Directory.Delete(folder, true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static bool IsConnection(Exception e, CancellationToken cancel) =>
        !cancel.IsCancellationRequested && (e is HttpRequestException or HttpIOException or TimeoutException or OperationCanceledException);

    private static UpdateException NoConnection(Exception e) => new("GitHub'a bağlanılamadı. İnternet bağlantınızı denetleyin.", e);
}
