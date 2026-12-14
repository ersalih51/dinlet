using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Dinlet.Core.Audio;

namespace Dinlet.Core;

/// <summary>
/// Bir internet sayfasında canlı yayın adresi arar. Sayfa yalnızca metin olarak okunur; içindeki hiçbir kod çalıştırılmaz.
/// Önce sayfanın kendisine, bulunamazsa gömülü oynatıcılara, "canlı dinle" sayfalarına ve sayfanın betik dosyalarına bakılır.
/// Bulunan her adres kısaca denenir; gerçekten ses göndermeyenler elenir.
/// </summary>
internal static class StreamFinder
{
    private const int MostProbes = 40, MostPages = 10, MostRounds = 3, MostResults = 30;
    /// <summary>Bundan küçük ses dosyaları yayın ya da bölüm değil, sayfanın bildirim sesidir.</summary>
    private const long SmallestFile = 400_000;
    private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(35), RegexLimit = TimeSpan.FromSeconds(2);

    /// <summary>Bir metinden çıkanlar: yayın olabilecek adresler ve bakılmaya değer başka sayfalar; puanı yüksek olan önce.</summary>
    internal sealed record Clues(Dictionary<Uri, int> Streams, Dictionary<Uri, int> Pages);

    /// <param name="Live">Canlı yayın bulundu; değilse bunlar sayfadaki ses dosyalarıdır.</param>
    internal sealed record Result(List<Track> Tracks, bool Live);

    private sealed record Found(Uri Address, string? Name, bool Live, int Score);

    private static Regex Rx(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline, RegexLimit);

    private static readonly Regex
        Absolute = Rx(@"(?:https?:)?//[a-z0-9\[][^\s""'<>\\`{}|^]{3,600}"),
        // Göreli adresler yalnızca tırnak içinde ve ses uzantılıysa dikkate alınır.
        Relative = Rx(@"[""']([^""'\s<>\\{}]{1,300}\.(?:m3u8?|pls|mp3|aac|aacp)(?:\?[^""'\s<>]{0,300})?)[""']"),
        // <audio src>, <source src>, data-stream, "streamUrl": "...", file: '...' gibi yayını açıkça gösteren yerler.
        Tagged = Rx(@"<(?:audio|source)\b[^>]{0,500}?\bsrc\s*=\s*[""']?([^""'\s>]{4,600})"),
        Keyed = Rx(@"[""']?\b[\w-]*(?:stream|hls|mp3|aac|icecast|shoutcast|audio|yayin|canli|radio|radyo|live|file)[\w-]*[""']?\s*[:=]\s*[""']((?:https?:)?//[^""'\s<>\\]{4,600})[""']"),
        Frame = Rx(@"<(?:iframe|embed|frame)\b[^>]{0,800}?\b(?:data-)?(?:lazy-)?src\s*=\s*[""']?([^""'\s>]{2,600})"),
        Script = Rx(@"<script\b[^>]{0,500}?\bsrc\s*=\s*[""']?([^""'\s>]{2,600})"),
        Anchor = Rx(@"<a\b[^>]{0,800}?\bhref\s*=\s*[""']?([^""'\s>]{1,600})[^>]{0,800}>(.{0,200}?)</a"),
        Refresh = Rx(@"<meta\b[^>]{0,200}?http-equiv\s*=\s*[""']?refresh[^>]{0,200}?url\s*=\s*[""']?([^""'\s>]{2,600})"),
        OpenWindow = Rx(@"window\.open\(\s*[""']([^""'\s]{2,600})[""']"),
        // Triton (StreamTheWorld) oynatıcısı adres yerine yalnızca istasyonun kodunu yazar.
        Triton = Rx(@"streamtheworld|tritondigital|td-sdk"),
        Mount = new(@"[""']?\b(?:mount|station|callsign)[""']?\s*[:=]\s*[""']([A-Z][A-Z0-9_]{2,40})[""']", RegexOptions.CultureInvariant, RegexLimit),
        // Kimi oynatıcılar ayarlarını base64 ile yazar: {" ile başlayan veri "eyJ", http ile başlayan "aHR0c" olur.
        Base64 = new(@"[""'](e[yw][A-Za-z0-9+/]{30,20000}={0,2}|aHR0c[A-Za-z0-9+/]{8,800}={0,2})[""']", RegexOptions.CultureInvariant, RegexLimit),
        Title = Rx(@"<title[^>]{0,200}>(.{1,300}?)</title"),
        // Aynı yayının farklı kalitedeki hallerini ayıran yol parçası: /abr/, /128/, /64k/.
        Quality = Rx(@"/(?:abr|\d{2,3}k?)(?=/)"),
        Extension = Rx(@"(?:\.(?:m3u8?|pls|mp3|aacp?|stream|sdp|smil))+$"),
        // Yayını anlatmayan yol parçaları ve sunucu programlarının doldurulmamış hazır adları.
        Generic = Rx(@"^(?:playlist|index|master|chunklist|stream|live|listen|audio|main|hls|play|redirect|;|\W*)$"),
        NoName = Rx(@"^(?:no name|unnamed server|unspecified name|this is my server name|my station name|stream|default|radio|radyo)$"),
        SiteName = Rx(@"<meta\b[^>]{0,200}?og:site_name[^>]{0,100}?content\s*=\s*[""']([^""']{1,100})[""']"),
        ListenWords = Rx(@"canl[ıi]|dinle|yay[ıi]n|live|listen|player|oynat|stream|popup"),
        PlayerScript = Rx(@"player|radio|radyo|stream|config|app|main|index|live|canli|custom|script|bundle|chunk"),
        StreamHost = Rx(@"(?:^|[.-])(?:stream\w*|streaming|live\w*|canli\w*|yayin\w*|icecast\w*|shoutcast\w*|cast\w*|listen\w*|edge\w*|radio\w*|radyo\w*)\."),
        StreamPath = Rx(@"/(?:stream|listen|live|canli|yayin|icecast|radio|;)[^/]*/?$|/;"),
        // Yayın olamayacak dosyalar ve paylaşım, reklam, ölçüm siteleri.
        Useless = Rx(@"\.(?:js|mjs|css|map|png|jpe?g|gif|svg|webp|avif|ico|woff2?|ttf|eot|otf|pdf|zip|apk|xml|rss|html?|aspx?|ogg|oga|opus|webm|txt|json)$"),
        OtherSites = Rx(@"(?:^|\.)(?:facebook|fbcdn|twitter|x|instagram|youtube|youtu|ytimg|tiktok|whatsapp|telegram|linkedin|pinterest|google\w*|gstatic|doubleclick|apple|microsoft|w3|schema|jquery|jsdelivr|unpkg|cloudflare|cloudflareinsights|bootstrapcdn|fontawesome|gravatar|wordpress|wp|criteo|yandex|hotjar|sentry|onesignal)\.(?:com|net|org|be|ru|me|io|tr|co|rs)(?:\.tr)?$");

