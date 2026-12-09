using System.Collections.Concurrent;
using NLog;
using NzbDrone.Core.Extras.Metadata;
using NzbDrone.Core.Extras.Metadata.Files;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Music;
using NzbDrone.Core.Tags;
using NzbDrone.Plugin.Sleezer.Core.Model;
using NzbDrone.Plugin.Sleezer.Core.Utilities;
using Xabe.FFmpeg;
// Aliased so `XabeFFmpeg` can't be shadowed by our local Metadata.FFmpeg namespace.
using XabeFFmpeg = Xabe.FFmpeg.FFmpeg;

namespace NzbDrone.Plugin.Sleezer.Metadata.FFmpeg
{
    public class FFmpegConverter(Logger logger, Lazy<ITagService> tagService, Lazy<IMediaFileService> mediaFileService) : MetadataBase<FFmpegSettings>
    {
        private readonly Logger _logger = logger;
        private readonly Lazy<ITagService> _tagService = tagService;
        private readonly Lazy<IMediaFileService> _mediaFileService = mediaFileService;

        // Process-wide cap on concurrent ffmpeg conversions. Lidarr's MetadataService
        // is mostly serial today, but on a bulk import (50+ tracks) or a refresh
        // pass over an existing library, multiple TrackMetadata calls can land
        // close together. Without a cap each one forks a libmp3lame/libopus
        // process and CPU saturates. Half the core count leaves headroom for
        // Lidarr itself; matches the corruption-scanner concurrency strategy.
        private static readonly SemaphoreSlim ConversionGate = new(Math.Max(2, Environment.ProcessorCount / 2));

        // Deduplicate redundant TrackMetadata invocations on the same path. Lidarr
        // sometimes fires TrackMetadata twice on the same file (initial import +
        // post-rename), and we'd rather no-op the second call than race on the
        // file. Keyed by the absolute path the converter is targeting.
        private static readonly ConcurrentDictionary<string, byte> _inFlight = new();

        // Read by codec, not extension: .m4a and .mp4 hold AAC or ALAC, .ogg Vorbis, Opus or FLAC.
        private static readonly HashSet<string> MultiCodecExtensions = new(StringComparer.OrdinalIgnoreCase) { ".m4a", ".mp4", ".ogg" };

        // Rules and the guard compare a lossy bitrate rounded to a standard step; the cap uses it as measured.
        private sealed record SourceAudio(AudioFormat Format, int? Bitrate, int? BitDepth)
        {
            public int? StepBitrate => Bitrate is int kbps ? AudioFormatHelper.RoundToStandardBitrate(kbps) : null;
        }

        public override string Name => "FFmpeg & Post-Processing";

        /// <summary>How long probing one file may take before it is left as it is.</summary>
        internal TimeSpan ProbeTimeout { get; set; } = TimeSpan.FromSeconds(60);

        public override MetadataFile FindMetadataFile(Artist artist, string path) => default!;

        public override MetadataFileResult ArtistMetadata(Artist artist) => default!;

        public override MetadataFileResult AlbumMetadata(Artist artist, Album album, string albumPath) => default!;

        // Lidarr's MetadataService foreach-iterates these directly without a null-check
        // (unlike ArtistMetadata/AlbumMetadata/TrackMetadata, which it does null-guard), so
        // returning `default!` (== null) NRE's the scan pipeline. Match ProxyBase's pattern
        // of returning an empty list — we don't produce images here anyway.
        public override List<ImageFileResult> ArtistImages(Artist artist) => [];

        public override List<ImageFileResult> AlbumImages(Artist artist, Album album, string albumFolder) => [];

        public override List<ImageFileResult> TrackImages(Artist artist, TrackFile trackFile) => [];

