using NzbDrone.Plugin.Sleezer.Core.PostProcessing;
using Xunit;

namespace Sleezer.Tests;

public class FfmpegErrorFormatterTests
{
    [Fact]
    public void CleanFfmpegErrors_returns_default_for_empty_stderr()
    {
        Assert.Equal("Non-zero exit code", FfmpegErrorFormatter.CleanFfmpegErrors(""));
        Assert.Equal("Non-zero exit code", FfmpegErrorFormatter.CleanFfmpegErrors("   \n"));
    }

    [Fact]
    public void CleanFfmpegErrors_strips_codec_address_prefixes()
    {
        string stderr = "[mp3 @ 0x7f8a4c00] Header missing\n[mp3 @ 0x7f8a4c00] invalid frame";
        string result = FfmpegErrorFormatter.CleanFfmpegErrors(stderr);
        Assert.DoesNotContain("@", result);
        Assert.DoesNotContain("0x", result);
        Assert.Contains("Header missing", result);
        Assert.Contains("invalid frame", result);
    }

    [Fact]
    public void CleanFfmpegErrors_deduplicates_repeated_lines()
    {
        string stderr = "[mp3 @ 0x1] Same error\n[mp3 @ 0x2] Same error\n[mp3 @ 0x3] Same error\n";
        Assert.Equal("Same error", FfmpegErrorFormatter.CleanFfmpegErrors(stderr));
    }

    [Theory]
    [InlineData("[mov,mp4,m4a,3gp,3g2,mj2 @ 0x5581f2a3c840] stream 0, offset 0x2c4f1: partial file\n", "stream 0, offset 0x2c4f1: partial file")]
    [InlineData("[in#0/mov,mp4,m4a,3gp,3g2,mj2 @ 0x5581f2a3c840] Error during demuxing: Invalid data found when processing input\n", "Error during demuxing: Invalid data found when processing input")]
    public void CleanFfmpegErrors_strips_the_m4a_demuxers_comma_separated_prefix(string stderr, string expected)
    {
        Assert.Equal(expected, FfmpegErrorFormatter.CleanFfmpegErrors(stderr));
    }

    [Fact]
    public void CleanFfmpegErrors_keeps_a_pipe_inside_an_error_line()
    {
        string stderr = "[in#0 @ 0x1] Error opening input file /music/Artist|Name - Track.flac.\n";
        Assert.Equal("Error opening input file /music/Artist|Name - Track.flac.", FfmpegErrorFormatter.CleanFfmpegErrors(stderr));
    }

    [Fact]
    public void CleanFfmpegErrors_joins_newline_separated_distinct_errors_with_pipes()
    {
        string stderr = "[a @ 0x1] First\n[b @ 0x2] Second";
        Assert.Equal("First | Second", FfmpegErrorFormatter.CleanFfmpegErrors(stderr));
    }

    // Captured from ffmpeg n9.0.2 (Lidarr's /config/ffmpeg) on files with 3 KB of random bytes mid-stream.
    internal const string DamagedFlacStderr =
        "[flac @ 0x1460e3582c40] invalid subframe padding\n" +
        "[flac @ 0x1460e3582c40] decode_frame() failed\n" +
        "[aist#0:0/flac @ 0x1460e357fe40] [dec:flac @ 0x1460e3589500] Decoding error: Invalid data found when processing input\n" +
        "[aist#0:0/flac @ 0x1460e357fe40] [dec:flac @ 0x1460e3589500] Error processing packet in decoder: Invalid data found when processing input\n" +
        "[aist#0:0/flac @ 0x1460e357fe40] [dec:flac @ 0x1460e3589500] Task finished with error code: -1094995529 (Invalid data found when processing input)\n" +
        "[aist#0:0/flac @ 0x1460e357fe40] [dec:flac @ 0x1460e3589500] Terminating thread with return code -1094995529 (Invalid data found when processing input)\n";

