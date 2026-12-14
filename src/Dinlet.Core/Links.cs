using System.Net;
using System.Text;
using Dinlet.Core.Audio;

namespace Dinlet.Core;

/// <summary>
/// Kullanıcının girdiği internet bağlantıları. Dinlet yalnızca bu adreslere bağlanır; çerez tutmaz,
/// kimlik ya da kullanım bilgisi göndermez.
/// </summary>
public static class Links
{
    public enum Kind { Audio, Playlist, Hls, Page }

    /// <param name="Address">Yönlendirmelerden sonraki gerçek adres.</param>
    /// <param name="Name">Radyonun kendi bildirdiği ad.</param>
    /// <param name="Text">Liste, HLS ya da sayfa ise içeriği.</param>
    /// <param name="Confirmed">Sunucu ses ya da liste gönderdiğini açıkça söyledi.</param>
    /// <param name="Length">Dosyanın boyutu; canlı yayında bilinmez.</param>
    /// <param name="IsStation">Radyo sunucusu olduğu yanıtından belli.</param>
    internal sealed record Probe(Kind Kind, Uri Address, string? Name, string? Text, bool Confirmed, long? Length = null, bool IsStation = false);

    public enum Source { Direct, PageStreams, PageFiles }

    /// <param name="From">Adresin kendisi mi, yoksa sayfada bulunan canlı yayınlar ya da ses dosyaları mı.</param>
    public sealed record Resolved(List<Track> Tracks, Source From);

    private const int LargestPage = 6 * 1024 * 1024;

