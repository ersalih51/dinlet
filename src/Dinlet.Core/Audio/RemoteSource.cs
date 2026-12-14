namespace Dinlet.Core.Audio;

/// <summary>İnternet bağlantılarını çalınabilir kaynağa çevirir.</summary>
internal static class RemoteSource
{
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(25);

    /// <summary>Adresin arkasındaki asıl yayını bulur: ya doğrudan ses ya da parçalı yayın (HLS).</summary>
    public static async Task<Links.Probe> FindAsync(string link, CancellationToken stop)
    {
        var uri = new Uri(link);
        Links.Probe probe = await Links.ProbeAsync(uri, stop);

        if (probe.Kind == Links.Kind.Playlist)
        {
            // Listeye kaydedilmiş adres aslında küçük bir liste dosyasıymış: içindeki ilk adresi çal.
            Track first = PlaylistFile.ParseRemote(probe.Text!, probe.Address).Tracks.FirstOrDefault()
                ?? throw new AudioOpenException("Bu listede çalınabilecek bir ses adresi yok");
            probe = await Links.ProbeAsync(new Uri(first.Path), stop);
            if (probe.Kind == Links.Kind.Playlist) throw new AudioOpenException("Bu adres bir ses yayını değil");
        }
        if (probe.Kind == Links.Kind.Page) throw new AudioOpenException("Bu adres bir ses yayını değil, bir internet sayfası");
        return probe;
    }

    public static async Task<IDecoder> OpenAsync(string link, CancellationToken stop)
    {
        Links.Probe probe = await FindAsync(link, stop);
        IDecoder inner = probe.Kind == Links.Kind.Hls
            ? await HlsDecoder.OpenAsync(probe.Address, probe.Text!, stop)
            : await OpenWithWindows(probe.Address.AbsoluteUri, stop);
        return new BufferedDecoder(inner);
    }

    /// <summary>
    /// Windows yanıt vermeyen sunucuda uzun süre bekleyebilir ve bekleyişi kesilemez. Bu yüzden ayrı bir iş olarak açılır;
    /// vazgeçilirse geç gelen sonuç sessizce kapatılır.
    /// </summary>
    private static async Task<IDecoder> OpenWithWindows(string address, CancellationToken stop)
    {
        Task<IDecoder> opening = Task.Factory.StartNew(() => Decoders.OpenWithMediaFoundation(address), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try { return await opening.WaitAsync(OpenTimeout, stop); }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            _ = opening.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); else _ = t.Exception; }, TaskScheduler.Default);
            if (e is TimeoutException) throw new AudioOpenException("Sunucu yanıt vermiyor", e);
            throw;
        }
        catch (Exception e) when (e is not AudioOpenException) { throw new AudioOpenException("Yayının ses biçimi desteklenmiyor", e); }
    }
}
