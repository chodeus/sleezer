using NLog;
using System.Diagnostics;
using NzbDrone.Plugin.Sleezer.Core.Model;
using Xabe.FFmpeg;

namespace NzbDrone.Plugin.Sleezer.Core.PostProcessing;

public interface ICorruptionScanner
{
    Task<CorruptionScanner.Result> ScanAsync(string path, int timeoutSeconds, CancellationToken ct);
}

public class CorruptionScanner : ICorruptionScanner
{
    private const long MinFileBytes = 1024;

    private readonly Logger _logger;
    private static int _ffmpegVersionLogged;

    public CorruptionScanner(Logger logger)
    {
        _logger = logger;
    }

    public record Result(bool IsCorrupt, string? Reason);

    public async Task<Result> ScanAsync(string path, int timeoutSeconds, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            // Tier 1: size check
            long size;
            try
            {
                size = new FileInfo(path).Length;
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Corruption scan: file not accessible at {Path}", path);
                return new Result(true, $"File not accessible: {ex.Message}");
            }

            if (size < MinFileBytes)
            {
                _logger.Debug("Corruption scan {Path}: corrupt \u2014 too small ({Size} bytes)", path, size);
                return new Result(true, $"File too small ({size} bytes)");
            }
            _logger.Trace("Corruption scan {Path}: size ok ({Size} bytes)", path, size);

            // Tier 2: TagLib parse
            try
            {
                using TagLib.File file = TagLib.File.Create(path);
                _ = file.Properties?.Duration;
                _logger.Trace("Corruption scan {Path}: TagLib parsed", path);
            }
            catch (TagLib.CorruptFileException ex)
            {
                _logger.Debug(ex, "Corruption scan {Path}: TagLib reports corrupt", path);
                return new Result(true, $"TagLib corrupt: {ex.Message}");
            }
            catch (TagLib.UnsupportedFormatException)
            {
                // Unsupported by TagLib is not the same as corrupt - fall through.
                _logger.Trace("Corruption scan {Path}: TagLib unsupported format, falling through to ffmpeg", path);
            }
            catch (Exception ex)
            {
                _logger.Debug(ex, "Corruption scan {Path}: TagLib threw unexpected error \u2014 treating as corrupt", path);
                return new Result(true, $"TagLib error: {ex.Message}");
            }

            // Tier 3: ffmpeg decode
            if (!AudioMetadataHandler.CheckFFmpegInstalled())
            {
                // Log Error per-file rather than one-time Warn: silently passing a
                // file as "scanned: clean" when the only verifier we have is missing
                // is exactly the failure mode that lets corruption through to the
                // library.
                _logger.Error("Corruption scan {Path}: ffmpeg not found at configured path or on PATH \u2014 cannot verify decode. Configure FFmpeg Path under Settings \u2192 Metadata \u2192 FFmpeg and hit Test to auto-install. Passing file with size+TagLib only.", path);
                return new Result(false, "ffmpeg unavailable; size+TagLib only");
            }

            await LogFfmpegVersionOnceAsync(ct);

            string? problem = await FfmpegDecodeCheck.ProblemAsync(ResolveFfmpegPath(), path, timeoutSeconds, ct);
            if (problem is not null)
                return new Result(true, problem);

            _logger.Debug("Corruption scan {Path}: ok in {ElapsedMs}ms", path, sw.ElapsedMilliseconds);
            return new Result(false, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Fail-corrupt rather than fail-clean: if the scanner itself crashes,
            // we have NO confidence the file is good. Letting it through silently
            // is exactly the failure mode that lets damaged files into the library.
            // Force a re-search instead.
            _logger.Error(ex, "Unexpected error scanning {Path} — treating as corrupt to force re-search", path);
            return new Result(true, $"scanner crashed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>The ffmpeg the scan runs; the converter's output check runs the same one.</summary>
    public static string ResolveFfmpegPath()
    {
        string ffmpegPath = Path.Combine(FFmpeg.ExecutablesPath ?? string.Empty, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
        if (!File.Exists(ffmpegPath))
            ffmpegPath = "ffmpeg";
        return ffmpegPath;
    }

    private async Task LogFfmpegVersionOnceAsync(CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _ffmpegVersionLogged, 1, 0) != 0)
            return;

        try
        {
            string ffmpegPath = ResolveFfmpegPath();
            ProcessStartInfo psi = new()
            {
                FileName = ffmpegPath,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-hide_banner");
            psi.ArgumentList.Add("-version");

            using Process proc = new() { StartInfo = psi };
            proc.Start();
            string stdout = await proc.StandardOutput.ReadToEndAsync(ct);
            _ = await proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);

            // First line is "ffmpeg version <ver> Copyright ..."
            string firstLine = (stdout ?? string.Empty).Split('\n', 2)[0].Trim();
            if (string.IsNullOrEmpty(firstLine))
                firstLine = "(version probe returned empty output)";

            _logger.Info("Corruption scan: using {FfmpegPath} \u2014 {Version}. Old ffmpeg builds (4.x) silently accept malformed MP3 framing that newer builds (5.x+) flag; if scans pass but external tools report corrupt, upgrade ffmpeg.", ffmpegPath, firstLine);
        }
        catch (OperationCanceledException)
        {
            // Reset flag so a future scan retries the version probe.
            Interlocked.Exchange(ref _ffmpegVersionLogged, 0);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Debug(ex, "Corruption scan: failed to probe ffmpeg version");
        }
    }
}
