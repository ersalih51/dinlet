using System.Buffers.Binary;
using Concentus;
using Concentus.Enums;

namespace Dinlet.Tests;

/// <summary>Testler için küçük bir OGG Opus yazıcısı. Paketler bilerek sayfa sınırlarında bölünür.</summary>
internal static class OpusWriter
{
    /// <param name="startFrame">Sayacın başlangıcı; canlı yayından kesilmiş kayıtları taklit eder.</param>
    public static void Write(string path, float[] mono48k, int channels, int preSkip = 312, long startFrame = 0)
    {
        OpusCodecFactory.AttemptToUseNativeLibrary = false;
        using IOpusEncoder encoder = OpusCodecFactory.CreateEncoder(48000, channels, OpusApplication.OPUS_APPLICATION_AUDIO);
        encoder.Bitrate = 96000;
        using FileStream file = File.Create(path);
        int sequence = 0;

        void Page(byte flags, long granule, byte[] lacing, byte[] data)
        {
            var page = new byte[27 + lacing.Length + data.Length];
            "OggS"u8.CopyTo(page);
            page[5] = flags;
            BinaryPrimitives.WriteInt64LittleEndian(page.AsSpan(6), granule);
            BinaryPrimitives.WriteInt32LittleEndian(page.AsSpan(14), 1234);
            BinaryPrimitives.WriteInt32LittleEndian(page.AsSpan(18), sequence++);
            page[26] = (byte)lacing.Length;
            lacing.CopyTo(page, 27);
            data.CopyTo(page, 27 + lacing.Length);
            file.Write(page);
        }

        var head = new byte[19];
        "OpusHead"u8.CopyTo(head);
        head[8] = 1;
        head[9] = (byte)channels;
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(10), (ushort)preSkip);
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(12), 48000);
        Page(2, 0, [19], head);
        byte[] tags = [.. "OpusTags"u8, 0, 0, 0, 0, 0, 0, 0, 0];
        Page(0, 0, [(byte)tags.Length], tags);

        // Bütün paketler tek bir parça dizisine yazılır, sonra her 120 parçada bir sayfa kesilir.
        var segments = new List<(byte Size, byte[] Data, long EndFrame)>();
        long total = mono48k.Length;
        long coded = 0;
        for (long at = 0; at < total + preSkip; at += 960)
        {
            var pcm = new float[960 * channels];
            for (int i = 0; i < 960; i++)
                for (int c = 0; c < channels; c++) pcm[i * channels + c] = at + i < total ? mono48k[at + i] : 0;
            var packet = new byte[4000];
            int length = encoder.Encode(pcm, 960, packet, packet.Length);
            coded += 960;
            int p = 0;
            for (; length - p >= 255; p += 255) segments.Add((255, packet[p..(p + 255)], -1));
            segments.Add(((byte)(length - p), packet[p..length], Math.Min(coded, total + preSkip) + startFrame));
        }
        bool continued = false;
        for (int i = 0; i < segments.Count; i += 120)
        {
            var part = segments.Skip(i).Take(120).ToList();
            bool last = i + 120 >= segments.Count;
            Page((byte)((continued ? 1 : 0) | (last ? 4 : 0)), part.Max(s => s.EndFrame),
                part.Select(s => s.Size).ToArray(), part.SelectMany(s => s.Data).ToArray());
            continued = part[^1].Size == 255;
        }
    }
}