    /// <param name="typed">Kullanıcının yazdığı adres; site başka bir adrese yönlendirmiş olabilir.</param>
    /// <returns>Önce canlı yayınlar; sayfada hiç yoksa sayfadaki ses dosyaları.</returns>
    public static async Task<Result> FindAsync(Uri typed, Uri page, string html, CancellationToken stop)
    {
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limited.CancelAfter(TimeLimit);
        var found = new List<Found>();
        var tried = new HashSet<string>();
        var visited = new HashSet<string> { Key(page) };
        string? title = PageName(html);
        List<(Uri Address, string Text)> documents = [(page, html)];
        try
        {
            for (int round = 0; round < MostRounds && documents.Count > 0; round++)
            {
                var streams = new Dictionary<Uri, int>();
                var pages = new Dictionary<Uri, int>();
                foreach ((Uri address, string text) in documents)
                {
                    Clues clues = Examine(address, text);
                    foreach ((Uri u, int score) in clues.Streams) if (IsAllowed(page, u)) Raise(streams, u, score + Math.Max(OwnBonus(typed, u.AbsoluteUri), OwnBonus(page, u.AbsoluteUri)));
                    foreach ((Uri u, int score) in clues.Pages) if (IsAllowed(page, u)) Raise(pages, u, score);
                }
                Uri[] wanted = streams.OrderByDescending(s => s.Value).Select(s => s.Key).Where(u => tried.Add(Quality.Replace(Key(u), ""))).Take(MostProbes).ToArray();
                found.AddRange(await Each(wanted, 6, u => Check(u, streams[u], limited.Token)));
                if (found.Any(f => f.Live) || round == MostRounds - 1) break;

                Uri[] next = pages.OrderByDescending(p => p.Value).Select(p => p.Key).Where(u => visited.Add(Key(u))).Take(MostPages).ToArray();
                documents = await Each(next, 5, async u => await Links.ReadPageAsync(u, limited.Token) is { } d ? d : ((Uri, string)?)null);
            }
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { /* süre doldu; o ana kadar bulunanla yetin */ }
        catch (RegexMatchTimeoutException) { }
        return Name(found, title);
    }

    /// <summary>İşleri aynı anda en çok <paramref name="parallel"/> tane olacak biçimde yürütür; sonuçsuz kalanları atlar.</summary>
    private static async Task<List<T>> Each<T>(Uri[] items, int parallel, Func<Uri, Task<T?>> work) where T : struct
    {
        using var gate = new SemaphoreSlim(parallel);
        T?[] results = await Task.WhenAll(items.Select(async item =>
        {
            await gate.WaitAsync();
            try { return await work(item); }
            finally { gate.Release(); }
        }));
        return [.. results.Where(r => r is not null).Select(r => r!.Value)];
    }

    private static async Task<List<Found>> Each(Uri[] items, int parallel, Func<Uri, Task<Found?>> work)
    {
        List<(Found Item, int _)> results = await Each(items, parallel, async u => await work(u) is { } f ? ((Found, int)?)(f, 0) : null);
        return [.. results.Select(r => r.Item)];
    }

    // ---- Metinden adres çıkarma ----

    internal static Clues Examine(Uri page, string text)
    {
        var streams = new Dictionary<Uri, int>();
        var pages = new Dictionary<Uri, int>();
        text = Unescape(text);

        if (Triton.IsMatch(text))
            foreach (Match m in Mount.Matches(text)) AddStream($"https://playerservices.streamtheworld.com/api/livestream-redirect/{m.Groups[1].Value}.mp3", 4);
        foreach (Match m in Tagged.Matches(text)) AddStream(m.Groups[1].Value, 6);
        foreach (Match m in Keyed.Matches(text)) AddStream(m.Groups[1].Value, 3);
        foreach (Match m in Relative.Matches(text)) AddStream(m.Groups[1].Value, 0);
        foreach (Match m in Absolute.Matches(text)) AddStream(m.Value.TrimEnd(',', ')', '.', ']', '&'), 0);

        foreach (Match m in Refresh.Matches(text)) AddPage(m.Groups[1].Value, 9);
        foreach (Match m in Frame.Matches(text)) AddPage(m.Groups[1].Value, 8);
        foreach (Match m in OpenWindow.Matches(text)) AddPage(m.Groups[1].Value, ListenWords.IsMatch(m.Value) ? 7 : 2);
        foreach (Match m in Anchor.Matches(text))
            if (ListenWords.IsMatch(m.Groups[1].Value) || ListenWords.IsMatch(m.Groups[2].Value)) AddPage(m.Groups[1].Value, 5, sameSite: true);
        foreach (Match m in Script.Matches(text))
            if (PlayerScript.IsMatch(m.Groups[1].Value)) AddPage(m.Groups[1].Value, Rx("player|radio|radyo|stream|config").IsMatch(m.Groups[1].Value) ? 6 : 3, sameSite: true);
        return new(streams, pages);

        void AddStream(string raw, int bonus)
        {
            if (ToUri(page, raw) is not { } uri || OtherSites.IsMatch(uri.Host)) return;
            string path = uri.AbsolutePath;
            if (Useless.IsMatch(path)) return;
            int score = bonus + Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".m3u8" or ".pls" => 6,
                ".m3u" => 5,
                ".aac" or ".aacp" or ".mp3" => 4,
                _ => 0,
            };
            if (!uri.IsDefaultPort) score += 4;
            if (StreamHost.IsMatch(uri.Host)) score += 2;
            if (StreamPath.IsMatch(path)) score += 2;
            if (score >= 2) Raise(streams, uri, score);
        }

        void AddPage(string raw, int score, bool sameSite = false)
        {
            if (ToUri(page, raw) is not { } uri || OtherSites.IsMatch(uri.Host) || sameSite && !IsSameSite(page, uri)) return;
            Raise(pages, new UriBuilder(uri) { Fragment = "" }.Uri, score);
        }
    }