    private const string DamagedMp3Stderr =
        "[mp3float @ 0x152c41c64440] Header missing\n" +
        "[aist#0:0/mp3 @ 0x152c41c41840] [dec:mp3float @ 0x152c41c66500] Error submitting packet to decoder: Invalid data found when processing input\n" +
        "[aist#0:0/mp3 @ 0x152c41c41840] [dec:mp3float @ 0x152c41c66500] Error processing packet in decoder: Invalid data found when processing input\n" +
        "[aist#0:0/mp3 @ 0x152c41c41840] [dec:mp3float @ 0x152c41c66500] Task finished with error code: -1094995529 (Invalid data found when processing input)\n" +
        "[aist#0:0/mp3 @ 0x152c41c41840] [dec:mp3float @ 0x152c41c66500] Terminating thread with return code -1094995529 (Invalid data found when processing input)\n";

    [Fact]
    public void CleanFfmpegErrors_keeps_only_the_decoder_error_from_a_damaged_flac()
    {
        Assert.Equal("invalid subframe padding", FfmpegErrorFormatter.CleanFfmpegErrors(DamagedFlacStderr));
    }

    [Fact]
    public void CleanFfmpegErrors_keeps_only_the_decoder_error_from_a_damaged_mp3()
    {
        Assert.Equal("Header missing", FfmpegErrorFormatter.CleanFfmpegErrors(DamagedMp3Stderr));
    }

    // ffmpeg n9.1 words the last two follow-on lines differently: a FLAC with 3 KB of random bytes mid-stream, then a damaged MP3.
    [Theory]
    [InlineData(
        "[flac @ 0x14fb8db90840] invalid subframe padding\n" +
        "[flac @ 0x14fb8db90840] decode_frame() failed\n" +
        "[aist#0:0/flac @ 0x14fb8dcd3440] [dec:flac @ 0x14fb8dcc9680] Decoding error: Invalid data found when processing input\n" +
        "[aist#0:0/flac @ 0x14fb8dcd3440] [dec:flac @ 0x14fb8dcc9680] Error processing packet in decoder: Invalid data found when processing input\n" +
        "[aist#0:0/flac @ 0x14fb8dcd3440] [dec:flac @ 0x14fb8dcc9680] Task finished with error: Invalid data found when processing input\n" +
        "[aist#0:0/flac @ 0x14fb8dcd3440] [dec:flac @ 0x14fb8dcc9680] Terminating thread with error: Invalid data found when processing input\n",
        "invalid subframe padding")]
    [InlineData(
        "[mp3float @ 0x14d447ff1800] Header missing\n" +
        "[aist#0:0/mp3 @ 0x14d447ff8640] [dec:mp3float @ 0x14d447ff6b80] Error submitting packet to decoder: Invalid data found when processing input\n" +
        "[aist#0:0/mp3 @ 0x14d447ff8640] [dec:mp3float @ 0x14d447ff6b80] Error processing packet in decoder: Invalid data found when processing input\n" +
        "[aist#0:0/mp3 @ 0x14d447ff8640] [dec:mp3float @ 0x14d447ff6b80] Task finished with error: Invalid data found when processing input\n" +
        "[aist#0:0/mp3 @ 0x14d447ff8640] [dec:mp3float @ 0x14d447ff6b80] Terminating thread with error: Invalid data found when processing input\n",
        "Header missing")]
    public void CleanFfmpegErrors_keeps_only_the_decoder_error_from_ffmpeg_9_1(string stderr, string expected)
    {
        Assert.Equal(expected, FfmpegErrorFormatter.CleanFfmpegErrors(stderr));
    }

    [Fact]
    public void CleanFfmpegErrors_keeps_each_distinct_decoder_error_once_in_order()
    {
        // Several bad frames before -xerror stopped, as logged for real FLACs, plus the muxer's dts complaint.
        string stderr =
            "[flac @ 0x1] invalid residual\n" +
            "[flac @ 0x1] decode_frame() failed\n" +
            "[flac @ 0x1] invalid sync code\n" +
            "[flac @ 0x1] invalid frame header\n" +
            "[flac @ 0x1] decode_frame() failed\n" +
            "[flac @ 0x1] invalid sync code\n" +
            "[flac @ 0x1] invalid frame header\n" +
            "[aist#0:0/flac @ 0x2] [dec:flac @ 0x3] Decoding error: Invalid data found when processing input\n" +
            "[out#0/null @ 0x4] Application provided invalid, non monotonically increasing dts to muxer in stream 0: 5967360 >= 3720816\n" +
            "[aist#0:0/flac @ 0x2] [dec:flac @ 0x3] Task finished with error code: -1094995529 (Invalid data found when processing input)\n";

        Assert.Equal("invalid residual | invalid sync code | invalid frame header", FfmpegErrorFormatter.CleanFfmpegErrors(stderr));
    }

