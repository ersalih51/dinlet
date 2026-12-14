using System.Buffers.Binary;
using System.Text;
using Dinlet.Core;

namespace Dinlet.Tests;

public sealed class TagTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dinletetiket").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    private Tags? Read(params byte[][] parts)
    {
        string file = Path.Combine(_folder, "a.bin");
        File.WriteAllBytes(file, [.. parts.SelectMany(p => p)]);
        return TagReader.Read(file);
    }

    private static byte[] Ascii(string s) => Encoding.Latin1.GetBytes(s);
    private static byte[] Big(int n) { var b = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, n); return b; }
    private static byte[] Little(int n) => BitConverter.GetBytes(n);
    private static byte[] Safe(int n) => [(byte)(n >> 21 & 127), (byte)(n >> 14 & 127), (byte)(n >> 7 & 127), (byte)(n & 127)];
    private static byte[] Turkish(string s)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1254).GetBytes(s);
    }

    private static byte[] Frame(string id, byte encoding, byte[] text, bool v4 = false) =>
        [.. Ascii(id), .. v4 ? Safe(text.Length + 1) : Big(text.Length + 1), 0, 0, encoding, .. text];
    private static byte[] Id3(byte version, params byte[][] frames)
    {
        byte[] body = [.. frames.SelectMany(f => f), .. new byte[20]];
        return [.. Ascii("ID3"), version, 0, 0, .. Safe(body.Length), .. body];
    }

    private static byte[] Comments(params string[] lines) => [.. Little(3), .. Ascii("abc"), .. Little(lines.Length),
        .. lines.SelectMany(l => { byte[] b = Encoding.UTF8.GetBytes(l); return Little(b.Length).Concat(b); })];

    private static byte[] Atom(string id, params byte[][] body)
    {
        byte[] all = [.. body.SelectMany(b => b)];
        return [.. Big(all.Length + 8), .. Ascii(id), .. all];
    }

    [Fact]
    public void Id3_etiketleri_okunur()
    {
        byte[] picture = [.. Ascii("APIC"), .. Big(300_000), 0, 0, .. new byte[300_000]];
        Assert.Equal("Barış Manço - Gülpembe", Read(Id3(3, picture, Frame("TIT2", 1, [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("Gülpembe\0")]),
            Frame("TPE1", 0, Turkish("Barış Manço")), Frame("TALB", 0, Ascii("Yeni Bir Gun"))), new byte[500])!.DisplayName);
        Tags v4 = Read(Id3(4, Frame("TIT2", 3, Encoding.UTF8.GetBytes("Şarkı"), true), Frame("TPE1", 3, Encoding.UTF8.GetBytes("Ağ\0İz"), true)), new byte[500])!;
        Assert.Equal("Ağ, İz - Şarkı", v4.DisplayName);
        Assert.Equal("Eski", Read([.. Ascii("ID3"), 2, 0, 0, .. Safe(11)], [.. Ascii("TT2"), 0, 0, 5, 0, .. Ascii("Eski")], new byte[300])!.DisplayName);
    }

    [Fact]
    public void Eski_mp3_etiketi_okunur_ama_yarim_kalmis_ad_kullanilmaz()
    {
        byte[] Old(string title) => [.. new byte[1000], .. Ascii("TAG"), .. Turkish(title.PadRight(30, '\0')), .. Turkish("Sezen Aksu".PadRight(30, ' ')), .. new byte[65]];
        Assert.Equal("Sezen Aksu - Gidiyorum", Read(Old("Gidiyorum"))!.DisplayName);
        Assert.Null(Read(Old(new string('a', 30))));
    }

    [Fact]
    public void Flac_ogg_ve_opus_etiketleri_okunur()
    {
        byte[] c = Comments("title=Gökyüzü", "ARTIST=Bir", "ARTIST=İki", "ALBUM=Deneme", "bozuk");
        Assert.Equal(new Tags("Bir, İki", "Gökyüzü", "Deneme"), Read(Ascii("fLaC"), [0, 0, 0, 34], new byte[34], [0x84, 0, 0, (byte)c.Length], c));

        byte[] Page(byte[] data, byte[] lacing) => [.. Ascii("OggS"), 0, 0, .. new byte[8], 7, 0, 0, 0, .. new byte[8], (byte)lacing.Length, .. lacing, .. data];
        byte[] Packet(byte[] data) => Page(data, [.. Enumerable.Repeat((byte)255, data.Length / 255), (byte)(data.Length % 255)]);
        Assert.Equal("Bir, İki - Gökyüzü", Read(Packet([.. Ascii("OpusHead"), .. new byte[11]]), Packet([.. Ascii("OpusTags"), .. c]))!.DisplayName);
        // Uzun etiket paketi iki sayfaya bölünmüş
        byte[] big = [3, .. Ascii("vorbis"), .. Comments("X=" + new string('x', 400), "TITLE=Uzun")];
        byte[] two = [.. Page(big[..255], [255]), .. Page(big[255..], [(byte)Math.Min(255, big.Length - 255), .. big.Length >= 510 ? new[] { (byte)(big.Length - 510) } : []])];
        Assert.Equal("Uzun", Read(Packet([1, .. Ascii("vorbis"), .. new byte[23]]), two)!.DisplayName);
    }

    [Fact]
    public void M4a_wav_aiff_ve_wma_etiketleri_okunur()
    {
        byte[] Item(string id, string text) => Atom(id, Atom("data", Big(1), Big(0), Encoding.UTF8.GetBytes(text)));
        byte[] list = Atom("ilst", Item("\u00A9nam", "Bölüm 3"), Item("\u00A9ART", "Yaşar Kemal"));
        byte[] file = [.. Atom("ftyp", Ascii("M4A ")), .. Atom("mdat", new byte[5000]), .. Atom("moov", Atom("mvhd", new byte[20]), Atom("udta", Atom("meta", Big(0), list)))];
        Assert.Equal("Yaşar Kemal - Bölüm 3", Read(file)!.DisplayName);
        Assert.Equal("Yaşar Kemal - Bölüm 3", Read([.. Atom("ftyp", Ascii("qt  ")), .. Atom("moov", Atom("udta", Atom("meta", list)))])!.DisplayName);

        Assert.Equal("Ses", Read(Ascii("RIFF"), Little(0), Ascii("WAVEdata"), Little(3), new byte[4], Ascii("LIST"), Little(16), Ascii("INFOINAM"), Little(4), Ascii("Ses\0"))!.DisplayName);
        Assert.Equal("Ses", Read(Ascii("FORM"), Big(0), Ascii("AIFFNAME"), Big(3), Ascii("Ses\0"))!.DisplayName);

        byte[] title = Encoding.Unicode.GetBytes("Türkü\0"), author = Encoding.Unicode.GetBytes("Ozan\0");
        byte[] id = [0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9, 0, 0xAA, 0, 0x62, 0xCE, 0x6C];
        Assert.Equal("Ozan - Türkü", Read([0x30, .. id], new byte[14], [0x33, .. id], BitConverter.GetBytes(34L + title.Length + author.Length),
            [(byte)title.Length, 0, (byte)author.Length, 0, 0, 0, 0, 0, 0, 0], title, author)!.DisplayName);
    }

    [Fact]
    public void Ise_yaramayan_etiketler_sayilmaz()
    {
        string? Name(string title, string artist) => Read(Id3(3, Frame("TIT2", 0, Ascii(title)), Frame("TPE1", 0, Ascii(artist))), new byte[200])?.DisplayName;
        Assert.Null(Name("Track 01", "Sanatci"));
        Assert.Null(Name("  ", "Sanatci"));
        Assert.Equal("Ad", Name("Ad", "Unknown Artist"));
        Assert.Equal("Sanatci - Ad", Name("Sanatci - Ad", "Sanatci"));
        Assert.Equal("Iki satir", Name("Iki\r\nsatir", ""));
        Assert.Null(TagReader.Read(Path.Combine(_folder, "yok.mp3")));
    }

    [Fact]
    public void Bozuk_dosya_hata_vermez_ve_takilmaz()
    {
        var random = new Random(5);
        string[] starts = ["ID3\x03\0\0", "ID3\x04\0\xC0", "ID3\x02\0\x80", "fLaC", "OggS", "RIFF\0\0\0\0WAVELIST", "FORM\0\0\0\0AIFFNAME", "\0\0\0\x18ftypM4A ", "TAG"];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 3000; i++)
        {
            var noise = new byte[random.Next(0, 600)];
            random.NextBytes(noise);
            if (i % 3 == 0) Array.Clear(noise, 0, noise.Length / 2);
            if (i % 5 == 0) Array.Fill(noise, (byte)255);
            Read(Ascii(starts[i % starts.Length]), noise);
        }
        Assert.True(clock.Elapsed.TotalSeconds < 20);
    }
}
