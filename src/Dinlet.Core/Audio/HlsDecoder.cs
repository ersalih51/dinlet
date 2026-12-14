using NAudio.Wave;

namespace Dinlet.Core.Audio;

/// <summary>
/// Parçalı internet yayını (HLS, .m3u8). Birçok radyo böyle yayın yapar ama Windows'un dosya okuyucusu bunu açmaz.
/// Parçaları <see cref="HlsSource"/> indirir, içlerindeki AAC sesini Windows çözer.
/// Okuma ağda bekleyebilir; bu yüzden her zaman <see cref="BufferedDecoder"/> arkasında çalışır.
/// </summary>
internal sealed class HlsDecoder : IDecoder
{
    private const int Overlap = 4;

    private readonly HlsSource _source;
    private float[] _pcm = [];
    private int _pcmPosition;
    private byte[] _lastFrames = [];        // önceki parçanın son AAC kareleri; parça sınırında çözücü kusursuz sürsün
    private TimeSpan _segmentStart;

    private HlsDecoder(HlsSource source) => _source = source;

    public int SampleRate { get; private set; }
    public int Channels { get; private set; }
    public TimeSpan Duration => _source.Finished ? TimeSpan.FromSeconds(_source.Segments.Sum(s => s.Seconds)) : TimeSpan.Zero;
    public string? StreamTitle { get; private set; }
    public bool IsLive => !_source.Finished;
    public TimeSpan Position => _segmentStart + TimeSpan.FromSeconds((double)_pcmPosition / Channels / SampleRate);

    public static async Task<HlsDecoder> OpenAsync(Uri address, string text, CancellationToken stop)
    {
        // Canlı yayında bir parça tam o anda silinmiş ya da gecikmiş olabilir: liste yenilenip bir kez daha denenir.
        try { return await OpenOnceAsync(address, text, stop); }
        catch (IOException)
        {
            try { return await OpenOnceAsync(address, PlaylistFile.Decode(await HlsSource.Download(address, stop)), stop); }
            catch (IOException e) { throw new AudioOpenException("Yayına ulaşılamadı, biraz sonra yeniden deneyin", e); }
        }
    }

    private static async Task<HlsDecoder> OpenOnceAsync(Uri address, string text, CancellationToken stop)
    {
        var decoder = new HlsDecoder(await HlsSource.OpenAsync(address, text, stop));
        try { await Task.Run(() => { if (!decoder.LoadNext()) throw new AudioOpenException("Yayın şu anda ses göndermiyor"); }, stop); }
        catch (Exception e)
        {
            decoder.Dispose();
            if (e is AudioOpenException or OperationCanceledException or IOException) throw;
            throw new AudioOpenException("Yayının ses biçimi desteklenmiyor", e);
        }
        return decoder;
    }

    public int Read(Span<float> buffer)
    {
        while (_pcmPosition == _pcm.Length) if (!LoadNext()) return 0;
        int count = Math.Min(buffer.Length, _pcm.Length - _pcmPosition);
        _pcm.AsSpan(_pcmPosition, count).CopyTo(buffer);
        _pcmPosition += count;
        return count;
    }

    /// <summary>Sıradaki parçayı indirip çözer. Canlı yayında yeni parça çıkana kadar bekler; yayın bittiyse false döner.</summary>
    private bool LoadNext()
    {
        while (_source.Next() is { } part)
        {
            _segmentStart = TimeSpan.FromSeconds(_source.Finished ? _source.Segments.TakeWhile(s => s.Number < part.Segment.Number).Sum(s => s.Seconds) : 0);
            if (!part.Continuous) _lastFrames = [];
            StreamTitle = part.Segment.Title;
            if (Decode(part.Aac)) return true;
        }
        return false;
    }

    private bool Decode(byte[] aac)
    {
        List<(int Start, int Length)> frames = MpegStream.AdtsFrames(aac);
        if (frames.Count == 0) return false;
        int before = MpegStream.AdtsFrames(_lastFrames).Count;
        byte[] whole = [.. _lastFrames, .. aac[frames[0].Start..(frames[^1].Start + frames[^1].Length)]];
        int keep = Math.Min(Overlap, frames.Count);
        _lastFrames = aac[frames[^keep].Start..(frames[^1].Start + frames[^1].Length)];
        // Windows üç kareden kısa AAC parçasını tanımaz; bir sonrakiyle birlikte çözülür.
        if (before + frames.Count < 3) return false;

        using var reader = new StreamMediaFoundationReader(new MemoryStream(whole), new MediaFoundationReader.MediaFoundationReaderSettings
        { RequestFloatOutput = true, SingleReaderObject = true });
        ISampleProvider samples = reader.ToSampleProvider();
        if (SampleRate == 0) (SampleRate, Channels) = (samples.WaveFormat.SampleRate, samples.WaveFormat.Channels);
        // Reklam arası gibi yerlerde biçimi değişen parçalar atlanır.
        if (samples.WaveFormat.SampleRate != SampleRate || samples.WaveFormat.Channels != Channels) { _lastFrames = []; return false; }

        var pcm = new float[SampleRate * Channels];
        int count = 0, read;
        while ((read = samples.Read(pcm.AsSpan(count))) > 0)
        {
            count += read;
            if (count == pcm.Length) Array.Resize(ref pcm, pcm.Length * 2);
        }
        int skip = (int)((long)(count / Channels) * before / (before + frames.Count)) * Channels;
        _pcm = pcm[skip..count];
        _pcmPosition = 0;
        return _pcm.Length > 0;
    }

    public void Seek(TimeSpan position)
    {
        if (IsLive) return;
        double start = 0;
        HlsSource.Segment found = _source.Segments[^1];
        foreach (HlsSource.Segment s in _source.Segments)
        {
            if (position.TotalSeconds < start + s.Seconds) { found = s; break; }
            start += s.Seconds;
        }
        _source.NextNumber = found.Number;
        _lastFrames = [];
        _pcm = [];
        _pcmPosition = 0;
        if (!LoadNext()) return;
        _pcmPosition = Math.Clamp((int)((position - _segmentStart).TotalSeconds * SampleRate) * Channels, 0, _pcm.Length);
    }

    /// <summary>Ağda bekleyen okumayı keser.</summary>
    public void Cancel() => _source.Dispose();
    public void Dispose() => _source.Dispose();
}