    /// <summary>Betiklerin ve HTML'in kaçışlı yazdığı adresleri düz hale getirir: https:\/\/, \u002F, &amp;amp;, https%3A%2F%2F.</summary>
    private static string Unescape(string text)
    {
        foreach (string blob in Base64.Matches(text).Take(20).Select(m => m.Groups[1].Value).ToArray())
            try { text += "\n" + Encoding.UTF8.GetString(Convert.FromBase64String(blob)); }
            catch (FormatException) { }
        text = text.Replace(@"\/", "/").Replace(@"\u002F", "/", StringComparison.OrdinalIgnoreCase).Replace(@"\u0026", "&", StringComparison.OrdinalIgnoreCase)
            .Replace(@"\""", "\"").Replace("&amp;", "&").Replace("&quot;", "\"").Replace("&#039;", "'").Replace("&#x2F;", "/", StringComparison.OrdinalIgnoreCase);
        return Rx(@"https?%3A%2F%2F[a-z0-9%._~-]{4,600}").Replace(text, m => " " + Uri.UnescapeDataString(m.Value) + " ");
    }

    private static Uri? ToUri(Uri page, string raw) =>
        Uri.TryCreate(page, raw.Trim(), out Uri? uri) && Links.IsWeb(uri) && uri.Host.Length > 0 && uri.UserInfo.Length == 0 ? uri : null;

