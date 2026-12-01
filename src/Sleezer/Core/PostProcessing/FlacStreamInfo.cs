using System.Buffers.Binary;
using System.Globalization;

namespace NzbDrone.Plugin.Sleezer.Core.PostProcessing;

/// <summary>What a native FLAC file's STREAMINFO block records about the whole stream.</summary>
internal sealed record FlacStreamInfo(int SampleRate, long TotalSamples, int MaxBlockSize)
{
    private const int Id3HeaderLength = 10;
    private const int StreamInfoOffset = 8;
    private const int StreamInfoLength = 34;

    /// <summary>The STREAMINFO of a native FLAC file, after any ID3v2 tag; null for any other file.</summary>
    public static FlacStreamInfo? Read(string path)
    {
        using FileStream file = File.OpenRead(path);
        byte[] id3 = new byte[Id3HeaderLength];
        _ = file.ReadAtLeast(id3, id3.Length, throwOnEndOfStream: false);
        file.Position = id3.AsSpan(0, 3).SequenceEqual("ID3"u8) ? Id3HeaderLength + Id3BodyLength(id3) : 0;

        byte[] head = new byte[StreamInfoOffset + StreamInfoLength];
        if (file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) < head.Length || !head.AsSpan(0, 4).SequenceEqual("fLaC"u8) || (head[4] & 0x7F) != 0)
            return null;

        ReadOnlySpan<byte> info = head.AsSpan(StreamInfoOffset);
        ulong packed = BinaryPrimitives.ReadUInt64BigEndian(info[10..]);
        return new((int)(packed >> 44), (long)(packed & 0xF_FFFF_FFFF), BinaryPrimitives.ReadUInt16BigEndian(info[2..]));
    }

    /// <summary>Why the decoded audio falls more than two blocks short of the recorded length; null when it doesn't, or the length is unknown (0).</summary>
    public string? Shortfall(TimeSpan decoded)
    {
        if (SampleRate == 0)
            return null;

        // Two blocks of slack: 4.4 and 6.1 report where the last frame starts, and whole files can decode a little short (#270).
        long decodedSamples = ((decoded.Ticks * SampleRate) + (TimeSpan.TicksPerSecond / 2)) / TimeSpan.TicksPerSecond;
        if (TotalSamples - decodedSamples <= 2L * MaxBlockSize)
            return null;

        return string.Create(CultureInfo.InvariantCulture, $"Part of the audio is missing: it decodes to {decoded.TotalSeconds:0.00} s, but its FLAC header records {(double)TotalSamples / SampleRate:0.00} s");
    }

    // Syncsafe size (7 bits a byte), plus a 10-byte footer when flag 0x10 is set.
    private static long Id3BodyLength(byte[] h) =>
        ((h[6] & 0x7F) << 21 | (h[7] & 0x7F) << 14 | (h[8] & 0x7F) << 7 | (h[9] & 0x7F)) + ((h[5] & 0x10) != 0 ? Id3HeaderLength : 0);
}
