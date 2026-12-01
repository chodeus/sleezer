using System.Diagnostics;
using NzbDrone.Plugin.Sleezer.Core.PostProcessing;
using Xunit;

namespace Sleezer.Tests;

/// <summary>
/// The scanner's own ffmpeg command (FfmpegDecodeCheck) on files ffmpeg makes and these tests damage, or on a stand-in script.
/// The ffmpeg ones skip where ffmpeg is not on PATH, except in CI, which installs it (ci.yml).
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

        (int exit, string stderr) = await Decode(truncated);

        // Either non-zero exit OR non-empty stderr signals corruption to the
        // scanner. A truncated FLAC typically produces both; the test only
        // requires one to assert the contract.
        bool detected = exit != 0 || !string.IsNullOrWhiteSpace(stderr);
        Assert.True(detected,
            $"Truncated file passed both checks — scanner would silently accept corruption.\nexit={exit}\nstderr:\n{stderr}");
    }

    [Fact]
    public async Task Random_bytes_with_audio_extension_is_detected_as_corrupt()
    {
        RequireFfmpeg();

        string junk = Path.Combine(_tmp, "junk.mp3");
        File.WriteAllBytes(junk, GenerateRandomBytes(64 * 1024));

        (int exit, string stderr) = await Decode(junk);

        bool detected = exit != 0 || !string.IsNullOrWhiteSpace(stderr);
        Assert.True(detected,
            $"Random bytes passed scanner — input format detection should have failed.\nexit={exit}\nstderr:\n{stderr}");
    }

    // #270: both passes, the cover-art one (explodeOnError: false) included, check each frame's CRC.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task a_bit_flipped_in_a_frame_checksum_fails_the_decode(bool explodeOnError)
    {
        RequireFfmpeg();

        string flipped = Path.Combine(_tmp, "flipped.flac");
        GenerateNoise(flipped);
        FlipLastBit(flipped);

        (int exit, string stderr) = await Decode(flipped, explodeOnError);

        Assert.True(exit != 0 || FfmpegErrorFormatter.StripBenignMetadataNoise(stderr).Length > 0, $"exit={exit}\nstderr:\n{stderr}");
        Assert.Equal(FfmpegErrorFormatter.ChecksumReason, FfmpegErrorFormatter.DecodeFailureReason(stderr, exit));
    }

    // explode makes the decoder reject the frame, not just log it: 4.4 and 7.1+ exit non-zero (all the converter's
    // check reads), 6.1 prints a follow-on line. Without it every version exits 0 with the CRC line alone.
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
        (int exit, string stderr) = await Decode(path, explodeOnError: false);

        Assert.NotEqual(0, firstExit);
        Assert.True(FfmpegErrorFormatter.IsAttachedPictureFailure(firstStderr), firstStderr);
        Assert.Equal(!checksumFlipped, exit == 0 && FfmpegErrorFormatter.StripBenignMetadataNoise(stderr).Length == 0);
    }

    // ffmpeg decodes the cover while it probes the file, so crccheck must stay off the picture.
    [Theory]
    [InlineData("flac", true)]
    [InlineData("flac", false)]
    [InlineData("mp3", true)]
    [InlineData("mp3", false)]
    public async Task a_png_cover_with_a_bad_chunk_checksum_leaves_clean_audio_clean(string ext, bool explodeOnError)
    {
        RequireFfmpeg();

        string audio = Path.Combine(_tmp, "audio." + ext);
        string cover = Path.Combine(_tmp, "cover.png");
        string path = Path.Combine(_tmp, "art." + ext);
        GenerateNoise(audio, ext == "flac" ? "flac" : "libmp3lame");
        Ffmpeg("-f", "lavfi", "-i", "testsrc=s=64x64", "-frames:v", "1", cover);
        Ffmpeg("-i", audio, "-i", cover, "-map", "0", "-map", "1", "-c", "copy", "-disposition:v", "attached_pic", path);
        FlipPngChunkCrc(path);

        (int exit, string stderr) = await Decode(path, explodeOnError);

        Assert.True(exit == 0 && FfmpegErrorFormatter.StripBenignMetadataNoise(stderr).Length == 0, $"exit={exit}\nstderr:\n{stderr}");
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
    public async Task a_timed_out_decode_returns_minus_one_and_stops_ffmpeg()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stand-in ffmpeg is a shell script");
        (string slow, string pidFile) = WriteSlowFfmpeg();

        Task<(int exitCode, string stderr)> run = FfmpegDecodeCheck.RunAsync(slow, "in.flac", 2, CancellationToken.None);
        int pid = await WhenWritten(pidFile);

        Assert.Equal((-1, string.Empty), await run);
        Assert.True(await Exits(pid), $"ffmpeg stand-in {pid} still running after the timeout");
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

    private static Task<(int exitCode, string stderr)> Decode(string path, bool explodeOnError = true) =>
        FfmpegDecodeCheck.RunAsync("ffmpeg", path, 60, CancellationToken.None, explodeOnError);

    // GitHub sets CI=true, and ci.yml installs ffmpeg: there a missing ffmpeg fails instead of skipping.
    private static void RequireFfmpeg()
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

    private static void Ffmpeg(params string[] args)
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
