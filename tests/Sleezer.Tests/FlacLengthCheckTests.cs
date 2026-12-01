using System.Buffers.Binary;
using NzbDrone.Plugin.Sleezer.Core.PostProcessing;
using Xunit;

namespace Sleezer.Tests;

// #270: a FLAC cut at a frame boundary decodes clean, so the decode check compares the decoded length with STREAMINFO.
public sealed class FlacLengthCheckTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sleezer-flac-length-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    // fLaC, then STREAMINFO (not the last block, 34 bytes, stereo 16-bit), then a few frame bytes.
    internal static byte[] FlacStart(int rate, long totalSamples, int maxBlock)
    {
        byte[] b = new byte[42 + 16];
        "fLaC"u8.CopyTo(b);
        b[7] = 34;
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(8), (ushort)maxBlock);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(10), (ushort)maxBlock);
        BinaryPrimitives.WriteUInt64BigEndian(b.AsSpan(18), ((ulong)rate << 44) | (1UL << 41) | (15UL << 36) | (ulong)totalSamples);
        return b;
    }

    private string Write(params byte[][] parts)
    {
        string path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".flac");
        File.WriteAllBytes(path, parts.SelectMany(p => p).ToArray());
        return path;
    }

    // As ffmpeg's -progress reports it: whole microseconds.
    private static TimeSpan Decoded(long samples, int rate) => TimeSpan.FromTicks(samples * 1_000_000 / rate * TimeSpan.TicksPerMicrosecond);

    [Fact]
    public void streaminfo_gives_the_rate_the_sample_count_and_the_largest_block()
    {
        Assert.Equal(new FlacStreamInfo(44100, 176400, 4096), FlacStreamInfo.Read(Write(FlacStart(44100, 176400, 4096))));
    }

    [Theory]
    [InlineData(0x00, 0)]
    [InlineData(0x10, 10)]
    public void an_id3v2_tag_in_front_is_skipped(byte flags, int footerLength)
    {
        byte[] tag = [(byte)'I', (byte)'D', (byte)'3', 4, 0, flags, 0, 0, 1, 72];

        Assert.Equal(new FlacStreamInfo(48000, 96000, 4608), FlacStreamInfo.Read(Write(tag, new byte[200 + footerLength], FlacStart(48000, 96000, 4608))));
    }

    public static TheoryData<string, byte[]> NotNativeFlac => new()
    {
        { "an MP3 behind its tag", [.. "ID3"u8, 4, 0, 0, 0, 0, 0, 2, 0, 0, 0xFF, 0xFB, 0x90, 0x00, .. new byte[60]] },
        { "an Ogg FLAC", [.. "OggS"u8, .. new byte[60]] },
        { "a FLAC whose first block is not STREAMINFO", [.. "fLaC"u8, 4, 0, 0, 34, .. new byte[60]] },
        { "a FLAC cut inside STREAMINFO", [.. "fLaC"u8, 0, 0, 0, 34, 0, 0, 0, 0] },
        { "a tag that runs past the end", [.. "ID3"u8, 4, 0, 0, 0x7F, 0x7F, 0x7F, 0x7F, .. new byte[60]] },
        { "a file shorter than a tag header", [.. "fLaC"u8] },
    };

    [Theory]
    [MemberData(nameof(NotNativeFlac))]
    public void a_file_that_is_not_native_flac_has_no_streaminfo(string file, byte[] bytes)
    {
        Assert.True(FlacStreamInfo.Read(Write(bytes)) is null, file);
    }

    // ffmpeg 4.4 and 6.1 stop their report at the last frame's start, so a whole file reads up to a block short.
    [Theory]
    [InlineData(176400)]
    [InlineData(176400 - 1296)]
    [InlineData(176400 - (2 * 4096))]
    public void audio_within_two_blocks_of_the_recorded_length_is_whole(long decodedSamples)
    {
        Assert.Null(new FlacStreamInfo(44100, 176400, 4096).Shortfall(Decoded(decodedSamples, 44100)));
    }

    [Fact]
    public void audio_more_than_two_blocks_short_names_both_lengths()
    {
        Assert.Equal(
            "Part of the audio is missing: it decodes to 2.02 s, but its FLAC header records 4.00 s",
            new FlacStreamInfo(44100, 176400, 4096).Shortfall(Decoded(89088, 44100)));
        Assert.NotNull(new FlacStreamInfo(44100, 176400, 4096).Shortfall(Decoded(176400 - (2 * 4096) - 1, 44100)));
    }

    [Theory]
    [InlineData(44100, 0)]
    [InlineData(0, 176400)]
    public void an_unknown_length_is_never_short(int rate, long totalSamples)
    {
        Assert.Null(new FlacStreamInfo(rate, totalSamples, 4096).Shortfall(TimeSpan.Zero));
    }

    // ffmpeg n9.1 with the decode check's arguments on a 75-minute FLAC: its first and last two reports.
    private const string Progress =
        "bitrate=N/A\ntotal_size=N/A\nout_time_us=628703492\nout_time_ms=628703492\nout_time=00:10:28.703492\ndup_frames=0\ndrop_frames=0\nspeed=1.26e+03x\nprogress=continue\n" +
        "bitrate=N/A\ntotal_size=N/A\nout_time_us=2629984943\nout_time_ms=2629984943\nout_time=00:43:49.984943\ndup_frames=0\ndrop_frames=0\nspeed=5.26e+03x\nprogress=continue\n" +
        "bitrate=N/A\ntotal_size=N/A\nout_time_us=4524173333\nout_time_ms=4524173333\nout_time=01:15:24.173333\ndup_frames=0\ndrop_frames=0\nspeed=5.24e+03x\nprogress=end\n";

    [Fact]
    public void the_decoded_length_is_the_last_progress_report()
    {
        TimeSpan end = TimeSpan.FromTicks(4524173333 * TimeSpan.TicksPerMicrosecond);

        Assert.Equal(end, FfmpegDecodeCheck.DecodedLength(Progress));
        Assert.Equal(end, FfmpegDecodeCheck.DecodedLength(Progress.Replace("\n", "\r\n")));
    }

    // The decode check's report on a whole 4 s FLAC from ffmpeg 3.4 (no out_time_us) and 6.1, and from 6.1 on a copy
    // with no audio frames (7.1 to n9.1 say N/A too).
    internal const string WholeOn34 =
        "bitrate=N/A\ntotal_size=N/A\nout_time_ms=4000000\nout_time=00:00:04.000000\ndup_frames=0\ndrop_frames=0\nspeed=2.96e+03x\nprogress=end\n";
    internal const string WholeOn61 =
        "bitrate=N/A\ntotal_size=0\nout_time_us=0\nout_time_ms=0\nout_time=00:00:00.000000\ndup_frames=0\ndrop_frames=0\nspeed=   0x\nprogress=continue\n" +
        "bitrate=N/A\ntotal_size=N/A\nout_time_us=3970612\nout_time_ms=3970612\nout_time=00:00:03.970612\ndup_frames=0\ndrop_frames=0\nspeed=2.27e+03x\nprogress=end\n";
    internal const string NoFramesOn61 =
        "bitrate=N/A\ntotal_size=0\nout_time_us=N/A\nout_time_ms=N/A\nout_time=N/A\ndup_frames=0\ndrop_frames=0\nspeed=N/A\nprogress=continue\n" +
        "bitrate=N/A\ntotal_size=N/A\nout_time_us=N/A\nout_time_ms=N/A\nout_time=N/A\ndup_frames=0\ndrop_frames=0\nspeed=N/A\nprogress=end\n";

    [Theory]
    [InlineData("")]
    [InlineData(WholeOn34)]
    public void there_is_no_decoded_length_without_an_out_time_us_report(string progress)
    {
        Assert.Null(FfmpegDecodeCheck.DecodedLength(progress));
    }

    [Fact]
    public void an_out_time_us_of_n_a_is_nothing_decoded()
    {
        Assert.Equal(TimeSpan.Zero, FfmpegDecodeCheck.DecodedLength(NoFramesOn61));
    }
}