    private static void Raise(Dictionary<Uri, int> scores, Uri uri, int score) =>
        scores[uri] = Math.Max(score, scores.GetValueOrDefault(uri));

    /// <summary>Aynı adresin http ve https hali bir kez denensin.</summary>
    private static string Key(Uri uri) => (uri.IsDefaultPort ? uri.Host : uri.Authority) + uri.PathAndQuery;

    private static bool IsSameSite(Uri a, Uri b)
    {
        string[] x = a.Host.Split('.'), y = b.Host.Split('.');
        // "com.tr" gibi iki parçalı uzantılarda son üç parça karşılaştırılır.
        int parts = x.Length >= 3 && x[^1].Length == 2 && x[^2].Length <= 3 ? 3 : 2;
        return x.TakeLast(parts).SequenceEqual(y.TakeLast(parts), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>İnternetteki bir sayfa, Dinlet'i evdeki modem gibi yerel bir aygıta bağlanmaya yönlendiremesin.</summary>
    internal static bool IsAllowed(Uri page, Uri uri)
    {
        if (uri.Host.Equals(page.Host, StringComparison.OrdinalIgnoreCase)) return true;
        if (uri.IsLoopback || !uri.Host.Contains('.') && uri.HostNameType == UriHostNameType.Dns || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)) return false;
        if (!IPAddress.TryParse(uri.Host.Trim('[', ']'), out IPAddress? ip)) return true;
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6) return (ip.GetAddressBytes()[0] & 0xE0) == 0x20;
        byte[] b = ip.GetAddressBytes();
        return !(b[0] is 0 or 10 or 127 or >= 224 || b[0] == 172 && b[1] is >= 16 and < 32 || b[0] == 192 && b[1] == 168
            || b[0] == 169 && b[1] == 254 || b[0] == 100 && b[1] is >= 64 and < 128);
    }

    // ---- Bulunanları deneme ve adlandırma ----

    private static async Task<Found?> Check(Uri uri, int score, CancellationToken stop)
    {
        try
        {
            Links.Probe probe = await Links.ProbeGivenAsync(uri, stop);
            if (probe.Kind == Links.Kind.Page && !uri.IsDefaultPort && uri.AbsolutePath == "/")
            {
                // Shoutcast sunucusunun kök adresi bir durum sayfasıdır; yayın "/;" altındadır.
                uri = new Uri(uri, "/;");
                probe = await Links.ProbeGivenAsync(uri, stop);
            }
            switch (probe.Kind)
            {
                case Links.Kind.Hls: return new(uri, probe.Name, await IsLive(probe, stop), score);
                case Links.Kind.Playlist:
                    // Liste dosyası eski olabilir; içindeki ilk adres de ses göndermelidir.
                    if (PlaylistFile.ParseRemote(probe.Text!, probe.Address).Tracks is not [var first, ..]) return null;
                    Links.Probe inner = await Links.ProbeGivenAsync(new Uri(first.Path), stop);
                    if (inner.Kind is Links.Kind.Playlist or Links.Kind.Page || inner.Kind == Links.Kind.Audio && !inner.Confirmed && !inner.IsStation) return null;
                    return new(uri, inner.Name ?? probe.Name ?? first.Title, inner.Kind == Links.Kind.Hls || inner.IsStation || inner.Length is null, score);
                case Links.Kind.Audio when (probe.Confirmed || probe.IsStation) && !(probe.Length < SmallestFile): break;
                default: return null;
            }
            // http yazılmış olsa da https çalışıyorsa o kullanılır.
            Uri address = probe.Address.Scheme != uri.Scheme && Key(probe.Address) == Key(uri) ? probe.Address : uri;
            return new(address, probe.Name, probe.IsStation || probe.Length is null, score);
        }
        catch (AudioOpenException) { return null; }
    }