    [Fact]
    public void CleanFfmpegErrors_falls_back_to_the_first_line_when_ffmpeg_printed_only_follow_on_lines()
    {
        string stderr =
            "[aist#0:0/mp3 @ 0x1] [dec:mp3float @ 0x2] Error submitting packet to decoder: Invalid data found when processing input\n" +
            "[aist#0:0/mp3 @ 0x1] [dec:mp3float @ 0x2] Error processing packet in decoder: Invalid data found when processing input\n" +
            "[aist#0:0/mp3 @ 0x1] [dec:mp3float @ 0x2] Terminating thread with return code -1094995529 (Invalid data found when processing input)\n";

        Assert.Equal("Error submitting packet to decoder: Invalid data found when processing input", FfmpegErrorFormatter.CleanFfmpegErrors(stderr));
    }

    [Fact]
    public void CleanFfmpegErrors_drops_old_ffmpegs_error_while_decoding_line()
    {
        // ffmpeg 4.x-6.x prints this unprefixed line after the decoder's own error.
        string stderr =
            "[mp3float @ 0x1] Header missing\n" +
            "Error while decoding stream #0:0: Invalid data found when processing input\n";

        Assert.Equal("Header missing", FfmpegErrorFormatter.CleanFfmpegErrors(stderr));
    }

    [Fact]
    public void CleanFfmpegErrors_falls_back_past_the_muxers_dts_line()
    {
        string stderr =
            "[out#0/null @ 0x4] Application provided invalid, non monotonically increasing dts to muxer in stream 0: 5967360 >= 3720816\n" +
            "[aist#0:0/flac @ 0x2] [dec:flac @ 0x3] Decoding error: Invalid data found when processing input\n";

        Assert.Equal("Decoding error: Invalid data found when processing input", FfmpegErrorFormatter.CleanFfmpegErrors(stderr));
    }

    [Fact]
    public void CleanFfmpegErrors_keeps_a_decoder_error_that_quotes_ffmpegs_generic_text()
    {
        string stderr =
            "[flac @ 0x1] invalid sync code\n" +
            "[mjpeg @ 0x2] unable to decode APP fields: Invalid data found when processing input\n";

        Assert.Equal(
            "invalid sync code | unable to decode APP fields: Invalid data found when processing input",
            FfmpegErrorFormatter.CleanFfmpegErrors(stderr));
    }

    [Fact]
    public void DecodeFailureReason_puts_plain_words_before_the_decoder_error()
    {
        Assert.Equal("Audio won't decode (invalid subframe padding)", FfmpegErrorFormatter.DecodeFailureReason(DamagedFlacStderr, 1));
    }

