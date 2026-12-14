using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace Dinlet.Core;

/// <summary>Ses dosyasının içinde yazan bilgiler.</summary>
public sealed record Tags(string? Artist, string? Title, string? Album)
{
    /// <summary>"Sanatçı - Şarkı adı"; işe yarar bir ad yoksa null, o zaman dosya adı kullanılır.</summary>
    public string? DisplayName => Title is null ? null
        : Artist is null || Title.StartsWith(Artist + " - ", StringComparison.OrdinalIgnoreCase) ? Title : $"{Artist} - {Title}";
}

/// <summary>
/// Parça etiketlerini okur: ID3 (MP3, WAV, AIFF), Vorbis (FLAC, OGG, OPUS), MP4 (M4A, M4B, M4R) ve WMA.
/// Dosyaya hiçbir şey yazmaz, internete bağlanmaz. Dosyalar bozuk olabilir: her uzunluk denetlenir, kapak resmi gibi
/// büyük bölümler okunmadan atlanır, anlaşılmayan dosyada sessizce null döner.
/// </summary>
public static partial class TagReader
{
    private const int MaxText = 64 * 1024, MaxComments = 4 * 1024 * 1024, MaxParts = 2000;

    // Yalnızca internetteki kopyası olan (OneDrive gibi) dosya: okumak bütününü indirtir.
    private const FileAttributes NotOnDisk = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;

    public static Tags? Read(string path) => Read(path, out _);

    /// <param name="complete">Dosya gerçekten okunabildi; yanlışsa sonuç kalıcı sayılmamalı.</param>
    public static Tags? Read(string path, out bool complete)
    {
        complete = false;
        try
        {
            if ((File.GetAttributes(path) & NotOnDisk) != 0) return null;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
            Tags? tags;
            try { tags = Clean(ReadAny(file)); }
            catch (Exception e) when (e is not IOException) { tags = null; } // içi bozuk; yeniden okumak bir şey değiştirmez
            complete = true;
            return tags;
        }
        // Etiketsiz çalmak her zaman mümkündür; bu yüzden hiçbir okuma hatası kullanıcıya yansımaz.
        catch (Exception) { return null; }
    }

    private sealed class Found
    {
        public string? Artist, Title, Album;
        public bool Complete => Artist is not null && Title is not null && Album is not null;
    }

    private static Found ReadAny(Stream file)
    {
        var found = new Found();
        byte[] head = ReadAt(file, 0, 16);
        long start = 0;
        if (Is(head, 0, "ID3"))
        {
            start = ReadId3(file, 0, file.Length, found);
            head = ReadAt(file, start, 16); // kimi programlar FLAC dosyasının başına da ID3 koyar
        }
        if (Is(head, 0, "fLaC")) ReadFlac(file, start + 4, found);
        else if (Is(head, 0, "OggS")) ReadOgg(file, start, found);
        else if (Is(head, 0, "RIFF") && Is(head, 8, "WAVE")) ReadChunks(file, bigEndian: false, found);
        else if (Is(head, 0, "FORM") && Is(head, 8, "AIF")) ReadChunks(file, bigEndian: true, found);
        else if (Is(head, 4, "ftyp")) ReadMp4(file, found);
        else if (head.AsSpan().StartsWith(AsfHeader)) ReadAsf(file, found);
        else if (found.Title is null) ReadId3v1(file, found);
        return found;
    }

    // ---- Ortak yardımcılar ----

    private static byte[] ReadAt(Stream file, long offset, int count)
    {
        if (offset < 0 || offset >= file.Length) return [];
        var data = new byte[(int)Math.Min(count, file.Length - offset)];
        file.Position = offset;
        int read = file.ReadAtLeast(data, data.Length, false);
        return read == data.Length ? data : data[..read];
    }

    private static bool Is(byte[] data, int at, string text) =>
        data.Length >= at + text.Length && Encoding.Latin1.GetString(data, at, text.Length) == text;