        // Lidarr's MetadataBase contract is synchronous: TrackMetadata returns
        // a MetadataFileResult, and the caller (MetadataService) iterates
        // sequentially within an artist. We can't make this fully async without
        // changing Lidarr-side code. What we CAN do:
        //   1. Push the awaits onto the threadpool via Task.Run so any ambient
        //      synchronisation context Lidarr's caller might own can't deadlock.
        //   2. Cap concurrent conversions with a process-wide semaphore.
        //   3. Deduplicate redundant calls on the same target path.
        // The caller still blocks until the conversion finishes — that's a
        // semantic constraint of MetadataBase.TrackMetadata (the result must be
        // ready before Lidarr persists the file move) — but the work no longer
        // sits on whatever thread Lidarr arrived on.
        public override MetadataFileResult TrackMetadata(Artist artist, TrackFile trackFile)
        {
            if (trackFile == null)
                return null!;

            // Lidarr also calls this for every file at each artist scan; only an import is converted.
            // An import's file is unsaved, or on a build that saves before this pass, the object just saved.
            if (!SavedImports.IsImport(trackFile, trackFile.Id))
                return null!;

            string path = trackFile.Path ?? string.Empty;
            if (string.IsNullOrEmpty(path))
                return null!;

            if (!_inFlight.TryAdd(path, 0))
            {
                _logger.Trace("FFmpeg: conversion already in flight for {Path}; skipping duplicate TrackMetadata call", path);
                return null!;
            }

            try
            {
                Task.Run(async () =>
                {
                    await ConversionGate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        if (await SourceToConvert(trackFile).ConfigureAwait(false) is { } source)
                            await ConvertTrack(trackFile, source).ConfigureAwait(false);
                        else
                            _logger.Trace("FFmpeg: no rule matched for {Path}", trackFile.OriginalFilePath);
                    }
                    finally
                    {
                        ConversionGate.Release();
                    }
                }).GetAwaiter().GetResult();
            }
            finally
            {
                _inFlight.TryRemove(path, out _);
            }
            return null!;
        }

        private async Task ConvertTrack(TrackFile trackFile, SourceAudio source)
        {
            ConversionResult result = GetTargetConversionForTrack(source, trackFile);
            if (result.IsBlocked || !KeepsSourceBitDepth(result, source, trackFile.Path) || !KeepsSourceBitrate(result, source, trackFile.Path))
                return;

            LogConversionPlan(source.Format, source.Bitrate, result.TargetFormat, result.TargetBitrate, trackFile.Path);

            await PerformConversion(trackFile, result);
        }

        private async Task PerformConversion(TrackFile trackFile, ConversionResult result)
        {
            var sourcePath = trackFile.Path;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            _logger.Debug("FFmpeg convert start: {Source} → {TargetFormat} bitrate={TargetBitrate} bitDepth={TargetBitDepth} cbr={UseCBR}",
                sourcePath, result.TargetFormat, result.TargetBitrate, result.TargetBitDepth, result.UseCBR);

            AudioMetadataHandler audioHandler = new(trackFile.Path);
            bool success = await audioHandler.TryConvertToFormatAsync(result.TargetFormat, result.TargetBitrate, result.TargetBitDepth, result.UseCBR);
            trackFile.Path = audioHandler.TrackPath;

            // Lidarr saves an unsaved file after this pass. One it saved before needs its new path written here,
            // or the next scan finds the old path gone and drops the file.
            if (trackFile.Id != 0 && !string.Equals(trackFile.Path, sourcePath, StringComparison.Ordinal))
            {
                try
                {
                    _mediaFileService.Value.Update(trackFile);
                }
                catch (Exception ex)
                {
                    // The file is converted on disk; the next scan finds the old path gone and drops the track file
                    _logger.Warn(ex, "FFmpeg: converted {Source} to {Output} but could not save the new path", sourcePath, trackFile.Path);
                }
            }

            if (success)
                _logger.Info("FFmpeg convert ok in {ElapsedMs}ms: {Source} → {Output}", sw.ElapsedMilliseconds, sourcePath, trackFile.Path);
            else
                _logger.Error("FFmpeg convert failed in {ElapsedMs}ms for {Source} (target={TargetFormat}); leaving original in place",
                    sw.ElapsedMilliseconds, sourcePath, result.TargetFormat);
        }