    // #270: a FLAC whose last frame CRC-16 has one bit flipped, under n9.1 (both passes), 6.1 and 8.0.1; one Ogg page CRC
    // flipped, under 6.1 and n9.1 (each with ffmpeg's repeat line); then MP3's and the frame header's own wording.
    [Theory]
    [InlineData(
        "[flac @ 0x14cb59f72440] CRC error at PTS 95232\n" +
        "[aist#0:0/flac @ 0x14cb5a16e880] [dec:flac @ 0x14cb5a16fe80] Decoding error: Invalid data found when processing input\n" +
        "[aist#0:0/flac @ 0x14cb5a16e880] [dec:flac @ 0x14cb5a16fe80] Error processing packet in decoder: Invalid data found when processing input\n" +
        "[aist#0:0/flac @ 0x14cb5a16e880] [dec:flac @ 0x14cb5a16fe80] Task finished with error: Invalid data found when processing input\n" +
        "[aist#0:0/flac @ 0x14cb5a16e880] [dec:flac @ 0x14cb5a16fe80] Terminating thread with error: Invalid data found when processing input\n", 183)]
    [InlineData("[in#0 @ 0x14b5b52b9840] Could not read mimetype from an attached picture.\n[flac @ 0x14b5b50b2440] CRC error at PTS 95232\n", 0)]
    [InlineData(
        "[flac @ 0xc0317d538190] CRC error at PTS 92160\n" +
        "[aist#0:0/flac @ 0xc0317d5324d0] Decoding error: Invalid data found when processing input\n" +
        "[aist#0:0/flac @ 0xc0317d5324d0] Error processing packet in decoder: Invalid data found when processing input\n" +
        "[aist#0:0/flac @ 0xc0317d5324d0] Decoder thread returned error: Invalid data found when processing input\n", 0)]
    [InlineData(
        "[flac @ 0xc402aa309930] CRC error at PTS 92160\n" +
        "[aist#0:0/flac @ 0xc402aa2e3f80] [dec:flac @ 0xc402aa2e5ec0] Decoding error: Invalid data found when processing input\n" +
        "[aist#0:0/flac @ 0xc402aa2e3f80] [dec:flac @ 0xc402aa2e5ec0] Error processing packet in decoder: Invalid data found when processing input\n" +
        "[aist#0:0/flac @ 0xc402aa2e3f80] [dec:flac @ 0xc402aa2e5ec0] Task finished with error code: -1094995529 (Invalid data found when processing input)\n" +
        "[aist#0:0/flac @ 0xc402aa2e3f80] [dec:flac @ 0xc402aa2e5ec0] Terminating thread with return code -1094995529 (Invalid data found when processing input)\n", 183)]
    [InlineData("[ogg @ 0xbed3a4a579b0] CRC mismatch!\n    Last message repeated 2 times\n", 0)]
    [InlineData("[in#0 @ 0x146f9e531840] CRC mismatch!\n    Last message repeated 1 times\n[in#0/ogg @ 0x146f9e531840] CRC mismatch!\n", 0)]
    [InlineData("[mp3float @ 0x1] CRC mismatch 1A2B!\n", 0)]
    [InlineData("[flac @ 0x1] header crc mismatch\n", 183)]
    public void DecodeFailureReason_says_a_checksum_does_not_match(string stderr, int exitCode)
    {
        Assert.Equal("Part of the audio is damaged: a checksum doesn't match", FfmpegErrorFormatter.DecodeFailureReason(stderr, exitCode));
    }

    // n9.1's cover-art pass (crccheck, no explode) decodes on past bad checksums; the first 3 of its 33 CRC lines.
    [Fact]
    public void DecodeFailureReason_names_the_other_error_beside_a_checksum()
    {
        string stderr =
            "[flac @ 0x14874e2cc800] CRC error at PTS -9223372036854775808\n" +
            "[flac @ 0x14874e4eb400] CRC error at PTS -9223372036854775808\n" +
            "[flac @ 0x14874e3ff440] CRC error at PTS 28672\n" +
            "[flac @ 0x14874e3b0440] invalid coeff precision\n" +
            "[flac @ 0x14874e3b0440] decode_frame() failed\n" +
            "[aist#0:0/flac @ 0x14874e4f3440] [dec:flac @ 0x14874e4e9680] Decoding error: Invalid data found when processing input\n" +
            "[aist#0:0/flac @ 0x14874e4f3440] [dec:flac @ 0x14874e4e9680] Error processing packet in decoder: Invalid data found when processing input\n" +
            "[aist#0:0/flac @ 0x14874e4f3440] [dec:flac @ 0x14874e4e9680] Task finished with error: Invalid data found when processing input\n" +
            "[aist#0:0/flac @ 0x14874e4f3440] [dec:flac @ 0x14874e4e9680] Terminating thread with error: Invalid data found when processing input\n";

        Assert.Equal(
            "Audio won't decode (invalid coeff precision), and a checksum doesn't match",
            FfmpegErrorFormatter.DecodeFailureReason(stderr, 183));
    }

