namespace Dinlet.Core.Audio;

/// <summary>
/// Bir kaydı hiç bitmeyecekmiş gibi çalar: sonu kısılırken başı onun üstüne açılır, dönüş duyulmaz.
/// Bunun için aynı dosya iki kez açılır; biri çalarken öteki başta hazır bekler.
/// </summary>
internal sealed class LoopDecoder : IDecoder
{
    private const double LongestBlend = 3;

    private readonly long _blendFrames;
    private IDecoder _current, _next;
    private float[] _ending = [];
    private long _blended = -1;     // geçişte kaçıncı karedeyiz; -1 ise geçiş yok

    public LoopDecoder(IDecoder first, IDecoder second)
    {
        (_current, _next) = (first, second);
        // Kısa kayıtta geçiş de kısadır; en çok dörtte biri kullanılır.
        _blendFrames = (long)(Math.Min(LongestBlend, first.Duration.TotalSeconds / 4) * first.SampleRate);
    }

    /// <summary>Dosyayı açar. Sonunun yeri kesin bilinsin diye süre hesabı beklenir; uzun kayıtta zaman alabilir.</summary>
    public static LoopDecoder Open(string path)
    {
        IDecoder first = StereoDecoder.Wrap(Decoders.Open(path));
        IDecoder? second = null;
        try
        {
            second = StereoDecoder.Wrap(Decoders.Open(path));
            first.WaitForExactDuration();
            second.WaitForExactDuration();
            return new LoopDecoder(first, second);
        }
        catch
        {
            first.Dispose();
            second?.Dispose();
            throw;
        }
    }

    public int SampleRate => _current.SampleRate;
    public int Channels => _current.Channels;
    public TimeSpan Duration => TimeSpan.Zero;
    public TimeSpan Position => TimeSpan.Zero;
    /// <summary>Sonu olmadığı için yayın gibi davranır: sarılmaz, hızlandırılmaz.</summary>
    public bool IsLive => true;
    public void Seek(TimeSpan position) { }

    public int Read(Span<float> buffer)
    {
        buffer = buffer[..(buffer.Length - buffer.Length % Channels)];
        if (buffer.IsEmpty) return 0;
        if (_blended >= 0) return ReadBlend(buffer);

        long untilBlend = (long)((_current.Duration - _current.Position).TotalSeconds * SampleRate) - _blendFrames;
        if (_blendFrames > 0 && untilBlend <= 0) { _blended = 0; return ReadBlend(buffer); }
        Span<float> part = _blendFrames > 0 ? buffer[..(int)Math.Min(buffer.Length, untilBlend * Channels)] : buffer;
        int read = _current.Read(part);
        if (read > 0) return read;
        // Süresi yanlış yazılmış kayıt beklenenden önce bitti: geçiş yapılamaz, doğrudan başa dönülür.
        Swap();
        return _current.Read(part);
    }

    private int ReadBlend(Span<float> buffer)
    {
        int count = (int)Math.Min(buffer.Length, (_blendFrames - _blended) * Channels);
        Span<float> output = buffer[..count];
        if (_ending.Length < count) _ending = new float[count];
        Span<float> ending = _ending.AsSpan(0, count);
        Fill(_next, output);
        Fill(_current, ending);
        for (int i = 0; i < count; i += Channels, _blended++)
        {
            (double rising, double falling) = Math.SinCos((double)_blended / _blendFrames * Math.PI / 2);
            for (int c = 0; c < Channels; c++) output[i + c] = (float)(output[i + c] * rising + ending[i + c] * falling);
        }
        if (_blended >= _blendFrames) Swap();
        return count;
    }

    /// <summary>İstenen kadar okur; kayıt biterse kalanı sessizliktir.</summary>
    private static void Fill(IDecoder decoder, Span<float> output)
    {
        int done = 0, read;
        while (done < output.Length && (read = decoder.Read(output[done..])) > 0) done += read;
        output[done..].Clear();
    }

    private void Swap()
    {
        _blended = -1;
        (_current, _next) = (_next, _current);
        _next.Seek(TimeSpan.Zero);
    }

    public void Dispose()
    {
        _current.Dispose();
        _next.Dispose();
    }
}