    private static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(8),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
            MaxAutomaticRedirections = 8,
            // .NET, https'ten http'ye yönlendirmeyi kendiliğinden reddeder.
        })
        { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Dinlet/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("*/*"); // kimi siteler bu satır olmayınca isteği geri çeviriyor
        return client;
    }

    public static bool IsWeb(Uri uri) => uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;

    public static bool IsLink(string path) =>
        path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>Adı bilinmeyen bağlantı için okunaklı bir ad: dosya adı, yoksa site adı.</summary>
    public static string NameOf(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out Uri? uri)) return link;
        string last = Uri.UnescapeDataString(uri.Segments[^1].Trim('/'));
        string name = Path.GetFileNameWithoutExtension(last);
        return AudioFiles.IsAudio(last) && name.Length > 0 ? name : uri.Host + (name.Length > 0 ? " " + name : "");
    }

    /// <summary>Kullanıcının yazdığı adresi denetler ve çalınabilir kayıtlara çevirir. Sorunda <see cref="AudioOpenException"/> verir.</summary>
    /// <param name="searching">Adres bir sayfaymış, içinde yayın aranmaya başlandı.</param>
    public static async Task<Resolved> ResolveAsync(string input, CancellationToken stop, Action? searching = null)
    {
        input = input.Trim();
        bool hasScheme = input.Contains("://", StringComparison.Ordinal);
        if (!Uri.TryCreate(hasScheme ? input : "https://" + input, UriKind.Absolute, out Uri? uri) || uri.Host.Length == 0
            || !hasScheme && !uri.Host.Contains('.') && uri.Host != "localhost")
            throw new AudioOpenException("Bağlantı adresi anlaşılamadı");
        if (!IsWeb(uri)) throw new AudioOpenException("Yalnızca http ve https ile başlayan bağlantılar açılabilir");

        Probe probe = await ProbePreferringHttps(uri, hasScheme, stop);
        if (probe.Kind == Kind.Page)
        {
            searching?.Invoke();
            StreamFinder.Result found = await StreamFinder.FindAsync(uri, probe.Address, probe.Text!, stop);
            if (found.Tracks.Count == 0) throw new AudioOpenException("Bu sayfada çalınabilecek bir yayın bulunamadı");
            return new(found.Tracks, found.Live ? Source.PageStreams : Source.PageFiles);
        }
        if (probe.Kind != Kind.Playlist)
            return new([new Track(probe.Address.AbsoluteUri == uri.AbsoluteUri ? uri.AbsoluteUri : KeepUserAddress(uri, probe), probe.Name)], Source.Direct);

        List<Track> tracks = PlaylistFile.ParseRemote(probe.Text!, probe.Address).Tracks;
        if (tracks.Count == 0) throw new AudioOpenException("Bu listede çalınabilecek bir ses adresi yok");
        return new(tracks, Source.Direct);
    }

    /// <summary>Tam yazılmış bir adrese bakar; güvenli bağlantı çalışıyorsa onu yeğler.</summary>
    internal static Task<Probe> ProbeGivenAsync(Uri uri, CancellationToken stop) => ProbePreferringHttps(uri, true, stop);

    /// <summary>Yayın aranacak bir sayfanın ya da betiğin metni; alınamazsa null.</summary>
    internal static async Task<(Uri Address, string Text)?> ReadPageAsync(Uri uri, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using HttpResponseMessage answer = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            string type = TypeOf(answer);
            if (!answer.IsSuccessStatusCode || !(type.StartsWith("text/") || type.Contains("javascript") || type.Contains("json") || type.Contains("xml") || type.Contains("mpegurl"))) return null;
            return (answer.RequestMessage?.RequestUri ?? uri, PlaylistFile.Decode(await ReadLimited(answer.Content, LargestPage, timeout.Token, cut: true)));
        }
        catch (Exception e) when (e is HttpRequestException or IOException || e is OperationCanceledException && !stop.IsCancellationRequested) { return null; }
    }

    /// <summary>
    /// Yönlendirilen adres geçici olabilir (süreli anahtar gibi); bu yüzden kullanıcının verdiği adres saklanır.
    /// Yalnızca http yerine https işe yaradıysa o kullanılır.
    /// </summary>
    private static string KeepUserAddress(Uri given, Probe probe) =>
        given.Scheme == Uri.UriSchemeHttp && probe.Address.Scheme == Uri.UriSchemeHttps && given.IsDefaultPort && probe.Confirmed
            && Same(ToHttps(given), probe.Address) ? probe.Address.AbsoluteUri : given.AbsoluteUri;

    private static bool Same(Uri a, Uri b) => a.AbsoluteUri == b.AbsoluteUri;
    private static Uri ToHttps(Uri uri) => new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = 443 }.Uri;

    private static async Task<Probe> ProbePreferringHttps(Uri uri, bool hasScheme, CancellationToken stop)
    {
        if (!hasScheme)
        {
            // Adresin başı yazılmadı: önce güvenli bağlantı, olmazsa düz bağlantı denenir.
            try { return await ProbeAsync(uri, stop); }
            catch (AudioOpenException) when (!stop.IsCancellationRequested)
            {
                var plain = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttp, Port = uri.IsDefaultPort ? 80 : uri.Port }.Uri;
                Probe found = await ProbeAsync(plain, stop);
                return found;
            }
        }
        if (uri.Scheme == Uri.UriSchemeHttp && uri.IsDefaultPort && !uri.IsLoopback)
        {
            using var quick = CancellationTokenSource.CreateLinkedTokenSource(stop);
            quick.CancelAfter(3000);
            try
            {
                Probe secure = await ProbeAsync(ToHttps(uri), quick.Token);
                if (secure.Confirmed) return secure;
            }
            catch (Exception e) when (e is AudioOpenException or OperationCanceledException && !stop.IsCancellationRequested) { }
        }
        return await ProbeAsync(uri, stop);
    }

    /// <summary>Adrese bağlanıp ne gönderdiğine bakar; sesin kendisini indirmez.</summary>
    internal static async Task<Probe> ProbeAsync(Uri uri, CancellationToken stop, int redirects = 0)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            using HttpResponseMessage answer = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            Uri address = answer.RequestMessage?.RequestUri ?? uri;
            if (answer.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) throw new AudioOpenException("Bu adreste bir yayın ya da dosya yok");
            string type = TypeOf(answer);
            string? name = StationName(answer);
            if ((int)answer.StatusCode is >= 300 and < 400 && answer.Headers.Location is { } location && redirects < 4)
            {
                // Güvenli adres güvenli olmayana yönlendiriyor. Önce aynı yerin güvenli hali denenir.
                var next = new Uri(address, location);
                if (!IsWeb(next)) throw new AudioOpenException("Sunucu desteklenmeyen bir adrese yönlendirdi");
                if (next.Scheme == Uri.UriSchemeHttp && next.IsDefaultPort && ToHttps(next) is var secure && !Same(secure, address))
                {
                    try { return await ProbeAsync(secure, stop, redirects + 1); }
                    catch (AudioOpenException) { }
                }
                return await ProbeAsync(next, stop, redirects + 1);
            }
            // Kimi sunucular tanımadığı programlara hata verir ama Windows'un çalarına izin verir: son sözü o söylesin.
            if (!answer.IsSuccessStatusCode && type.StartsWith("text/") && uri.IsDefaultPort && !AudioFiles.IsAudio(uri.AbsolutePath))
                throw new AudioOpenException("Site, sayfasını Dinlet'e açmadı");
            if (!answer.IsSuccessStatusCode) return new(Kind.Audio, uri, name, null, false);

            bool list = type.Contains("mpegurl") || type.Contains("scpls")
                || (PlaylistFile.IsPlaylist(address.AbsolutePath) || PlaylistFile.IsPlaylist(uri.AbsolutePath)) && !type.StartsWith("audio/mpeg") && !type.StartsWith("audio/aac");
            if (list)
            {
                string text = PlaylistFile.Decode(await ReadLimited(answer.Content, 1 << 20, timeout.Token));
                return new(text.Contains("#EXT-X-") ? Kind.Hls : Kind.Playlist, address, name, text, true);
            }
            if (type is "text/html" or "application/xhtml+xml")
                return new(Kind.Page, address, null, PlaylistFile.Decode(await ReadLimited(answer.Content, LargestPage, timeout.Token, cut: true)), true);
            return new(Kind.Audio, address, name, null, type.StartsWith("audio/") || type is "application/ogg" or "video/mp4",
                answer.Content.Headers.ContentLength, answer.Headers.Any(h => h.Key.StartsWith("icy-", StringComparison.OrdinalIgnoreCase)));
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new AudioOpenException("Sunucu yanıt vermiyor"); }
        catch (HttpRequestException e)
        {
            // Eski Shoutcast sunucuları "HTTP" yerine "ICY" diye yanıt verir; Windows bunları çalabilir.
            if (e.HttpRequestError == HttpRequestError.InvalidResponse) return new(Kind.Audio, uri, null, null, false, IsStation: true);
            throw e.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError => new AudioOpenException("Adres bulunamadı. Yazımı ve internet bağlantınızı denetleyin", e),
                HttpRequestError.SecureConnectionError => new AudioOpenException("Güvenli bağlantı kurulamadı", e),
                _ => new AudioOpenException("Sunucuya ulaşılamadı", e),
            };
        }
        catch (IOException e) { throw new AudioOpenException("Bağlantı kesildi", e); }
    }

    /// <summary>
    /// Yayında o an çalan şarkının adı. Windows bunu çalarken vermediği için aynı adrese kısa bir ikinci bağlantı açılır,
    /// ilk ad gelince kapatılır. Yayın ad göndermiyorsa ya da bağlanılamazsa null.
    /// </summary>
    public static async Task<string?> StreamTitleAsync(string link, CancellationToken stop = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            var uri = new Uri(link);
            for (int i = 0; i < 2; i++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.TryAddWithoutValidation("Icy-MetaData", "1");
                using HttpResponseMessage answer = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (!answer.IsSuccessStatusCode) return null;
                if (answer.Headers.TryGetValues("icy-metaint", out IEnumerable<string>? values))
                    return int.TryParse(values.First(), out int interval)
                        ? await ReadStreamTitle(await answer.Content.ReadAsStreamAsync(timeout.Token), interval, timeout.Token) : null;
                // Adres bir liste dosyasıysa asıl yayın onun içindedir.
                string type = TypeOf(answer);
                if (!type.Contains("mpegurl") && !type.Contains("scpls")) return null;
                Uri address = answer.RequestMessage?.RequestUri ?? uri;
                string text = PlaylistFile.Decode(await ReadLimited(answer.Content, 1 << 20, timeout.Token));
                if (text.Contains("#EXT-X-") || PlaylistFile.ParseRemote(text, address).Tracks is not [var first, ..]) return null;
                uri = new Uri(first.Path);
            }
        }
        catch (HttpRequestException e) when (e.HttpRequestError == HttpRequestError.InvalidResponse)
        {
            try { return await OldShoutcastTitle(new Uri(link), timeout.Token); }
            catch (Exception x) when (IsNetworkError(x)) { }
        }
        catch (Exception e) when (IsNetworkError(e)) { }
        return null;
    }

    private static bool IsNetworkError(Exception e) =>
        e is HttpRequestException or IOException or OperationCanceledException or UriFormatException or System.Net.Sockets.SocketException;

    /// <summary>Yanıtına "HTTP" yerine "ICY" diye başlayan eski sunucular.</summary>
    private static async Task<string?> OldShoutcastTitle(Uri uri, CancellationToken stop)
    {
        if (uri.Scheme != Uri.UriSchemeHttp) return null;
        (Stream stream, string head) = await OpenOldShoutcast(uri, "Icy-MetaData: 1\r\n", stop);
        await using (stream)
        {
            string? line = head.Split("\r\n").FirstOrDefault(l => l.StartsWith("icy-metaint:", StringComparison.OrdinalIgnoreCase));
            return line is not null && int.TryParse(line[12..], out int interval) ? await ReadStreamTitle(stream, interval, stop) : null;
        }
    }

    /// <summary>Canlı yayının ham ses baytları; kayıt için. Araya şarkı bilgisi konması istenmez.</summary>
    internal static async Task<Stream> OpenStreamAsync(Uri uri, CancellationToken stop)
    {
        try
        {
            HttpResponseMessage answer = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, stop);
            if (answer.IsSuccessStatusCode) return await answer.Content.ReadAsStreamAsync(stop); // akış kapatılınca bağlantı da kapanır
            answer.Dispose();
            throw new IOException("Sunucu yayını vermedi");
        }
        catch (HttpRequestException e) when (e.HttpRequestError == HttpRequestError.InvalidResponse && uri.Scheme == Uri.UriSchemeHttp)
        {
            return (await OpenOldShoutcast(uri, "", stop)).Stream;
        }
    }

    private static async Task<(Stream Stream, string Head)> OpenOldShoutcast(Uri uri, string extra, CancellationToken stop)
    {
        var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
        Stream? stream = null;
        try
        {
            await socket.ConnectAsync(uri.Host, uri.Port, stop);
            stream = new BufferedStream(new System.Net.Sockets.NetworkStream(socket, ownsSocket: true));
            string request = $"GET {uri.PathAndQuery} HTTP/1.0\r\nHost: {uri.Authority}\r\nUser-Agent: Dinlet/1.0\r\n{extra}\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(request), stop);
            await stream.FlushAsync(stop);

            var head = new StringBuilder();
            var one = new byte[1];
            while (head.Length < 16384 && !head.ToString(Math.Max(0, head.Length - 4), Math.Min(4, head.Length)).EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                await stream.ReadExactlyAsync(one, stop);
                head.Append((char)one[0]);
            }
            return (stream, head.ToString());
        }
        catch
        {
            stream?.Dispose();
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Ses baytlarının arasına belli aralıklarla konan bilgi bloklarından ilk dolu olanı okur.</summary>
    private static async Task<string?> ReadStreamTitle(Stream stream, int interval, CancellationToken stop)
    {
        if (interval is < 1 or > 1 << 20) return null;
        var audio = new byte[interval];
        var length = new byte[1];
        for (int i = 0; i < 4; i++)
        {
            await stream.ReadExactlyAsync(audio, stop);
            await stream.ReadExactlyAsync(length, stop);
            if (length[0] == 0) continue;
            var block = new byte[length[0] * 16];
            await stream.ReadExactlyAsync(block, stop);
            string text = PlaylistFile.Decode(block);
            const string key = "StreamTitle='";
            int at = text.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return null;
            at += key.Length;
            int end = text.IndexOf("';", at, StringComparison.Ordinal); // adın içinde de kesme işareti olabilir
            return TagReader.CleanText((end < 0 ? text[at..] : text[at..end]).Trim(' ', '-', '\0'));
        }
        return null;
    }

    internal static async Task<byte[]> DownloadAsync(Uri uri, int limit, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using HttpResponseMessage answer = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        answer.EnsureSuccessStatusCode();
        return await ReadLimited(answer.Content, limit, timeout.Token);
    }

    /// <summary>Gönderilen verinin türü. Sonunda fazladan noktalı virgül gibi yazım yanlışı olan yanıtlar da anlaşılır.</summary>
    private static string TypeOf(HttpResponseMessage answer) =>
        (answer.Content.Headers.ContentType?.MediaType
            ?? (answer.Content.Headers.NonValidated.TryGetValues("Content-Type", out var raw) ? raw.ToString().Split(';')[0] : "")).Trim().ToLowerInvariant();

    private static async Task<byte[]> ReadLimited(HttpContent content, int limit, CancellationToken stop, bool cut = false)
    {
        await using Stream stream = await content.ReadAsStreamAsync(stop);
        using var result = new MemoryStream();
        var buffer = new byte[16384];
        int n;
        while ((n = await stream.ReadAsync(buffer, stop)) > 0)
        {
            result.Write(buffer, 0, n);
            if (result.Length > limit && cut) break;
            if (result.Length > limit) throw new IOException("Gelen veri beklenenden büyük");
        }
        return result.ToArray();
    }

    private static string? StationName(HttpResponseMessage answer)
    {
        if (!answer.Headers.TryGetValues("icy-name", out IEnumerable<string>? values)) return null;
        // Üst bilgi bayt bayt gelir; Türkçe harfler için asıl kodlamasına çevrilir.
        string name = PlaylistFile.Decode(Encoding.Latin1.GetBytes(values.First())).Trim();
        return name.Length is > 0 and < 200 && name.Any(char.IsLetterOrDigit) ? name : null;
    }
}