    // n9.1 on an empty 8 KB download in a folder whose name holds "CRC Error": no checksum was checked.
    [Fact]
    public void DecodeFailureReason_makes_no_checksum_claim_from_the_input_path()
    {
        string stderr =
            "[in#0 @ 0x14cfc26cf840] Failed to find two consecutive MPEG audio frames.\n" +
            "[in#0 @ 0x14cfc26cf080] Error opening input: Invalid data found when processing input\n" +
            "Error opening input file /downloads/Artist - CRC Error (2020)/01.mp3.\n" +
            "Error opening input files: Invalid data found when processing input\n";

        Assert.Equal(
            "Audio won't decode (Failed to find two consecutive MPEG audio frames. | Error opening input: Invalid data found when processing input" +
            " | Error opening input file /downloads/Artist - CRC Error (2020)/01.mp3. | Error opening input files: Invalid data found when processing input)",
            FfmpegErrorFormatter.DecodeFailureReason(stderr, 183));
    }

    [Fact]
    public void CleanFfmpegErrors_drops_ffmpegs_repeat_line()
    {
        Assert.Equal("CRC mismatch!", FfmpegErrorFormatter.CleanFfmpegErrors("[ogg @ 0xbed3a4a579b0] CRC mismatch!\n    Last message repeated 2 times\n"));
    }

    [Fact]
    public void DecodeFailureReason_leaves_tag_noise_out_of_a_real_decode_error()
    {
        string stderr = "Incorrect BOM value\n[mp3float @ 0x1] Header missing\nError reading comment frame, skipped\n";

        Assert.Equal("Audio won't decode (Header missing)", FfmpegErrorFormatter.DecodeFailureReason(stderr, 1));
    }

    [Fact]
    public void DecodeFailureReason_says_the_audio_has_errors_when_ffmpeg_decoded_to_the_end()
    {
        Assert.Equal(
            "Audio has decode errors (overread, skip -5 enddists for 3)",
            FfmpegErrorFormatter.DecodeFailureReason("[mp3float @ 0x1] overread, skip -5 enddists for 3\n", 0));
    }

    [Fact]
    public void DecodeFailureReason_names_a_damaged_tag_or_cover_art_when_that_is_all_ffmpeg_printed()
    {
        string stderr = "[flac @ 0x1] Could not read mimetype from an attached picture\n";

        Assert.Equal(
            "Damaged tag or cover art (Could not read mimetype from an attached picture)",
            FfmpegErrorFormatter.DecodeFailureReason(stderr, 1));
    }

    [Fact]
    public void DecodeFailureReason_names_a_cover_art_jpeg_error_as_cover_art()
    {
        string stderr = "[mjpeg @ 0x2] unable to decode APP fields: Invalid data found when processing input\n";

        Assert.Equal(
            "Damaged tag or cover art (unable to decode APP fields: Invalid data found when processing input)",
            FfmpegErrorFormatter.DecodeFailureReason(stderr, 1));
    }

    [Fact]
    public void DecodeFailureReason_keeps_the_audio_decoders_line_beside_a_cover_art_error()
    {
        string stderr =
            "[mjpeg @ 0x2] unable to decode APP fields: Invalid data found when processing input\n" +
            "[aist#0:0/mp3 @ 0x1] [dec:mp3float @ 0x3] Error submitting packet to decoder: Invalid data found when processing input\n";

        Assert.Equal(
            "Audio won't decode (Error submitting packet to decoder: Invalid data found when processing input)",
            FfmpegErrorFormatter.DecodeFailureReason(stderr, 1));
    }

    [Fact]
    public void DecodeFailureReason_gives_the_exit_code_when_ffmpeg_printed_nothing()
    {
        Assert.Equal("ffmpeg failed with exit code 69", FfmpegErrorFormatter.DecodeFailureReason("", 69));
    }

    [Fact]
    public void LogExcerpt_keeps_the_first_20_lines_and_counts_the_rest()
    {
        string stderr = string.Concat(Enumerable.Range(1, 25).Select(i => $"[flac @ 0x1] line {i}\n"));

        string excerpt = FfmpegErrorFormatter.LogExcerpt(stderr);

        Assert.StartsWith("[flac @ 0x1] line 1\n[flac @ 0x1] line 2\n", excerpt);
        Assert.EndsWith("[flac @ 0x1] line 20\n(5 more lines)", excerpt);
        Assert.DoesNotContain("line 21", excerpt);
    }