    /// <summary>Parçalı yayın sürüyor mu, yoksa bitmiş bir kayıt mı. Bitmiş kaydın listesinde son işareti vardır.</summary>
    private static async Task<bool> IsLive(Links.Probe hls, CancellationToken stop)
    {
        string text = hls.Text!;
        if (text.Contains("#EXT-X-STREAM-INF"))
        {
            string[] lines = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            string? variant = lines.SkipWhile(l => !l.StartsWith("#EXT-X-STREAM-INF", StringComparison.Ordinal)).FirstOrDefault(l => l[0] != '#');
            if (variant is null || ToUri(hls.Address, variant) is not { } address || (await Links.ReadPageAsync(address, stop))?.Text is not { } inner) return true;
            text = inner;
        }
        return !text.Contains("#EXT-X-ENDLIST");
    }

    private static Result Name(List<Found> found, string? title)
    {
        bool live = found.Any(f => f.Live);
        Found[] chosen = [.. found.Where(f => f.Live == live).OrderByDescending(f => f.Score).DistinctBy(f => Key(f.Address)).Take(MostResults)];
        return new([.. chosen.Select(f => new Track(f.Address.AbsoluteUri,
            CleanName(f.Name) ?? (chosen.Length == 1 && title is not null ? title : NameOf(f.Address)))).Select((t, i) =>
            // Adresteki ad "5e3c1171d7d2a" gibi bir koddan ibaretse sitenin adı daha anlaşılırdır.
            title is not null && t.Title!.Count(char.IsAsciiDigit) >= 6 ? new Track(t.Path, $"{title}, {i + 1}") : t)], live);
    }

    private static string? CleanName(string? name) =>
        name is null || NoName.IsMatch(name.Trim()) ? null : name.Replace('_', ' ').Trim();

    /// <summary>Sitenin kendi radyosu, aynı gruptaki öteki radyolardan önce gelsin: joyturk.com.tr için JOY_TURK.</summary>
    private static int OwnBonus(Uri page, string text)
    {
        string own = Letters(page.Host.Split('.').Where(p => p is not ("www" or "com" or "net" or "org" or "co")).MaxBy(p => p.Length) ?? "");
        return own.Length >= 4 && Letters(text).Contains(own) ? 8 : 0;
        static string Letters(string s) => new([.. s.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit)]);
    }

    /// <summary>Adresten okunaklı bir ad çıkarır: ".../kralfm/playlist.m3u8" için "kralfm", ".../show_slow.m3u8" için "show slow".</summary>
    internal static string NameOf(Uri uri)
    {
        foreach (string segment in uri.Segments.Reverse())
        {
            string name = Extension.Replace(Uri.UnescapeDataString(segment.Trim('/')), "");
            if (name.Length > 2 && name.Any(char.IsLetter) && !Quality.IsMatch($"/{name}/") && !Generic.IsMatch(name)) return name.Replace('_', ' ').Replace('-', ' ').Trim();
        }
        return uri.Host;
    }

    private static string? PageName(string html)
    {
        Match m = SiteName.Match(html);
        if (!m.Success) m = Title.Match(html);
        string name = Regex.Replace(WebUtility.HtmlDecode(m.Groups[1].Value), @"\s+", " ", RegexOptions.None, RegexLimit).Trim();
        return name.Length == 0 ? null : name.Length <= 80 ? name : name[..80].TrimEnd() + "...";
    }
}