        /// <summary>The audio stream's bitrate in kbps, as measured; null when it can't be read.</summary>
        private async Task<int?> GetTrackBitrateAsync(string filePath, CancellationToken cancellationToken)
        {
            try
            {
                using FfmpegInput input = FfmpegPaths.Input(filePath);
                IMediaInfo mediaInfo = await XabeFFmpeg.GetMediaInfo(input.Path, cancellationToken);
                IAudioStream? audioStream = mediaInfo.AudioStreams.FirstOrDefault();

                if (audioStream == null)
                    return null;

                if (audioStream.Bitrate > 0)
                    return (int)(audioStream.Bitrate / 1000);

                // ffprobe gives an Opus stream no bitrate, and the container's counts the cover art.
                return await PacketBitrateAsync(input.Path, audioStream.Duration, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Failed to get bitrate: {0}", filePath);
                return null;
            }
        }

        /// <summary>The first audio stream's bitrate in kbps from the size of its packets; null when it has none.</summary>
        private static async Task<int?> PacketBitrateAsync(string path, TimeSpan duration, CancellationToken cancellationToken)
        {
            if (duration <= TimeSpan.Zero)
                return null;

            string probeOutput = await Probe.New().Start($"-v error -select_streams a:0 -show_entries packet=size -of csv=p=0 \"{path}\"", cancellationToken);
            long bytes = probeOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).Sum(line => long.TryParse(line.Trim(), out long size) ? size : 0);
            return bytes > 0 ? (int)(bytes * 8 / duration.TotalSeconds / 1000) : null;
        }

        private async Task<int?> GetTrackBitDepthAsync(string filePath, CancellationToken cancellationToken)
        {
            try
            {
                using FfmpegInput input = FfmpegPaths.Input(filePath);
                string probeArgs = $"-v error -select_streams a:0 -show_entries stream=bits_per_raw_sample,sample_fmt -of default=noprint_wrappers=1 \"{input.Path}\"";
                string probeOutput = await Probe.New().Start(probeArgs, cancellationToken);

                if (string.IsNullOrWhiteSpace(probeOutput))
                    return null;

                foreach (string line in probeOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (line.StartsWith("bits_per_raw_sample=") && int.TryParse(line.AsSpan(20), out int bitsPerRaw) && bitsPerRaw > 0)
                        return bitsPerRaw;
                }

                foreach (string line in probeOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (line.StartsWith("sample_fmt="))
                        return ConversionGuard.BitDepthOf(line[11..]);
                }

                return null;
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Failed to get bit depth: {0}", filePath);
                return null;
            }
        }


        /// <summary>Gives a target without a bit depth the source's when it can write it; false when a WAV or AIFF target can't.</summary>
        private bool KeepsSourceBitDepth(ConversionResult result, SourceAudio source, string path)
        {
            if (result.TargetBitDepth.HasValue)
                return true;

            if (source.BitDepth is int depth && AudioMetadataHandler.SupportsBitDepth(result.TargetFormat, depth))
            {
                result.TargetBitDepth = depth;
                return true;
            }

            if (!AudioMetadataHandler.WritesSixteenBitByDefault(result.TargetFormat))
                return true;

            _logger.Warn("Not converting {Path} to {Target}: its bit depth ({BitDepth}) can't be kept", path, result.TargetFormat, source.BitDepth);
            return false;
        }

        /// <summary>Caps a target without a bitrate at a lossy source's; false when its bitrate is unreadable or below the target's lowest.</summary>
        private bool KeepsSourceBitrate(ConversionResult result, SourceAudio source, string path)
        {
            // A lossy source only reaches here with a lossy target: the guard refuses a lossless one.
            if (result.TargetBitrate.HasValue || !AudioFormatHelper.IsLossyFormat(source.Format))
                return true;

            // The format's floor can lift a capped bitrate back above the source's.
            int? capped = source.Bitrate is int bitrate ? Math.Min(bitrate, AudioFormatHelper.GetDefaultBitrate(result.TargetFormat)) : null;
            if (capped is int kbps && AudioFormatHelper.ClampBitrate(result.TargetFormat, kbps) <= kbps)
            {
                result.TargetBitrate = kbps;
                return true;
            }

            string reason = source.Bitrate is int read ? $"its {read}kbps is below the lowest {result.TargetFormat} writes" : "its bitrate could not be read";
            _logger.Warn("Not converting {Path} to {Target}: {Reason}", path, result.TargetFormat, reason);
            return false;
        }