    [Fact]
    public void LogExcerpt_keeps_short_stderr_whole()
    {
        Assert.Equal("[flac @ 0x1] a\n[flac @ 0x1] b", FfmpegErrorFormatter.LogExcerpt("[flac @ 0x1] a\n[flac @ 0x1] b\n"));
    }

    [Fact]
    public void CleanFfmpegErrors_collapses_whitespace()
    {
        string stderr = "[x @ 0x1]    Error   with    gaps";
        string result = FfmpegErrorFormatter.CleanFfmpegErrors(stderr);
        Assert.Equal("Error with gaps", result);
    }

    [Fact]
    public void CleanFfmpegErrors_returns_default_when_only_prefixes_present()
    {
        // Hypothetical stderr that's all prefix and no content — shouldn't crash, should fall back.
        string stderr = "[mp3 @ 0x1]  \n[aac @ 0x2]  ";
        string result = FfmpegErrorFormatter.CleanFfmpegErrors(stderr);
        Assert.Equal("Non-zero exit code", result);
    }

    [Theory]
    [InlineData("Incorrect BOM value")]
    [InlineData("Incorrect BOM value: 0x1234")]
    [InlineData("Cannot read BOM value, input too short 1")]
    [InlineData("Error reading comment frame, skipped")]
    [InlineData("Error reading lyrics, skipped")]
    [InlineData("Error reading frame TXXX, skipped")]
    public void IsBenignMetadataNoise_flags_id3_tag_parse_lines(string line)
    {
        Assert.True(FfmpegErrorFormatter.IsBenignMetadataNoise(line));
    }

    [Theory]
    [InlineData("Header missing")]
    [InlineData("Invalid data found when processing input")]
    [InlineData("[mp3 @ 0x1] invalid new backstep -1")]
    [InlineData("Error while decoding stream #0:0: Invalid data found when processing input")]
    [InlineData("big_values too big")]
    public void IsBenignMetadataNoise_does_not_flag_real_decode_errors(string line)
    {
        Assert.False(FfmpegErrorFormatter.IsBenignMetadataNoise(line));
    }

    [Fact]
    public void StripBenignMetadataNoise_removes_id3_only_stderr_leaving_nothing()
    {
        // The exact stderr an old ffmpeg (4.x-6.x) emits for the Solomun/Sambada
        // bad-comment-tag file. Audio decodes clean, so this must NOT read as corrupt.
        string stderr = "Incorrect BOM value\nError reading comment frame, skipped";
        Assert.Equal(string.Empty, FfmpegErrorFormatter.StripBenignMetadataNoise(stderr));
    }

    // The cover-art pass on a clean FLAC with two unreadable pictures, under 6.1 and n9.1.
    [Theory]
    [InlineData("[flac @ 0xb7ac05aae980] Could not read mimetype from an attached picture.\n    Last message repeated 1 times\n")]
    [InlineData("[in#0 @ 0x14f86161b840] Could not read mimetype from an attached picture.\n    Last message repeated 1 times\n")]
    public void StripBenignMetadataNoise_drops_the_repeat_of_a_benign_line(string stderr)
    {
        Assert.Equal(string.Empty, FfmpegErrorFormatter.StripBenignMetadataNoise(stderr));
    }

    [Fact]
    public void StripBenignMetadataNoise_preserves_real_decoder_errors()
    {
        string stderr = "[mp3 @ 0x1] invalid new backstep -1";
        string result = FfmpegErrorFormatter.StripBenignMetadataNoise(stderr);
        Assert.Contains("invalid new backstep -1", result);
    }

    [Fact]
    public void StripBenignMetadataNoise_keeps_real_error_mixed_with_benign_noise()
    {
        // A bad tag AND real corruption in the same file: the real error must survive
        // so the scanner still fails closed.
        string stderr = "Incorrect BOM value\nHeader missing\nError reading comment frame, skipped";
        string result = FfmpegErrorFormatter.StripBenignMetadataNoise(stderr);
        Assert.Equal("Header missing", result);
    }

    [Fact]
    public void StripBenignMetadataNoise_returns_empty_for_blank_input()
    {
        Assert.Equal(string.Empty, FfmpegErrorFormatter.StripBenignMetadataNoise(""));
        Assert.Equal(string.Empty, FfmpegErrorFormatter.StripBenignMetadataNoise("   \n"));
    }
}
