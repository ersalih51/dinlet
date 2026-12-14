using NAudio.MediaFoundation;
using System.Reflection;
using NAudio.Wave;
using NVorbis;

namespace Dinlet.Core.Audio;

/// <summary>Bir ses dosyasını çözüp ham ses örnekleri veren kaynak.</summary>
public interface IDecoder : IDisposable
{
    int SampleRate { get; }
    int Channels { get; }
    TimeSpan Duration { get; }
    TimeSpan Position { get; }
    void Seek(TimeSpan position);
    /// <summary>Okunan örnek sayısı; 0 ise kayıt bitmiştir.</summary>
    int Read(Span<float> buffer);
    /// <summary>Süre henüz tahminse kesinleşmesini bekler.</summary>
    void WaitForExactDuration() { }
    /// <summary>Sonu olmayan yayın; sarılamaz ve hızlandırılamaz.</summary>
    bool IsLive => false;
    /// <summary>Yayının kendi bildirdiği, o an çalan şarkı; bilinmiyorsa null.</summary>
    string? StreamTitle => null;
}

/// <summary>Kullanıcıya söylenebilecek, anlaşılır bir açma hatası.</summary>
public class AudioOpenException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Mono kaydı iki kanala aynen kopyalar. Windows da böyle yapar; burada yapılınca sağ sol denge ve mekân efektleri
/// mono kayıtlarda da çalışır.
/// </summary>
internal sealed class StereoDecoder(IDecoder inner) : IDecoder
{
    public int SampleRate => inner.SampleRate;
    public int Channels => 2;
    public TimeSpan Duration => inner.Duration;
    public TimeSpan Position => inner.Position;
    public bool IsLive => inner.IsLive;
    public string? StreamTitle => inner.StreamTitle;
    public void Seek(TimeSpan position) => inner.Seek(position);
    public void WaitForExactDuration() => inner.WaitForExactDuration();
    public void Dispose() => inner.Dispose();

    public int Read(Span<float> buffer)
    {
        int read = inner.Read(buffer[..(buffer.Length / 2)]);
        for (int i = read - 1; i >= 0; i--) buffer[2 * i] = buffer[2 * i + 1] = buffer[i];
        return read * 2;
    }

    public static IDecoder Wrap(IDecoder decoder) => decoder.Channels == 1 ? new StereoDecoder(decoder) : decoder;
}

