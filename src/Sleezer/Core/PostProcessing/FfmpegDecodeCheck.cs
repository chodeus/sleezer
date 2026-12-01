using System.Diagnostics;
using NLog;
using NzbDrone.Common.Instrumentation;

namespace NzbDrone.Plugin.Sleezer.Core.PostProcessing;

/// <summary>The decode-only ffmpeg pass the corruption scan and the converter's output check share.</summary>
internal static class FfmpegDecodeCheck
{
    private static readonly Logger Logger = NzbDroneLogger.GetLogger(typeof(FfmpegDecodeCheck));

    /// <summary>Why the decode check fails the file, or null when it passes; throws when <paramref name="ct"/> is cancelled.</summary>
    public static async Task<string?> ProblemAsync(string ffmpegPath, string path, int timeoutSeconds, CancellationToken ct)
    {
        (int exitCode, string stderr) = await RunAsync(ffmpegPath, path, timeoutSeconds, ct);

        // Broken cover art aborts input open under explode, before -map 0:a picks the audio: judge the audio without it.
        bool pastPicture = exitCode != 0 && FfmpegErrorFormatter.IsAttachedPictureFailure(stderr);
        if (pastPicture)
            (exitCode, stderr) = await RunAsync(ffmpegPath, path, timeoutSeconds, ct, explodeOnError: false);

        if (exitCode == -1)
        {
            Logger.Debug("Decode check {Path}: ffmpeg timed out after {Timeout}s", path, timeoutSeconds);
            return $"Decode timed out (>{timeoutSeconds}s)";
        }

        // Without explode (the cover-art pass), and on 6.1 even with it, ffmpeg exits 0 on decode errors: an error line
        // other than tag noise fails the file too.
        if (exitCode != 0 || FfmpegErrorFormatter.StripBenignMetadataNoise(stderr).Length > 0)
        {
            Logger.Debug("Decode check {Path}: corrupt (exit={ExitCode}) — {Stderr}", path, exitCode, FfmpegErrorFormatter.LogExcerpt(stderr));
            return FfmpegErrorFormatter.DecodeFailureReason(stderr, exitCode);
        }

        if (pastPicture)
            Logger.Info("Decode check {Path}: embedded cover art is malformed, but the audio decoded clean", path);
        else if (!string.IsNullOrWhiteSpace(stderr))
            Logger.Trace("Decode check {Path}: ignored tag or cover-art parse noise; the audio decoded clean", path);
        return null;
    }

    /// <summary>(-1, "") on timeout, else the exit code and stderr; throws when <paramref name="ct"/> is cancelled.</summary>
    public static async Task<(int exitCode, string stderr)> RunAsync(string ffmpegPath, string path, int timeoutSeconds, CancellationToken ct, bool explodeOnError = true)
    {
        ProcessStartInfo psi = new()
        {
            FileName = ffmpegPath,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        // -xerror alone exits 0 on decoder errors; explode fails them. The cover-art pass (explodeOnError: false) leaves
        // explode off so the demuxer skips the picture: judge it on stderr.
        if (explodeOnError)
        {
            psi.ArgumentList.Add("-err_detect");
            psi.ArgumentList.Add("explode");
        }

        // Frame CRCs (FLAC, MP3) are checked only with crccheck (#270). Audio only, after the plain -err_detect (the later
        // one wins): on a PNG cover a chunk CRC fails clean audio.
        psi.ArgumentList.Add("-err_detect:a");
        psi.ArgumentList.Add(explodeOnError ? "crccheck+explode" : "crccheck");

        psi.ArgumentList.Add("-xerror");
        psi.ArgumentList.Add("-nostdin");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(path);
        psi.ArgumentList.Add("-map");
        psi.ArgumentList.Add("0:a");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("null");
        psi.ArgumentList.Add("-");

        using Process proc = new() { StartInfo = psi };
        proc.Start();

        Task<string> stderrTask = proc.StandardError.ReadToEndAsync(ct);
        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);

        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); }
            catch (Exception killEx)
            {
                Logger.Trace(killEx, "Could not kill ffmpeg child after timeout or cancel — likely already exited");
            }

            if (ct.IsCancellationRequested)
                throw;
            return (-1, string.Empty);
        }

        string stderr = await stderrTask;
        _ = await stdoutTask;
        return (proc.ExitCode, stderr);
    }
}
