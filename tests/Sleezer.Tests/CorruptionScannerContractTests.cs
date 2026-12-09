using System.Diagnostics;
using NzbDrone.Plugin.Sleezer.Core.PostProcessing;
using Xunit;

namespace Sleezer.Tests;

/// <summary>
/// FfmpegDecodeCheck on files these tests damage, or on a stand-in; the ffmpeg ones skip without ffmpeg, except in CI (ci.yml).
/// </summary>
public class CorruptionScannerContractTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "sleezer-scanner-tests-" + Guid.NewGuid().ToString("N"));

    public CorruptionScannerContractTests()
    {
        Directory.CreateDirectory(_tmp);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tmp, recursive: true); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Cleanup failed: " + ex.Message); }
    }

    [Fact]
    public async Task Clean_audio_file_passes_with_empty_stderr_and_zero_exit()
    {
        RequireFfmpeg();

        string clean = Path.Combine(_tmp, "clean.flac");
        GenerateCleanTone(clean);

        (int exit, string stderr) = await Decode(clean);

        Assert.Equal(0, exit);
        Assert.True(string.IsNullOrWhiteSpace(stderr),
            $"Clean file produced unexpected stderr — would cause false positive in defense-in-depth check.\nstderr:\n{stderr}");
    }

    [Fact]
    public async Task Truncated_audio_file_is_detected_as_corrupt()
    {
        RequireFfmpeg();

        string clean = Path.Combine(_tmp, "clean.flac");
        string truncated = Path.Combine(_tmp, "truncated.flac");
        GenerateCleanTone(clean);
        TruncateMidStream(clean, truncated);

        Assert.NotNull(await Problem(truncated));
    }

    [Fact]
    public async Task Random_bytes_with_audio_extension_is_detected_as_corrupt()
    {
        RequireFfmpeg();

        string junk = Path.Combine(_tmp, "junk.mp3");
        File.WriteAllBytes(junk, GenerateRandomBytes(64 * 1024));

        Assert.NotNull(await Problem(junk));
    }

    // #270. The cover-art pass checks the CRC too: unreadable_cover_art_leaves_the_audio_to_the_second_pass.
    [Fact]
    public async Task a_bit_flipped_in_a_frame_checksum_fails_the_file()
    {
        RequireFfmpeg();

        string flipped = Path.Combine(_tmp, "flipped.flac");
        GenerateNoise(flipped);
        FlipLastBit(flipped);

        Assert.Equal(FfmpegErrorFormatter.ChecksumReason, await Problem(flipped));
    }

    // explode makes the decoder reject the frame, not just log it: 4.4 and 7.1+ exit non-zero, 6.1 prints a
    // follow-on line. Without it every version exits 0 with the CRC line alone.
    [Fact]
    public async Task the_first_pass_rejects_a_frame_whose_checksum_fails()
    {
        RequireFfmpeg();

        string flipped = Path.Combine(_tmp, "flipped.flac");
        GenerateNoise(flipped);
        FlipLastBit(flipped);

        (int exit, string stderr) = await Decode(flipped);

        Assert.True(exit != 0 || stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length > 1, $"exit={exit}\nstderr:\n{stderr}");
    }

    // Cover art ffmpeg can't read fails the first pass at input open; the second pass judges the audio alone.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task unreadable_cover_art_leaves_the_audio_to_the_second_pass(bool checksumFlipped)
    {
        RequireFfmpeg();

        string path = Path.Combine(_tmp, "art.flac");
        GenerateNoise(path);
        if (checksumFlipped)
            FlipLastBit(path);
        InsertEmptyMimePicture(path);

        (int firstExit, string firstStderr) = await Decode(path);

        Assert.NotEqual(0, firstExit);
        Assert.True(FfmpegErrorFormatter.IsAttachedPictureFailure(firstStderr), firstStderr);
        Assert.Equal(checksumFlipped ? FfmpegErrorFormatter.ChecksumReason : null, await Problem(path));
    }

    [Fact]
    public async Task the_second_pass_measures_a_cut_flac_behind_unreadable_cover_art()
    {
        RequireFfmpeg();

        string whole = Path.Combine(_tmp, "whole.flac");
        string path = Path.Combine(_tmp, "art.flac");
        GenerateNoise(whole);
        Ffmpeg("-i", whole, "-c", "copy", "-t", "1", path);
        InsertEmptyMimePicture(path);

        Assert.Matches(@"^Part of the audio is missing: it decodes to (0\.9|1\.0)\d s, but its FLAC header records 2\.00 s$", await Problem(path));
    }

    // ffmpeg decodes the cover while it probes the file, so crccheck must stay off the picture on both passes.
    [Theory]
    [InlineData("flac")]
    [InlineData("mp3")]
    public async Task a_png_cover_with_a_bad_chunk_checksum_leaves_clean_audio_clean(string ext)
    {
        RequireFfmpeg();

        string audio = Path.Combine(_tmp, "audio." + ext);
        string cover = Path.Combine(_tmp, "cover.png");
        string path = Path.Combine(_tmp, "art." + ext);
        GenerateNoise(audio, ext == "flac" ? "flac" : "libmp3lame");
        Ffmpeg("-f", "lavfi", "-i", "testsrc=s=64x64", "-frames:v", "1", cover);
        Ffmpeg("-i", audio, "-i", cover, "-map", "0", "-map", "1", "-c", "copy", "-disposition:v", "attached_pic", path);
        FlipPngChunkCrc(path);

        (int secondExit, string secondStderr) = await Decode(path, explodeOnError: false);

        Assert.Null(await Problem(path));
        Assert.True(secondExit == 0 && string.IsNullOrWhiteSpace(secondStderr), $"exit={secondExit}\nstderr:\n{secondStderr}");
    }

    // #270: -c copy keeps the source's STREAMINFO, so the copy is a FLAC cut at a frame boundary. Each ffmpeg version
    // frames the cut a little differently.
    [Theory]
    [InlineData("-t", "2", @"(1\.9|2\.0)\d")]
    [InlineData("-frames:a", "0", @"0\.00")]
    public async Task a_flac_cut_at_a_frame_boundary_fails_the_file(string option, string value, string decodes)
    {
        RequireFfmpeg();

        string whole = Path.Combine(_tmp, "whole.flac");
        string cut = Path.Combine(_tmp, "cut.flac");
        Ffmpeg("-f", "lavfi", "-i", "sine=frequency=440:duration=4", "-ac", "2", "-c:a", "flac", whole);
        Ffmpeg("-i", whole, "-c", "copy", option, value, cut);

        (int cutExit, string cutStderr) = await Decode(cut);

        Assert.Null(await Problem(whole));
        Assert.Equal((0, ""), (cutExit, cutStderr));
        Assert.Matches($@"^Part of the audio is missing: it decodes to {decodes} s, but its FLAC header records 4\.00 s$", await Problem(cut));
    }

    // ffmpeg 6.1 on a truncated FLAC with the first pass's arguments: it exits 0.
    private const string TruncatedFlacOn61 =
        "[flac @ 0xaec4816f54a0] invalid residual\n" +
        "[flac @ 0xaec4816f54a0] decode_frame() failed\n" +
        "[aist#0:0/flac @ 0xaec4816a4500] Decoding error: Invalid data found when processing input\n" +
        "[aist#0:0/flac @ 0xaec4816a4500] Error processing packet in decoder: Invalid data found when processing input\n" +
        "[aist#0:0/flac @ 0xaec4816a4500] Decoder thread returned error: Invalid data found when processing input\n";

    [Theory]
    [InlineData(TruncatedFlacOn61, 0, "Audio has decode errors (invalid residual)")]
    [InlineData("[mp3 @ 0x1] Incorrect BOM value\n", 0, null)]
    [InlineData("", 137, "ffmpeg failed with exit code 137")]
    public async Task the_verdict_reads_stderr_as_well_as_the_exit_code(string stderr, int exitCode, string? expected)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stand-in ffmpeg is a shell script");

        Assert.Equal(expected, await FfmpegDecodeCheck.ProblemAsync(WriteStandIn(stderr, exitCode), "in.flac", 60, CancellationToken.None));
    }

    // ffmpeg 6.1's first pass on a FLAC whose cover art has no mime type.
    private const string PictureFailureOn61 =
        "[flac @ 0xc4c270c769b0] Could not read mimetype from an attached picture.\n" +
        "[flac @ 0xc4c270c769b0] Error parsing attached picture.\n" +
        "[in#0 @ 0xc4c270c768b0] Error opening input: Invalid data found when processing input\n" +
        "Error opening input file in.flac.\n" +
        "Error opening input files: Invalid data found when processing input\n";

    [Theory]
    [InlineData(PictureFailureOn61, 183, "", 0, null)]
    [InlineData(PictureFailureOn61, 183, TruncatedFlacOn61, 0, "Audio has decode errors (invalid residual)")]
    [InlineData(PictureFailureOn61, 183, "", -1, "Decode timed out (>2s)")]
    [InlineData("[flac @ 0x1] Error parsing attached picture.\n", 0, TruncatedFlacOn61, 0, null)]
    public async Task the_second_pass_decides_only_when_the_cover_art_failed_the_first(
        string stderr, int exitCode, string secondStderr, int secondExitCode, string? expected)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stand-in ffmpeg is a shell script");

        string ffmpeg = WriteStandIn(stderr, exitCode, (secondStderr, secondExitCode));
        Assert.Equal(expected, await FfmpegDecodeCheck.ProblemAsync(ffmpeg, "in.flac", 2, CancellationToken.None));
    }

    // A FLAC header that records 4 s, behind each kind of progress report.
    [Theory]
    [InlineData(FlacLengthCheckTests.WholeOn34, null)]
    [InlineData(FlacLengthCheckTests.NoFramesOn61, "Part of the audio is missing: it decodes to 0.00 s, but its FLAC header records 4.00 s")]
    [InlineData(FlacLengthCheckTests.WholeOn61, null)]
    public async Task the_flac_length_check_runs_only_on_a_reported_length(string progress, string? expected)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stand-in ffmpeg is a shell script");
        string flac = Path.Combine(_tmp, "in.flac");
        File.WriteAllBytes(flac, FlacLengthCheckTests.FlacStart(44100, 176400, 4096));

        Assert.Equal(expected, await FfmpegDecodeCheck.ProblemAsync(WriteStandIn("", 0, progress: progress), flac, 60, CancellationToken.None));
    }

    [Fact]
    public async Task a_cancelled_decode_stops_ffmpeg()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stand-in ffmpeg is a shell script");
        (string slow, string pidFile) = WriteSlowFfmpeg();
        using CancellationTokenSource cts = new();

        Task run = FfmpegDecodeCheck.RunAsync(slow, "in.flac", 60, cts.Token);
        int pid = await WhenWritten(pidFile);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.True(await Exits(pid), $"ffmpeg stand-in {pid} still running after the cancel");
    }

    [Fact]
    public async Task a_timed_out_decode_fails_the_file_and_stops_ffmpeg()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stand-in ffmpeg is a shell script");
        (string slow, string pidFile) = WriteSlowFfmpeg();

        Task<string?> run = FfmpegDecodeCheck.ProblemAsync(slow, "in.flac", 2, CancellationToken.None);
        int pid = await WhenWritten(pidFile);

        Assert.Equal("Decode timed out (>2s)", await run);
        Assert.True(await Exits(pid), $"ffmpeg stand-in {pid} still running after the timeout");
    }

    // A script stands in for ffmpeg: it prints the given progress report and stderr, and exits with the given code. The
    // pass without explode (the cover-art pass) gets the second pair when one is given; its exit -1 hangs until the timeout.
    private string WriteStandIn(string stderr, int exitCode, (string Stderr, int ExitCode)? coverArtPass = null, string progress = "")
    {
        string report = Path.Combine(_tmp, "progress.txt");
        string first = Path.Combine(_tmp, "stderr.txt");
        string second = Path.Combine(_tmp, "cover-art-pass-stderr.txt");
        string ffmpeg = Path.Combine(_tmp, "stand-in-ffmpeg");
        (string secondStderr, int secondExit) = coverArtPass ?? (stderr, exitCode);
        File.WriteAllText(report, progress);
        File.WriteAllText(first, stderr);
        File.WriteAllText(second, secondStderr);
        string secondEnd = secondExit == -1 ? "exec sleep 60" : $"exit {secondExit}";
        File.WriteAllText(ffmpeg,
            $"#!/bin/sh\ncat '{report}'\nfor a in \"$@\"; do [ \"$a\" = explode ] && {{ cat '{first}' >&2; exit {exitCode}; }}; done\n" +
            $"cat '{second}' >&2\n{secondEnd}\n");
        File.SetUnixFileMode(ffmpeg, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return ffmpeg;
    }

    // A script stands in for ffmpeg: it records its pid, then outlasts the test unless it is killed.
    private (string slow, string pidFile) WriteSlowFfmpeg()
    {
        string pidFile = Path.Combine(_tmp, "pid");
        string slow = Path.Combine(_tmp, "slow-ffmpeg");
        File.WriteAllText(slow, $"#!/bin/sh\necho $$ > '{pidFile}.tmp' && mv '{pidFile}.tmp' '{pidFile}'\nexec sleep 30\n");
        File.SetUnixFileMode(slow, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return (slow, pidFile);
    }

    private static async Task<int> WhenWritten(string pidFile)
    {
        for (Stopwatch sw = Stopwatch.StartNew(); sw.Elapsed < TimeSpan.FromSeconds(10); await Task.Delay(20))
            if (File.Exists(pidFile))
                return int.Parse(File.ReadAllText(pidFile).Trim(), System.Globalization.CultureInfo.InvariantCulture);
        throw new TimeoutException("the ffmpeg stand-in never started");
    }

    private static async Task<bool> Exits(int pid)
    {
        for (Stopwatch sw = Stopwatch.StartNew(); sw.Elapsed < TimeSpan.FromSeconds(5); await Task.Delay(50))
        {
            try
            {
                using Process p = Process.GetProcessById(pid);
                if (p.HasExited)
                    return true;
            }
            catch (ArgumentException)
            {
                return true;
            }
        }
        return false;
    }

    private static async Task<(int exitCode, string stderr)> Decode(string path, bool explodeOnError = true)
    {
        (int exitCode, string stderr, _) = await FfmpegDecodeCheck.RunAsync("ffmpeg", path, 60, CancellationToken.None, explodeOnError);
        return (exitCode, stderr);
    }

    private static Task<string?> Problem(string path) =>
        FfmpegDecodeCheck.ProblemAsync("ffmpeg", path, 60, CancellationToken.None);

    // GitHub sets CI=true, and ci.yml installs ffmpeg: there a missing ffmpeg fails instead of skipping.
    internal static void RequireFfmpeg()
    {
        if (IsFfmpegAvailable())
            return;
        Assert.True(Environment.GetEnvironmentVariable("CI") is not "true", "ffmpeg is not on PATH; ci.yml installs it for these tests");
        Assert.Skip("ffmpeg is not on PATH");
    }

    private static void GenerateCleanTone(string outPath)
    {
        // 0.5 s of 440 Hz sine, FLAC. Short to keep the test fast; long enough
        // that ffmpeg writes a valid FLAC stream block.
        Ffmpeg("-f", "lavfi", "-i", "sine=frequency=440:duration=0.5", "-c:a", "flac", outPath);
    }

    // Noise leaves most of each frame to the residual, as music does.
    private static void GenerateNoise(string outPath, string codec = "flac") =>
        Ffmpeg("-f", "lavfi", "-i", "anoisesrc=d=2:c=pink:a=0.3:seed=270", "-ac", "2", "-c:a", codec, outPath);

    internal static void Ffmpeg(params string[] args)
    {
        ProcessStartInfo psi = new()
        {
            FileName = "ffmpeg",
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in (string[])["-v", "error", "-y", .. args])
            psi.ArgumentList.Add(arg);

        using Process proc = new() { StartInfo = psi };
        proc.Start();
        string err = proc.StandardError.ReadToEnd();
        proc.WaitForExit(15_000);
        if (proc.ExitCode != 0 || !File.Exists(args[^1]))
            throw new InvalidOperationException($"ffmpeg fixture generation failed: exit={proc.ExitCode}\n{err}");
    }

    // An ffmpeg FLAC ends with its last frame's CRC-16, so the samples decode unchanged.
    private static void FlipLastBit(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        bytes[^1] ^= 0x01;
        File.WriteAllBytes(path, bytes);
    }

    // The first IDAT chunk's CRC: the picture still decodes, its checksum no longer matches.
    private static void FlipPngChunkCrc(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        int idat = bytes.AsSpan().IndexOf("IDAT"u8);
        if (idat < 4)
            throw new InvalidOperationException("no IDAT chunk in the cover");
        int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(idat - 4));
        bytes[idat + 4 + length] ^= 0x01;
        File.WriteAllBytes(path, bytes);
    }

    // A PICTURE block after STREAMINFO (never ffmpeg's last block) whose MIME type is empty.
    private static void InsertEmptyMimePicture(string path)
    {
        byte[] flac = File.ReadAllBytes(path);
        byte[] picture = new byte[32 + 16];
        picture[3] = 3;
        picture[31] = 16;
        File.WriteAllBytes(path, [.. flac[..42], 6, 0, 0, (byte)picture.Length, .. picture, .. flac[42..]]);
    }

    private static void TruncateMidStream(string source, string dest)
    {
        // Cut to the first 70% of bytes so the FLAC header survives but the
        // decoder hits an unexpected EOF mid-stream. That's the failure mode
        // we want the scanner to detect.
        byte[] bytes = File.ReadAllBytes(source);
        int truncateTo = (int)(bytes.Length * 0.7);
        File.WriteAllBytes(dest, bytes.AsSpan(0, truncateTo).ToArray());
    }

    private static byte[] GenerateRandomBytes(int count)
    {
        byte[] buf = new byte[count];
        new Random(42).NextBytes(buf);
        return buf;
    }

    private static bool? _ffmpegCached;
    private static bool IsFfmpegAvailable()
    {
        if (_ffmpegCached.HasValue) return _ffmpegCached.Value;
        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = "ffmpeg",
                Arguments = "-version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using Process proc = new() { StartInfo = psi };
            proc.Start();
            _ = proc.StandardOutput.ReadToEnd();
            _ = proc.StandardError.ReadToEnd();
            proc.WaitForExit(5_000);
            _ffmpegCached = proc.ExitCode == 0;
        }
        catch (Exception)
        {
            _ffmpegCached = false;
        }
        return _ffmpegCached.Value;
    }
}