        private ConversionResult ShouldBlockConversion(ConversionRule rule, SourceAudio source)
        {
            if (rule.TargetFormat == AudioFormat.Unknown)
                return ConversionResult.Blocked();

            if (ConversionGuard.BlockReason(source.Format, source.StepBitrate, source.BitDepth, rule.TargetFormat, rule.TargetBitrate, rule.TargetBitDepth) is not string reason)
                return ConversionResult.FromRule(rule);

            _logger.Warn("Not converting {Source} to {Target}: {Reason}", source.Format, rule.TargetFormat, reason);
            return ConversionResult.Blocked();
        }

        private ConversionResult GetTargetConversionForTrack(SourceAudio source, TrackFile trackFile)
        {
            // Check artist tag rule first
            ConversionRule? artistRule = GetArtistTagRule(trackFile);
            if (artistRule != null)
            {
                ConversionResult result = ShouldBlockConversion(artistRule, source);
                if (result.IsBlocked)
                    return result;

                _logger.Debug("Using artist tag rule for {Artist}: target={Target} bitrate={Bitrate} bitDepth={BitDepth} cbr={Cbr}",
                    trackFile.Artist?.Value?.Name, artistRule.TargetFormat, artistRule.TargetBitrate, artistRule.TargetBitDepth, artistRule.UseCBR);
                return result;
            }

            // Check custom conversion rules
            foreach (KeyValuePair<string, string> ruleEntry in Settings.CustomConversion)
            {
                if (!RuleParser.TryParseRule(ruleEntry.Key, ruleEntry.Value, out ConversionRule rule))
                    continue;

                if (!IsRuleMatching(rule, source))
                    continue;

                ConversionResult result = ShouldBlockConversion(rule, source);
                if (result.IsBlocked)
                    return result;

                return result;
            }

            // A Convert toggle gets the same guard as a rule: an MP3 never becomes FLAC.
            return ShouldBlockConversion(new ConversionRule { TargetFormat = (AudioFormat)Settings.TargetFormat }, source);
        }

        /// <summary>The file as probed when a tag, rule or Convert toggle applies to it; null when nothing does.</summary>
        private async Task<SourceAudio?> SourceToConvert(TrackFile trackFile)
        {
            ConversionRule? artistRule = GetArtistTagRule(trackFile);
            if (artistRule != null && artistRule.TargetFormat == AudioFormat.Unknown)
            {
                _logger.Debug("Skipping conversion due to no-conversion artist tag for {Artist}", trackFile.Artist?.Value?.Name);
                return null;
            }

            // No rule could match, so the file isn't probed.
            if (artistRule == null && !AnyRuleSet())
                return null;

            // A stalled ffprobe would hold the conversion gate, and every import behind it.
            // A probe cut off can return part of its output, so its file is left as it is.
            using CancellationTokenSource probing = new(ProbeTimeout);
            AudioFormat trackFormat = await GetTrackAudioFormatAsync(trackFile.Path, probing.Token);
            if (trackFormat == AudioFormat.Unknown)
                return NotProbed(probing, trackFile.Path);

            // Before any rule is matched: a Key's filter reads a lossy file's bitrate and a lossless file's bit depth.
            bool lossy = AudioFormatHelper.IsLossyFormat(trackFormat);
            int? currentBitrate = lossy ? await GetTrackBitrateAsync(trackFile.Path, probing.Token) : null;
            int? currentBitDepth = lossy ? null : await GetTrackBitDepthAsync(trackFile.Path, probing.Token);
            if (probing.IsCancellationRequested)
                return NotProbed(probing, trackFile.Path);
            _logger.Trace("Probed {Path}: bitrate {Bitrate}kbps, bit depth {BitDepth}", trackFile.Path, currentBitrate, currentBitDepth);

            SourceAudio source = new(trackFormat, currentBitrate, currentBitDepth);
            if (artistRule != null || MatchesAnyCustomRule(source) || IsFormatEnabledForConversion(trackFormat))
                return source;
            return null;
        }

        /// <summary>Null, with a Warn when probing ran past its deadline.</summary>
        private SourceAudio? NotProbed(CancellationTokenSource probing, string path)
        {
            if (probing.IsCancellationRequested)
                _logger.Warn("Not converting {Path}: probing it took over {Seconds}s", path, ProbeTimeout.TotalSeconds);
            return null;
        }