    private static uint Big(byte[] data, int at) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));
    private static uint Little(byte[] data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));

    /// <summary>Birden çok sanatçı ayrı ayrı yazılmış olabilir.</summary>
    private static string Join(string? old, string value) => string.IsNullOrWhiteSpace(old) ? value : $"{old}, {value}";

    // ---- ID3 ----

    /// <returns>Etiketin dosyada bittiği yer.</returns>
    private static long ReadId3(Stream file, long start, long limit, Found found)
    {
        byte[] head = ReadAt(file, start, 10);
        if (head.Length < 10 || !Is(head, 0, "ID3")) return start;
        int version = head[3];
        long size = SyncSafe(head, 6), end = Math.Min(limit, start + 10 + size);
        if (version is < 2 or > 4) return end;

        Stream source = file;
        long at = start + 10, stop = end;
        if ((head[5] & 0x80) != 0 && version < 4)
        {
            source = new MemoryStream(Unsync(ReadAt(file, at, (int)Math.Min(size, MaxComments))));
            (at, stop) = (0, source.Length);
        }
        if ((head[5] & 0x40) != 0 && version > 2 && ReadAt(source, at, 4) is { Length: 4 } extra)
            at += version == 4 ? SyncSafe(extra, 0) : 4 + Big(extra, 0);

        int header = version == 2 ? 6 : 10;
        for (int i = 0; i < MaxParts && at + header < stop && !found.Complete; i++)
        {
            byte[] frame = ReadAt(source, at, header);
            if (frame.Length < header || frame[0] == 0) break;
            string id = Encoding.Latin1.GetString(frame, 0, version == 2 ? 3 : 4);
            long length = version switch
            {
                2 => frame[3] << 16 | frame[4] << 8 | frame[5],
                // Kimi programlar 2.4'te de düz uzunluk yazar; yüksek bit doluysa öyledir.
                4 when ((frame[4] | frame[5] | frame[6] | frame[7]) & 0x80) == 0 => SyncSafe(frame, 4),
                _ => Big(frame, 4),
            };
            at += header;
            if (length > stop - at) break;
            if (id is "TIT2" or "TT2" or "TPE1" or "TP1" or "TALB" or "TAL" && length is > 1 and < MaxText
                && Id3Text(ReadAt(source, at, (int)length), version, header == 10 ? frame[9] : (byte)0) is { } text)
            {
                if (id[1] == 'I' || id == "TT2") found.Title ??= text;
                else if (id[1] == 'P') found.Artist ??= text;
                else found.Album ??= text;
            }
            at += length;
        }
        return end;
    }

    private static long SyncSafe(byte[] b, int at) =>
        (b[at] & 0x7F) << 21 | (b[at + 1] & 0x7F) << 14 | (b[at + 2] & 0x7F) << 7 | b[at + 3] & 0x7F;

    /// <summary>ID3'ün araya kattığı sıfırları çıkarır.</summary>
    private static byte[] Unsync(byte[] data)
    {
        var result = new List<byte>(data.Length);
        for (int i = 0; i < data.Length; i++)
        {
            result.Add(data[i]);
            if (data[i] == 0xFF && i + 1 < data.Length && data[i + 1] == 0) i++;
        }
        return [.. result];
    }

    private static string? Id3Text(byte[] data, int version, byte flags)
    {
        int skip = 0;
        if (version == 4)
        {
            if ((flags & 0x0C) != 0) return null; // sıkıştırılmış ya da şifreli
            if ((flags & 0x40) != 0) skip++;
            if ((flags & 0x01) != 0) skip += 4;
        }
        else if (version == 3)
        {
            if ((flags & 0xC0) != 0) return null;
            if ((flags & 0x20) != 0) skip++;
        }
        if (data.Length < skip + 2) return null;
        data = data[skip..];
        if (version == 4 && (flags & 0x02) != 0) data = Unsync(data);
        byte[] body = data[1..];
        string text = data[0] switch
        {
            1 when body.Length >= 2 && body[0] == 0xFE && body[1] == 0xFF => Encoding.BigEndianUnicode.GetString(body, 2, body.Length - 2),
            1 => Encoding.Unicode.GetString(body),
            2 => Encoding.BigEndianUnicode.GetString(body),
            3 => Encoding.UTF8.GetString(body),
            // "Latin" denip Türkçe Windows harfleriyle yazılmış çok dosya vardır.
            _ => PlaylistFile.Decode(body),
        };
        return string.Join(", ", text.Trim('﻿').Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    private static void ReadId3v1(Stream file, Found found)
    {
        byte[] tag = file.Length < 128 ? [] : ReadAt(file, file.Length - 128, 128);
        if (!Is(tag, 0, "TAG")) return;
        string Field(int at) => PlaylistFile.Decode(tag.AsSpan(at, 30).ToArray()).Split('\0')[0].TrimEnd();
        string title = Field(3);
        // Alan 30 harfliktir; dolmuşsa ad büyük olasılıkla yarıda kesilmiştir, dosya adı daha iyidir.
        if (Encoding.UTF8.GetByteCount(title) >= 30 || title.Length >= 30) return;
        (found.Title, found.Artist, found.Album) = (title, found.Artist ?? Field(33), found.Album ?? Field(63));
    }

    // ---- FLAC ve OGG ----

    private static void ReadFlac(Stream file, long at, Found found)
    {
        for (int i = 0; i < MaxParts; i++)
        {
            byte[] head = ReadAt(file, at, 4);
            if (head.Length < 4) return;
            int length = head[1] << 16 | head[2] << 8 | head[3];
            if ((head[0] & 0x7F) == 4) { ReadComments(ReadAt(file, at + 4, Math.Min(length, MaxComments)), found); return; }
            if ((head[0] & 0x80) != 0) return;
            at += 4 + length;
        }
    }

    /// <summary>Etiketler ikinci pakettedir; paket birkaç sayfaya yayılabilir.</summary>
    private static void ReadOgg(Stream file, long at, Found found)
    {
        uint? serial = null;
        int packet = 0;
        using var comments = new MemoryStream();
        for (int i = 0; i < MaxParts && comments.Length < MaxComments; i++)
        {
            byte[] head = ReadAt(file, at, 27);
            if (head.Length < 27 || !Is(head, 0, "OggS")) break;
            byte[] lacing = ReadAt(file, at + 27, head[26]);
            byte[] data = ReadAt(file, at + 27 + lacing.Length, lacing.Sum(b => b));
            at += 27 + lacing.Length + data.Length;
            uint id = Little(head, 14);
            if ((serial ??= id) != id) continue;
            int from = 0;
            foreach (byte size in lacing)
            {
                if (from + size > data.Length) return;
                if (packet == 1) comments.Write(data, from, size);
                from += size;
                if (size < 255 && ++packet == 2) break;
            }
            if (packet >= 2) break;
        }
        byte[] all = comments.ToArray();
        if (Is(all, 0, "OpusTags")) ReadComments(all[8..], found);
        else if (Is(all, 1, "vorbis")) ReadComments(all[7..], found);
    }

    private static void ReadComments(byte[] data, Found found)
    {
        if (data.Length < 8) return;
        long at = 4L + Little(data, 0);
        if (at + 4 > data.Length) return;
        uint count = Little(data, (int)at);
        at += 4;
        string? artist = null;
        for (uint i = 0; i < count && i < MaxParts && at + 4 <= data.Length; i++)
        {
            uint length = Little(data, (int)at);
            at += 4;
            if (at + length > data.Length) break;
            if (length < MaxText)
            {
                string line = Encoding.UTF8.GetString(data, (int)at, (int)length);
                int equals = line.IndexOf('=');
                string value = line[(equals + 1)..].Trim();
                if (equals > 0 && value.Length > 0)
                    switch (line[..equals].ToUpperInvariant())
                    {
                        case "TITLE": found.Title ??= value; break;
                        case "ARTIST": artist = Join(artist, value); break;
                        case "ALBUM": found.Album ??= value; break;
                    }
            }
            at += length;
        }
        found.Artist ??= artist;
    }

    // ---- WAV ve AIFF ----

    private static void ReadChunks(Stream file, bool bigEndian, Found found)
    {
        long at = 12;
        for (int i = 0; i < MaxParts && !found.Complete; i++)
        {
            byte[] head = ReadAt(file, at, 8);
            if (head.Length < 8) return;
            string id = Encoding.Latin1.GetString(head, 0, 4);
            long length = bigEndian ? Big(head, 4) : Little(head, 4);
            at += 8;
            string Text() => PlaylistFile.Decode(ReadAt(file, at, (int)Math.Min(length, MaxText))).TrimEnd('\0');
            switch (id)
            {
                case "id3 " or "ID3 ": ReadId3(file, at, at + length, found); break;
                case "NAME" when bigEndian: found.Title ??= Text(); break;
                case "AUTH" when bigEndian: found.Artist ??= Text(); break;
                case "LIST" when !bigEndian && length < MaxComments: ReadInfo(ReadAt(file, at, (int)length), found); break;
            }
            at += length + (length & 1);
        }
    }

    private static void ReadInfo(byte[] data, Found found)
    {
        if (!Is(data, 0, "INFO")) return;
        for (long at = 4; at + 8 <= data.Length;)
        {
            string id = Encoding.Latin1.GetString(data, (int)at, 4);
            long length = Little(data, (int)at + 4);
            at += 8;
            if (at + length > data.Length) return;
            if (id is "INAM" or "IART" or "IPRD")
            {
                string text = PlaylistFile.Decode(data[(int)at..(int)(at + length)]).TrimEnd('\0');
                if (id == "INAM") found.Title ??= text;
                else if (id == "IART") found.Artist ??= text;
                else found.Album ??= text;
            }
            at += length + (length & 1);
        }
    }

    // ---- MP4 ----

    private static void ReadMp4(Stream file, Found found)
    {
        if (Atom(file, 0, file.Length, "moov") is not { } moov || Atom(file, moov.Start, moov.End, "udta") is not { } udta
            || Atom(file, udta.Start, udta.End, "meta") is not { } meta) return;
        // "meta" kutusunun başında çoğunlukla dört baytlık bir sürüm alanı bulunur.
        if ((Atom(file, meta.Start + 4, meta.End, "ilst") ?? Atom(file, meta.Start, meta.End, "ilst")) is not { } list) return;
        string? Text(string id)
        {
            if (Atom(file, list.Start, list.End, id) is not { } item || Atom(file, item.Start, item.End, "data") is not { } data) return null;
            long length = data.End - data.Start - 8;
            return length is > 0 and < MaxText ? Encoding.UTF8.GetString(ReadAt(file, data.Start + 8, (int)length)) : null;
        }
        (found.Title, found.Artist, found.Album) = (Text("©nam"), Text("©ART"), Text("©alb"));
    }

    private static (long Start, long End)? Atom(Stream file, long at, long end, string wanted)
    {
        for (int i = 0; i < MaxParts && at + 8 <= end; i++)
        {
            byte[] head = ReadAt(file, at, 16);
            if (head.Length < 8) return null;
            long size = Big(head, 0);
            int header = 8;
            if (size == 1 && head.Length == 16) { size = BinaryPrimitives.ReadInt64BigEndian(head.AsSpan(8)); header = 16; }
            else if (size == 0) size = end - at;
            if (size < header || size > end - at) return null;
            if (Is(head, 4, wanted)) return (at + header, at + size);
            at += size;
        }
        return null;
    }

    // ---- WMA ----

    private static readonly byte[] AsfHeader = [0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C];
    private static readonly byte[] AsfContent = [0x33, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C];

    private static void ReadAsf(Stream file, Found found)
    {
        long at = 30;
        for (int i = 0; i < MaxParts; i++)
        {
            byte[] head = ReadAt(file, at, 34);
            if (head.Length < 34) return;
            long size = BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(16));
            if (size < 24 || size > file.Length - at) return;
            if (head.AsSpan().StartsWith(AsfContent))
            {
                int title = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(24)), author = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(26));
                string Text(long from, int length) => Encoding.Unicode.GetString(ReadAt(file, from, length)).TrimEnd('\0');
                (found.Title, found.Artist) = (Text(at + 34, title), Text(at + 34 + title, author));
                return;
            }
            at += size;
        }
    }

    // ---- Ayıklama ----

    private static Tags? Clean(Found found)
    {
        string? title = CleanText(found.Title), artist = CleanText(found.Artist), album = CleanText(found.Album);
        if (artist is not null && NoArtist().IsMatch(artist)) artist = null;
        // CD'den kopyalayan programların yazdığı "Track 01" hiçbir şey anlatmaz.
        if (title is not null && (NoTitle().IsMatch(title) || artist is null && title.All(char.IsDigit))) title = null;
        return title is null && artist is null && album is null ? null : new Tags(artist, title, album);
    }

    internal static string? CleanText(string? text)
    {
        if (text is null) return null;
        text = Spaces().Replace(text, " ").Trim();
        if (text.Length > 200) text = text[..200].TrimEnd();
        return text.Any(char.IsLetterOrDigit) ? text : null;
    }

    [GeneratedRegex(@"[\s\p{C}]+")]
    private static partial Regex Spaces();
    [GeneratedRegex(@"^(audio ?track|track|parça|iz|titel|piste|pista|title)\s*[#.:-]?\s*\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoTitle();
    [GeneratedRegex(@"^\W*(unknown( artist)?|bilinmeyen( sanatçı)?)\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoArtist();
}