public static class Decoders
{
    public static IDecoder Open(string path)
    {
        if (!File.Exists(path)) throw new AudioOpenException("Dosya bulunamadı");
        try
        {
            IDecoder decoder = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".mp3" => OpenMp3(path),
                ".ogg" or ".oga" or ".opus" => OpusFileDecoder.IsOpus(path) ? new OpusFileDecoder(path) : OpenStream(path, s => new VorbisDecoder(s)),
                ".aif" or ".aiff" => OpenStream(path, s => new WaveDecoder(new AiffFileReader(s), s)),
                _ => new WaveDecoder(OpenMediaFoundation(path)),
            };
            if (decoder.Channels is < 1 or > 8 || decoder.SampleRate is < 4000 or > 384000)
            {
                decoder.Dispose();
                throw new AudioOpenException("Dosyanın ses biçimi desteklenmiyor");
            }
            return decoder;
        }
        catch (AudioOpenException) { throw; }
        catch (UnauthorizedAccessException e) { throw new AudioOpenException("Dosyayı okuma izni yok", e); }
        catch (Exception e) { throw new AudioOpenException("Dosya bozuk ya da desteklenmiyor", e); }
    }

    /// <summary>Dosyayı kendimiz açarız: kitaplıklar bozuk dosyada hata verince dosyayı açık, yani kilitli bırakıyor.</summary>
    private static IDecoder OpenStream(string path, Func<Stream, IDecoder> open)
    {
        FileStream file = File.OpenRead(path);
        try { return open(file); }
        catch { file.Dispose(); throw; }
    }

    /// <summary>İnternet adresleri için: dosya denetimleri atlanır, biçimi Windows belirler.</summary>
    internal static IDecoder OpenWithMediaFoundation(string address) => new WaveDecoder(OpenMediaFoundation(address));

    private static IDecoder OpenMp3(string path)
    {
        try { return new Mp3Decoder(path); }
        // Uzantısı mp3 olup içeriği başka biçimde olan dosyalar için Windows'a bir şans daha ver.
        catch (Exception e) when (e is not UnauthorizedAccessException) { return new WaveDecoder(OpenMediaFoundation(path)); }
    }

    /// <summary>Windows'un kendi çözücüsü. 32 bit kayan noktalı çıkış istenir ki 24 bit kayıtlar da kayıpsız gelsin.</summary>
    private static MediaFoundationReader OpenMediaFoundation(string path)
    {
        MediaFoundationReader reader = OpenReader(path);
        try { FullBand.Apply(reader); }
        catch { reader.Dispose(); throw; }
        return reader;
    }

    private static MediaFoundationReader OpenReader(string path)
    {
        try
        {
            return new MediaFoundationReader(path, new MediaFoundationReader.MediaFoundationReaderSettings
            { RequestFloatOutput = true, SingleReaderObject = true });
        }
        catch (Exception)
        {
            return new MediaFoundationReader(path, new MediaFoundationReader.MediaFoundationReaderSettings
            { SingleReaderObject = true });
        }
    }

    /// <summary>
    /// HE-AAC kayıt ve yayınlarda tiz sesler ayrı saklanır; dosyanın başında yalnızca yarım örnekleme hızı yazar.
    /// NAudio o hızı zorladığı için tizler kaybolur. Burada hızı Windows'a bırakırız; iki katını seçerse onu kullanırız.
    /// NAudio bunu dışarıdan ayarlatmadığından iç alanlarına erişilir; alan adları değişirse kayıt eskisi gibi çalar
    /// ve Tam_bant testi uyarır.
    /// </summary>
    internal static class FullBand
    {
        private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        private const int FirstAudioStream = -3;

        private static readonly FieldInfo? Reader = Field("pReader"), Format = Field("waveFormat"), Length = Field("length");
        private static readonly MethodInfo? GetFormat = Method("GetCurrentWaveFormat"), GetLength = Method("GetLength");
        private static readonly MethodInfo? SetType = Reader?.FieldType.GetMethod("SetCurrentMediaType");
        private static readonly PropertyInfo? Pointer = typeof(MediaType).GetProperty("MediaFoundationObject", Hidden | BindingFlags.Public);

        public static bool Available => Pointer is not null && Reader is not null && Format is not null && Length is not null && GetFormat is not null
            && GetLength is not null && SetType is not null;

        public static void Apply(MediaFoundationReader reader)
        {
            WaveFormat old = reader.WaveFormat;
            if (old.SampleRate > 24000 || old.Encoding != WaveFormatEncoding.IeeeFloat || !Available) return;
            object source = Reader!.GetValue(reader)!;
            if (!Request(source, null)) return;
            var found = (WaveFormat)GetFormat!.Invoke(reader, [source])!;
            if (found.SampleRate == old.SampleRate * 2)
            {
                Format!.SetValue(reader, found);
                Length!.SetValue(reader, GetLength!.Invoke(reader, [source]));
            }
            else if (!Request(source, old)) throw new InvalidDataException("Ses biçimi ayarlanamadı");
        }

        private static bool Request(object source, WaveFormat? format)
        {
            using var type = new MediaType { MajorType = MediaTypes.MFMediaType_Audio, SubType = AudioSubtypes.MFAudioFormat_Float };
            if (format is not null) (type.SampleRate, type.ChannelCount) = (format.SampleRate, format.Channels);
            return (int)SetType!.Invoke(source, [FirstAudioStream, IntPtr.Zero, Pointer!.GetValue(type)])! >= 0;
        }

        private static FieldInfo? Field(string name) => typeof(MediaFoundationReader).GetField(name, Hidden);
        private static MethodInfo? Method(string name) => typeof(MediaFoundationReader).GetMethod(name, Hidden);
    }

    private sealed class WaveDecoder : IDecoder
    {
        private readonly WaveStream _stream;
        private readonly ISampleProvider _samples;

        private readonly Stream? _file;

        /// <param name="file">Okuyucunun kendisinin kapatmadığı dosya.</param>
        public WaveDecoder(WaveStream stream, Stream? file = null)
        {
            _stream = stream;
            _file = file;
            try { _samples = stream.ToSampleProvider(); }
            catch { stream.Dispose(); throw; }
        }

        public int SampleRate => _samples.WaveFormat.SampleRate;
        public int Channels => _samples.WaveFormat.Channels;
        public TimeSpan Duration => _stream.TotalTime;
        public TimeSpan Position => _stream.CurrentTime;
        public void Seek(TimeSpan position) => _stream.CurrentTime = position;
        public int Read(Span<float> buffer) => _samples.Read(buffer);
        public void Dispose() { _stream.Dispose(); _file?.Dispose(); }
    }

    /// <summary>Windows'ta OGG bileşeni her bilgisayarda bulunmadığı için OGG Vorbis burada çözülür.</summary>
    private sealed class VorbisDecoder(Stream file) : IDecoder
    {
        private readonly VorbisReader _reader = new(file, true);

        public int SampleRate => _reader.SampleRate;
        public int Channels => _reader.Channels;
        public TimeSpan Duration => _reader.TotalTime;
        public TimeSpan Position => _reader.TimePosition;
        public void Seek(TimeSpan position) => _reader.TimePosition = position;
        public int Read(Span<float> buffer) => _reader.ReadSamples(buffer);
        public void Dispose() => _reader.Dispose();
    }
}