        private ConversionRule? GetArtistTagRule(TrackFile trackFile)
        {
            if (trackFile.Artist?.Value?.Tags == null || trackFile.Artist.Value.Tags.Count == 0)
                return null;

            foreach (Tag? tag in trackFile.Artist.Value.Tags.Select(x => _tagService.Value.GetTag(x)))
            {
                if (RuleParser.TryParseArtistTag(tag.Label, out ConversionRule rule))
                {
                    _logger.Debug("Found artist tag rule {Tag} for {Artist}", tag.Label, trackFile.Artist.Value.Name);
                    return rule;
                }
            }
            return null;
        }

        private bool MatchesAnyCustomRule(SourceAudio source) =>
            Settings.CustomConversion.Any(ruleEntry => RuleParser.TryParseRule(ruleEntry.Key, ruleEntry.Value, out ConversionRule rule) && IsRuleMatching(rule, source));

        private bool IsRuleMatching(ConversionRule rule, SourceAudio source)
        {
            if (!rule.Matches(source.Format, source.StepBitrate, source.BitDepth))
                return false;

            _logger.Debug("Matched conversion rule {Rule}", rule);
            return true;
        }

        private async Task<AudioFormat> GetTrackAudioFormatAsync(string trackPath, CancellationToken cancellationToken)
        {
            string extension = Path.GetExtension(trackPath);

            if (MultiCodecExtensions.Contains(extension))
            {
                AudioFormat detectedFormat = await AudioMetadataHandler.GetSupportedCodecAsync(trackPath, cancellationToken);
                if (detectedFormat != AudioFormat.Unknown)
                    _logger.Trace("Detected codec-based format {Format} for {Path}", detectedFormat, trackPath);
                else if (!cancellationToken.IsCancellationRequested)
                    _logger.Warn("Not converting {Path}: the codec inside it could not be identified", trackPath);
                // No fallback to the extension: an .ogg taken for Vorbis could hold FLAC.
                return detectedFormat;
            }

            // For all other extensions, use extension-based detection
            AudioFormat trackFormat = AudioFormatHelper.GetAudioCodecFromExtension(extension);
            if (trackFormat == AudioFormat.Unknown)
                _logger.Warn("Unknown audio format for track: {Path}", trackPath);
            return trackFormat;
        }

        private void LogConversionPlan(AudioFormat sourceFormat, int? sourceBitrate, AudioFormat targetFormat, int? targetBitrate, string trackPath)
        {
            string sourceDescription = FormatDescriptionWithBitrate(sourceFormat, sourceBitrate);
            string targetDescription = FormatDescriptionWithBitrate(targetFormat, targetBitrate);

            _logger.Debug("Conversion plan: {Source} → {Target} for {Path}", sourceDescription, targetDescription, trackPath);
        }

        private static string FormatDescriptionWithBitrate(AudioFormat format, int? bitrate)
            => format + (bitrate.HasValue ? $" ({bitrate}kbps)" : "");

        private bool AnyRuleSet() =>
            Enum.GetValues<AudioFormat>().Any(IsFormatEnabledForConversion) || Settings.CustomConversion.Any();

        private bool IsFormatEnabledForConversion(AudioFormat format) => format switch
        {
            AudioFormat.MP3 => Settings.ConvertMP3,
            AudioFormat.AAC => Settings.ConvertAAC,
            AudioFormat.FLAC => Settings.ConvertFLAC,
            AudioFormat.WAV => Settings.ConvertWAV,
            AudioFormat.Opus => Settings.ConvertOpus,
            AudioFormat.APE => Settings.ConvertOther,
            AudioFormat.Vorbis => Settings.ConvertOther,
            AudioFormat.OGG => Settings.ConvertOther,
            AudioFormat.WMA => Settings.ConvertOther,
            AudioFormat.ALAC => Settings.ConvertOther,
            AudioFormat.AIFF => Settings.ConvertOther,
            AudioFormat.AMR => Settings.ConvertOther,
            _ => false
        };
    }
}
