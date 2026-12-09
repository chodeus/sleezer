using NLog;
using NzbDrone.Common.Disk;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MediaFiles.TrackImport;
using NzbDrone.Core.MediaFiles.TrackImport.Identification;
using NzbDrone.Core.Music;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Qualities;
using NzbDrone.Plugin.Sleezer.Core.Utilities;
using NzbDrone.Plugin.Sleezer.Core.Tidal;

namespace NzbDrone.Plugin.Sleezer.Core.PostProcessing;

public interface IPreImportTagger
{
    Task<PreImportTagger.TaggingResult> TagCompletedDownloadAsync(
        Album album,
        Artist artist,
        AlbumRelease? albumRelease,
        string sourceId,
        string completedFolderPath,
        double confidenceThreshold,
        bool stripFeaturedArtists,
        CancellationToken ct,
        bool verifyAllWithFingerprint = false,
        bool fingerprintTitleFallback = false,
        bool preferDigitalMedia = false);
}

public class PreImportTagger : IPreImportTagger
{
    private const double FingerprintScoreThreshold = 0.5;

    // One write phase at a time: passes over one folder, or a folder and its parent, would roll back each other's writes.
    private static readonly SemaphoreSlim TaggingWrites = new(1, 1);

    private readonly IIdentificationService _identificationService;
    private readonly IAudioTagService _audioTagService;
    private readonly IFingerprintingService _fingerprintingService;
    private readonly ITrackService _trackService;
    private readonly IReleaseService _releaseService;
    private readonly IDiskProvider _diskProvider;
    private readonly IMusicBrainzLookups _musicBrainz;
    private readonly Logger _logger;

    public PreImportTagger(
        IIdentificationService identificationService,
        IAudioTagService audioTagService,
        IFingerprintingService fingerprintingService,
        ITrackService trackService,
        IReleaseService releaseService,
        IDiskProvider diskProvider,
        IMusicBrainzLookups musicBrainz,
        Logger logger)
    {
        _identificationService = identificationService;
        _audioTagService = audioTagService;
        _fingerprintingService = fingerprintingService;
        _trackService = trackService;
        _releaseService = releaseService;
        _diskProvider = diskProvider;
        _musicBrainz = musicBrainz;
        _logger = logger;
    }

    private Task PrefetchFingerprintsAsync(List<LocalTrack> localTracks, CancellationToken ct) =>
        FingerprintLookup.RunAsync(_fingerprintingService, localTracks, FingerprintScoreThreshold, _logger, ct);

    private FingerprintVerdict VerifyRecording(LocalTrack local, Track wantedTrack, IEnumerable<string?> creditedArtists, IReadOnlyDictionary<string, IReadOnlyList<KnownTrack>> knownRecordings)
    {
        TimeSpan fileDuration = local.FileTrackInfo?.Duration ?? TimeSpan.Zero;
        WantedRecording wanted = new(wantedTrack.ForeignRecordingId, wantedTrack.OldForeignRecordingIds, wantedTrack.Title, wantedTrack.Duration, creditedArtists);
        FingerprintVerdict verdict = RecordingVerdict.Resolve(local.AcoustIdResults, fileDuration, wanted, knownRecordings);

        // Only a refusal is worth MusicBrainz lookups: its titles for recordings Lidarr lacks can only defer.
        if (verdict == FingerprintVerdict.Mismatch)
            verdict = RecordingVerdict.Resolve(local.AcoustIdResults, fileDuration, wanted, knownRecordings, MusicBrainzOnly(local.AcoustIdResults, knownRecordings));

        if (verdict == FingerprintVerdict.Mismatch)
        {
            _logger.Info("Pre-import tag: AcoustID named {Recordings} for {File} ({Seconds:F0}s); wanted {WantedId} {Wanted} ({WantedSeconds}s)",
                RecordingVerdict.DescribeMatches(local.AcoustIdResults, knownRecordings), Path.GetFileName(local.Path),
                fileDuration.TotalSeconds, wantedTrack.ForeignRecordingId, wantedTrack.Title, wantedTrack.Duration / 1000);
        }

        return verdict;
    }

    // Lazy, so the verdict stops asking MusicBrainz at the first match; one it can't answer for is left out, like any Lidarr lacks.
    private IEnumerable<KnownTrack> MusicBrainzOnly(IReadOnlyList<string>? recordingIds, IReadOnlyDictionary<string, IReadOnlyList<KnownTrack>> knownRecordings) =>
        (recordingIds ?? []).Where(id => !knownRecordings.ContainsKey(id))
            .Select(_musicBrainz.RecordingOf).OfType<MusicBrainzRecording>()
            .Select(r => new KnownTrack(r.Title, r.LengthMs));

    /// <summary>
    /// Every title and length Lidarr holds for the recordings AcoustID named, on any release,
    /// so an answer naming another release can be judged locally.
    /// </summary>
    private IReadOnlyDictionary<string, IReadOnlyList<KnownTrack>> GetRecordingTracks(IEnumerable<LocalTrack> localTracks)
    {
        List<string> named = [.. localTracks.SelectMany(t => t.AcoustIdResults ?? []).Distinct(StringComparer.OrdinalIgnoreCase)];
        try
        {
            return LoadRecordingTracks(named);
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Pre-import tag: could not load the {Count} recording(s) AcoustID named; fingerprint mismatches stay unverifiable", named.Count);
            return new Dictionary<string, IReadOnlyList<KnownTrack>>(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>The titles each wanted track answers to (see TrackTitleMatcher.TitlesOf); its own title alone if Lidarr can't say.</summary>
    private List<TrackTitleMatcher.WantedTitles> GetWantedTitles(List<Track> tracks)
    {
        List<string> recordings = [.. tracks.Select(t => t.ForeignRecordingId).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];
        IReadOnlyDictionary<string, IReadOnlyList<KnownTrack>> known;
        try
        {
            known = LoadRecordingTracks(recordings);
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Pre-import tag: could not load the other titles of {Count} wanted recording(s); matching each track's own title", recordings.Count);
            known = new Dictionary<string, IReadOnlyList<KnownTrack>>();
        }

        return TrackTitleMatcher.TitlesOf(tracks, known);
    }

    private Dictionary<string, IReadOnlyList<KnownTrack>> LoadRecordingTracks(List<string> recordingIds)
    {
        // As Lidarr's CandidateService: the releases holding the recordings, then their tracks.
        List<int> releaseIds = recordingIds.Count == 0 ? [] : [.. _releaseService.GetReleasesByRecordingIds(recordingIds).Select(r => r.Id)];
        return releaseIds.Count == 0
            ? new Dictionary<string, IReadOnlyList<KnownTrack>>(StringComparer.OrdinalIgnoreCase)
            : RecordingVerdict.KnownTracks(recordingIds, _trackService.GetTracksByReleases(releaseIds));
    }

    // Tagged              — track was identified and Lidarr's tag writer succeeded.
    // SkippedWeakMatch    — files left as downloaded: no pass planned every file, or a pass was rolled back.
    // TagWriteFailed      — a pass rolled back because a tag write threw
    //                       (TagLib/IAudioTagService failure). Distinct from corruption:
    //                       corruption is detected later, in the post-process scanner.
    // TaggedFiles         — original + final path of every successful tag write, for
    //                       callers tracking files by basename+size (ownership guard).
    public record TaggedFile(string OriginalPath, string FinalPath);
    // WrongRecording      — nothing tagged, and the fingerprint said WrongRecordingFile is not the recording it maps to.
    public record TaggingResult(int Tagged, int SkippedWeakMatch, int TagWriteFailed, IReadOnlyList<TaggedFile>? TaggedFiles = null, string? WrongRecording = null, string? WrongRecordingFile = null);

    public async Task<TaggingResult> TagCompletedDownloadAsync(
        Album album,
        Artist artist,
        AlbumRelease? albumRelease,
        string sourceId,
        string completedFolderPath,
        double confidenceThreshold,
        bool stripFeaturedArtists,
        CancellationToken ct,
        bool verifyAllWithFingerprint = false,
        bool fingerprintTitleFallback = false,
        bool preferDigitalMedia = false)
    {
        // Out here, so a refusal outlives a later step's failure.
        List<(string File, string Reason)> wrongRecordings = [];
        try
        {
            // Tagging rewrites titles, so the shared bracket is judged on every file's original title.
            IReadOnlyDictionary<string, string> originalTitles = ReadTitles(completedFolderPath, ct);
            IEnumerable<string> guests = MusicBrainzGuests(album, artist);
            TaggingResult result = await TagInternalAsync(album, artist, albumRelease, sourceId, completedFolderPath, confidenceThreshold, stripFeaturedArtists, verifyAllWithFingerprint, fingerprintTitleFallback, preferDigitalMedia, guests, wrongRecordings, ct);
            if (stripFeaturedArtists)
                StripCreditsFromUntaggedFiles(completedFolderPath, result.TaggedFiles, artist.Name, guests, ct);
            DropSharedBracketFromUntaggedFiles(originalTitles, result.TaggedFiles, album, ct);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not TagRestoreException)
        {
            // Cancellation and a failed restore are not tagging results: either left files the pass
            // didn't vouch for, so they must reach the caller's failure path, not read as one bad tag write.
            _logger.Error(ex, "Pre-import tagging failed for {SourceId}", sourceId);
            (string? File, string? Reason) wrong = wrongRecordings.FirstOrDefault();
            return new TaggingResult(0, 0, 1, WrongRecording: wrong.Reason, WrongRecordingFile: wrong.File);
        }
    }

    private async Task<TaggingResult> TagInternalAsync(
        Album album,
        Artist artist,
        AlbumRelease? albumRelease,
        string sourceId,
        string folderPath,
        double confidenceThreshold,
        bool stripFeaturedArtists,
        bool verifyAllWithFingerprint,
        bool fingerprintTitleFallback,
        bool preferDigitalMedia,
        IEnumerable<string> guests,
        List<(string File, string Reason)> wrongRecordings,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (!_diskProvider.FolderExists(folderPath))
        {
            _logger.Warn("Pre-import tag: folder does not exist: {Folder}", folderPath);
            return new TaggingResult(0, 0, 0);
        }

        // Caller can pass null albumRelease to let Lidarr pick the best release
        // from the album's release group based on track-count distance against
        // the actual downloaded folder. Forcing a release here (the previous
        // behaviour: monitored release, fall back to first) is the root cause
        // of "missing tracks" failures when the download is a different
        // edition/pressing than the monitored one (see CandidateService.cs:71
        // — overrides.AlbumRelease causes "Release [...] was forced" and skips
        // candidate selection). Leaving it null lets CandidateService rank
        // every release of the album by track-count proximity (see line 137
        // / 215 in CandidateService.cs) and pick the closest match. We
        // preserve the monitored fallback for the IDENTIFY-FAILED case below.

        List<string> audioFiles = EnumerateAudioFiles(folderPath);
        if (audioFiles.Count == 0)
        {
            _logger.Debug("Pre-import tag: no audio files found under {Folder}", folderPath);
            return new TaggingResult(0, 0, 0);
        }

        // With Any Release OK off Lidarr imports only this release; tagging its twin gets the file refused as "not requested".
        AlbumRelease? pinned = PinnedRelease.Of(album);
        albumRelease ??= pinned;

        // A remix release is a different album, and writing the target album's
        // tags onto remix audio launders it straight past Lidarr's import
        // matching (verified live 2026-07-21: a "Marc Stout & Scott Svejda
        // remix" download was tagged as the plain single and imported over the
        // original). Fail closed: leave the raw tags for Lidarr to judge.
        // A pinned radio-edit single calls for its edit, though the album title is plain.
        string plainTitle = PinnedRelease.TitleOf(pinned) is { } pinnedTitle && !string.IsNullOrWhiteSpace(pinnedTitle) ? pinnedTitle : album.Title;
        string wantedTitle = VariantQualifiers.VariantTitleOf(album, plainTitle) ?? plainTitle;
        string folderLeaf = Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string[] fileStems = [.. audioFiles.Select(Path.GetFileNameWithoutExtension).OfType<string>()];
        if (VariantQualifiers.DownloadConflicts(wantedTitle, folderLeaf, fileStems, VariantQualifiers.ForgivenVariants(album)))
        {
            _logger.Info("Pre-import tag: remix qualifier mismatch between album {Album} and folder {Folder} with its file names — skipping tagging for {FileCount} files in {SourceId}",
                wantedTitle, folderLeaf, audioFiles.Count, sourceId);
            return new TaggingResult(0, audioFiles.Count, 0);
        }

        _logger.Debug("Pre-import tag: identifying {FileCount} audio file(s) for {Album} by {Artist} (sourceId={SourceId})",
            audioFiles.Count, album.Title, artist.Name, sourceId);

        ArtistCredit wantedArtist = new(artist.Name, artist.Metadata?.Value?.Aliases);
        HashSet<string> foreignArtistFiles = [];
        List<LocalTrack> localTracks = audioFiles.Select(path =>
        {
            ParsedTrackInfo info = SafeReadTags(path);
            FeaturedArtistStripper.ForIdentification(info, artist.Name, guests);
            ApplyCredits(path, info, wantedArtist, foreignArtistFiles);

            return new LocalTrack
            {
                Path = path,
                Size = SafeFileSize(path),
                Modified = SafeFileModified(path),
                Quality = new QualityModel(Quality.Unknown),
                // Lidarr's AggregateFilenameInfo + CandidateService dereference
                // FileTrackInfo.Title / .ReleaseMBId / .TrackNumbers, so it has to
                // be populated before Identify runs. This mirrors what
                // ImportDecisionMaker.GetLocalTracks does in the normal flow.
                FileTrackInfo = info
            };
        }).ToList();

        IdentificationOverrides overrides = new()
        {
            Artist = artist,
            Album = album
        };
        if (albumRelease != null)
            overrides.AlbumRelease = albumRelease;

        ImportDecisionMakerConfig config = new()
        {
            NewDownload = true,
            SingleRelease = true,
            IncludeExisting = false,
            AddNewArtists = false
        };

        List<LocalAlbumRelease> releases = _identificationService.Identify(localTracks, overrides, config);

        // All still null: Lidarr's pick read the tags alone (it fingerprints only when they find a poor match or none, and its setting allows).
        bool pickedFromTags = localTracks.All(t => t.AcoustIdResults == null);

        IEnumerable<string?> credited = guests.Prepend(artist.Name);
        IReadOnlyDictionary<string, IReadOnlyList<KnownTrack>> knownRecordings = new Dictionary<string, IReadOnlyList<KnownTrack>>();

        // AcoustID up front, a request per batch of files rather than one per file.
        if (verifyAllWithFingerprint)
        {
            await PrefetchFingerprintsAsync(localTracks, ct);
            knownRecordings = GetRecordingTracks(localTracks);
        }

        FingerprintVerdict VerdictOf(LocalTrack file, Track track) =>
            verifyAllWithFingerprint ? VerifyRecording(file, track, credited, knownRecordings) : FingerprintVerdict.Unverifiable;

        // Before the fallback, not after: the fallback forces a release unconditionally, and
        // assigning one here would skip the remaining ranked digital candidates.
        if (preferDigitalMedia && albumRelease == null)
            (releases, albumRelease) = PreferDigitalRelease(album, artist, localTracks, releases, config, confidenceThreshold, sourceId);

        // Before the monitored fallback: a pin, the caller or a digital source chose the release, so it can't be picked again.
        bool lidarrPicked = albumRelease == null;

        // Fallback: if the unconstrained Identify call found no release within
        // confidence (e.g. genuinely ambiguous metadata) and the caller didn't
        // pick one for us, retry constrained to the monitored release. This
        // preserves the pre-fix behaviour for the edge case where track-count
        // matching can't disambiguate, while still letting the common case
        // benefit from CandidateService's track-count ranking.
        // A release the fingerprint hears whole is a match whatever its distance.
        if (albumRelease == null && !releases.Any(r =>
                (Confidence(r) <= confidenceThreshold && r.TrackMapping != null) || WholeDownloadTags.HeardWhole(r.TrackMapping, VerdictOf)))
        {
            // A digital source can only have produced a digital release, so it steers the
            // fallback too — the monitored release is usually the CD the album is wrong on.
            AlbumRelease? fallback = (preferDigitalMedia
                                         ? DigitalReleaseSelector.Rank(album.AlbumReleases?.Value, localTracks.Count).FirstOrDefault()
                                         : null)
                                     ?? album.AlbumReleases?.Value?.FirstOrDefault(r => r.Monitored)
                                     ?? album.AlbumReleases?.Value?.FirstOrDefault();
            if (fallback != null)
            {
                _logger.Debug("Pre-import tag: no release matched within confidence for {SourceId} via track-count ranking; retrying constrained to {Fallback} (digital={IsDigital})",
                    sourceId, fallback.Title, DigitalReleaseSelector.IsDigital(fallback));
                overrides.AlbumRelease = fallback;
                albumRelease = fallback;
                releases = _identificationService.Identify(localTracks, overrides, config);
            }
        }

        foreach (LocalAlbumRelease release in releases)
        {
            release.AlbumRelease ??= albumRelease;

            // Lidarr's import sets this (ImportDecisionMaker), so its close-match rule judges these as it will.
            release.NewDownload = true;
        }

        WholeDownloadTags.Plan plan = WholeDownloadTags.FromReleases(releases, localTracks.Count, confidenceThreshold, preferDigitalMedia, VerdictOf);
        List<TaggedFile> taggedFiles = [];
        (int tagged, int errored) = await WritePlanAsync(plan, album, stripFeaturedArtists, artist.Name, sourceId, taggedFiles, wrongRecordings, ct);

        // After the first plan, so a fingerprint refusal it recorded still holds if this pick's write rolls back.
        // Only on sleezer's own fingerprints: a storefront's download keeps its digital steering.
        bool heardSincePick = verifyAllWithFingerprint && pickedFromTags && localTracks.Any(t => t.AcoustIdResults is { Count: > 0 });
        if (plan.Refusal != null && lidarrPicked && heardSincePick && ReplanWithFingerprints(album, artist, localTracks, config, confidenceThreshold, preferDigitalMedia, VerdictOf, sourceId) is { } heard)
            (tagged, errored) = await WritePlanAsync(heard, album, stripFeaturedArtists, artist.Name, sourceId, taggedFiles, wrongRecordings, ct);

        // Album-level identification cannot pass for a single/EP pulled out of
        // an album share — the file's album tag names the share's album. When
        // everything above failed, fall back to per-track title matching
        // against the target release (remix/variant qualifiers still conflict on
        // the own title; another title of the recording must match exactly).
        int titleTagged = 0;
        if (tagged == 0)
        {
            (titleTagged, int titleErrored) = await TryTitleDrivenTaggingAsync(localTracks, foreignArtistFiles, album, artist, albumRelease, stripFeaturedArtists, fingerprintTitleFallback, preferDigitalMedia, credited, sourceId, taggedFiles, wrongRecordings, ct);
            tagged += titleTagged;
            errored += titleErrored;
        }

        // Each pass tags the whole download or none of it, so every other file stays as it was downloaded.
        int skipped = Math.Max(0, localTracks.Count - tagged - errored);
        _logger.Info("Pre-import tag: {SourceId} tagged={Tagged} (title_fallback={TitleTagged}) skipped_weak_match={Skipped} tag_write_failed={TagWriteFailed}",
            sourceId, tagged, titleTagged, skipped, errored);
        (string File, string Reason)? wrong = tagged == 0 && wrongRecordings.Count > 0 ? wrongRecordings[0] : null;
        return new TaggingResult(tagged, skipped, errored, taggedFiles, wrong?.Reason, wrong?.File);
    }

    // Bounded so an album with many same-length digital pressings (regional editions)
    // cannot spin here.
    private const int MaxDigitalAttempts = 3;

    /// <summary>Re-identifies against digital releases, keeping the first within confidence.</summary>
    private (List<LocalAlbumRelease> Releases, AlbumRelease? Chosen) PreferDigitalRelease(
        Album album,
        Artist artist,
        List<LocalTrack> localTracks,
        List<LocalAlbumRelease> releases,
        ImportDecisionMakerConfig config,
        double confidenceThreshold,
        string sourceId)
    {
        IReadOnlyList<AlbumRelease> digital = DigitalReleaseSelector.Rank(album.AlbumReleases?.Value, localTracks.Count);
        if (digital.Count == 0)
        {
            // Actionable: a digital download with no digital release of its length is an
            // album that wants a Harmony import into MusicBrainz.
            _logger.Info("Pre-import tag: {SourceId} came from a digital source but MusicBrainz has no {TrackCount}-track Digital Media release for {Album} — keeping Lidarr's pick",
                sourceId, localTracks.Count, album.Title);
            return (releases, null);
        }

        LocalAlbumRelease? winner = releases.FirstOrDefault(r => Confidence(r) <= confidenceThreshold && r.TrackMapping != null);
        if (DigitalReleaseSelector.IsDigital(winner?.AlbumRelease))
            return (releases, null);

        foreach (AlbumRelease candidate in digital.Take(MaxDigitalAttempts))
        {
            IdentificationOverrides overrides = new() { Artist = artist, Album = album, AlbumRelease = candidate };
            List<LocalAlbumRelease> attempt = _identificationService.Identify(localTracks, overrides, config);

            LocalAlbumRelease? matched = attempt.FirstOrDefault(r => Confidence(r) <= confidenceThreshold && r.TrackMapping != null);
            if (matched == null)
            {
                _logger.Debug("Pre-import tag: digital release {Digital} ({DigitalTracks} tracks) missed {Threshold:F3} for {SourceId}",
                    candidate.Title, candidate.TrackCount, confidenceThreshold, sourceId);
                continue;
            }

            // Both distances logged so a swap can be traced back to the ranking.
            _logger.Info("Pre-import tag: steering {SourceId} onto Digital Media release {Digital} (distance {DigitalDistance:F3}) instead of {Kept} (distance {KeptDistance:F3})",
                sourceId, candidate.Title, Confidence(matched), winner?.AlbumRelease?.Title ?? "<unknown>", winner is null ? 1.0 : Confidence(winner));
            return (attempt, candidate);
        }

        _logger.Warn("Pre-import tag: {SourceId} came from a digital source but none of the {Count} Digital Media release(s) for {Album} mapped within {Threshold:F3} — keeping {Kept}",
            sourceId, digital.Count, album.Title, confidenceThreshold, winner?.AlbumRelease?.Title ?? "<unknown>");
        return (releases, null);
    }

    /// <summary>Lidarr's pick now that the files carry their fingerprints, when its plan may be written; null keeps the refusal.</summary>
    // The first pick read the tags alone: Lidarr weighs AcoustID's recordings only once the files carry them.
    private WholeDownloadTags.Plan? ReplanWithFingerprints(Album album, Artist artist, List<LocalTrack> localTracks, ImportDecisionMakerConfig config,
        double confidenceThreshold, bool preferDigitalMedia, Func<LocalTrack, Track, FingerprintVerdict> verdictOf, string sourceId)
    {
        List<LocalAlbumRelease> releases;
        try
        {
            releases = _identificationService.Identify(localTracks, new IdentificationOverrides { Artist = artist, Album = album }, config);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Warn(ex, "Pre-import tag: {SourceId} could not be identified again with its fingerprints; keeping the refusal", sourceId);
            return null;
        }

        foreach (LocalAlbumRelease release in releases)
            release.NewDownload = true;

        WholeDownloadTags.Plan plan = WholeDownloadTags.FromReleases(releases, localTracks.Count, confidenceThreshold, preferDigitalMedia, verdictOf);
        if (plan.Refusal != null)
        {
            _logger.Debug("Pre-import tag: {SourceId} identified again with its fingerprints, still refused: {Refusal}", sourceId, plan.Refusal);
            return null;
        }

        AlbumRelease? heard = plan.Targets[0].Release;
        _logger.Info("Pre-import tag: {SourceId} identified again with its fingerprints as release {ReleaseId} ({Labels})",
            sourceId, heard?.ForeignReleaseId, string.Join(", ", heard?.Label ?? []));
        return plan;
    }

    private static double Confidence(LocalAlbumRelease release) => release.Distance?.NormalizedDistance() ?? 1.0;

    private async Task<(int Tagged, int Errored)> TryTitleDrivenTaggingAsync(
        List<LocalTrack> localTracks,
        IReadOnlySet<string> foreignArtistFiles,
        Album album,
        Artist artist,
        AlbumRelease? albumRelease,
        bool stripFeaturedArtists,
        bool fingerprintVerify,
        bool preferDigitalMedia,
        IEnumerable<string?> credited,
        string sourceId,
        List<TaggedFile> taggedFiles,
        List<(string File, string Reason)> wrongRecordings,
        CancellationToken ct)
    {
        AlbumRelease? release = albumRelease
            ?? album.AlbumReleases?.Value?.FirstOrDefault(r => r.Monitored)
            ?? album.AlbumReleases?.Value?.FirstOrDefault();
        List<Track>? tracks = release?.Tracks?.Value;
        if (release == null || tracks is not { Count: > 0 })
            return (0, 0);

        if (!TitleFallbackGuard.IsEligibleAlbum(album, [.. tracks.Select(t => t.Title)]))
        {
            _logger.Debug("Pre-import tag: no title fallback for {SourceId} — {Album} ({Type} {SecondaryTypes}) is not eligible for title matching",
                sourceId, album.Title, album.AlbumType, string.Join("/", album.SecondaryTypes?.Select(t => t?.Name) ?? []));
            return (0, 0);
        }

        if (!TitleFallbackGuard.IsSafeTarget(release, localTracks.Count, preferDigitalMedia))
        {
            // A tracklist that does not fit the download usually means Lidarr is about to
            // attach the files to the wrong release, so this is worth seeing.
            _logger.Warn("Pre-import tag: {Release} is not a safe title-fallback target for {SourceId} — {TrackCount} tracks vs {FileCount} files, digital={IsDigital} (digital source={PreferDigital}); leaving raw tags for Lidarr",
                release.Title, sourceId, tracks.Count, localTracks.Count, DigitalReleaseSelector.IsDigital(release), preferDigitalMedia);
            return (0, 0);
        }

        List<string> localTitles = localTracks.Select(lt =>
        {
            // Credits naming only other artists mean a same-titled track by someone else.
            if (foreignArtistFiles.Contains(lt.Path))
            {
                _logger.Debug("Pre-import tag: excluding {File} from title matching — no artist credit names {Artist}",
                    Path.GetFileName(lt.Path), artist.Name);
                return string.Empty;
            }

            string title = lt.FileTrackInfo?.Title ?? string.Empty;
            if (string.IsNullOrWhiteSpace(title))
                title = TrackTitleMatcher.TitleFromFilename(Path.GetFileNameWithoutExtension(lt.Path));

            return title;
        }).ToList();

        Dictionary<int, int> mapping = TrackTitleMatcher.Match(localTitles, GetWantedTitles(tracks), new TrackTitleMatcher.ReleaseNames(credited, album.Title));
        if (mapping.Count == 0)
            return (0, 0);

        _logger.Info("Pre-import tag: album-level match failed but {Matched}/{FileCount} track title(s) match release {Release} — tagging by title for {SourceId}",
            mapping.Count, localTracks.Count, release.Title, sourceId);

        IReadOnlyDictionary<string, IReadOnlyList<KnownTrack>> knownRecordings = new Dictionary<string, IReadOnlyList<KnownTrack>>();
        if (fingerprintVerify)
        {
            // Only the mapped files matter here, and any already fingerprinted by the
            // verify-all pass carry their results already.
            List<LocalTrack> mapped = mapping.Keys.Select(i => localTracks[i]).ToList();
            await PrefetchFingerprintsAsync(mapped.Where(lt => lt.AcoustIdResults == null).ToList(), ct);
            knownRecordings = GetRecordingTracks(mapped);
        }

        // Title-only matching is the highest-risk laundering path, so untrusted sources (slskd) fingerprint-gate it:
        // only a definite different recording refuses. Trusted API sources (Deezer/Tidal) skip it.
        WholeDownloadTags.Plan plan = WholeDownloadTags.FromTitles(localTracks, mapping, tracks, release,
            (file, track) => fingerprintVerify ? VerifyRecording(file, track, credited, knownRecordings) : FingerprintVerdict.Unverifiable);
        return await WritePlanAsync(plan, album, stripFeaturedArtists, artist.Name, sourceId, taggedFiles, wrongRecordings, ct);
    }

    private async Task<(int Tagged, int Errored)> WritePlanAsync(WholeDownloadTags.Plan plan, Album album, bool stripFeaturedArtists, string? artistName, string sourceId, List<TaggedFile> taggedFiles, List<(string File, string Reason)> wrongRecordings, CancellationToken ct)
    {
        if (plan.Refusal != null)
        {
            _logger.Info("Pre-import tag: {Refusal} for {SourceId}", plan.Refusal, sourceId);
            if (plan.WrongRecordingFile is { } wrongFile)
                wrongRecordings.Add((wrongFile, plan.Refusal));
            return (0, 0);
        }

        // Held for the file work only: the lookups before it may wait on the network.
        await TaggingWrites.WaitAsync(ct);
        try
        {
            return WriteWhole(plan, album, stripFeaturedArtists, artistName, sourceId, taggedFiles);
        }
        finally
        {
            TaggingWrites.Release();
        }
    }

    // No cancellation once writing starts: a pass that stops halfway is the split this plan exists to prevent.
    private (int Tagged, int Errored) WriteWhole(WholeDownloadTags.Plan plan, Album album, bool stripFeaturedArtists, string? artistName, string sourceId, List<TaggedFile> taggedFiles)
    {
        using TagBackups? backups = TagBackups.Of(plan.Targets.Select(t => t.File.Path), _logger);
        if (backups == null)
            return (0, 0);

        List<(WholeDownloadTags.Target Target, bool Renamable)> written = WriteTargets(plan.Targets, album, stripFeaturedArtists, artistName);
        string? failure = written.Count < plan.Targets.Count
            ? $"the tag write for {Path.GetFileName(plan.Targets[written.Count].File.Path)} failed"
            : ReadBackFailure(plan.Targets);
        if (failure != null)
        {
            backups.Restore();
            _logger.Warn("Pre-import tag: {Failure} in {SourceId}, so every file was put back as downloaded", failure, sourceId);
            return (0, written.Count < plan.Targets.Count ? 1 : 0);
        }

        backups.Discard();

        // Renamed only once the pass stands, so a rollback always finds each file under the name it was downloaded with.
        taggedFiles.AddRange(written.Select(w => new TaggedFile(w.Target.File.Path, w.Renamable ? RenameWithoutFeatured(w.Target.File.Path, w.Target.Track) : w.Target.File.Path)));
        return (written.Count, 0);
    }

    // Stops at the first failed write: the pass is rolled back either way.
    private List<(WholeDownloadTags.Target Target, bool Renamable)> WriteTargets(IReadOnlyList<WholeDownloadTags.Target> targets, Album album, bool stripFeaturedArtists, string? artistName)
    {
        List<(WholeDownloadTags.Target Target, bool Renamable)> written = [];
        foreach (WholeDownloadTags.Target target in targets)
        {
            if (TryTagSingleFile(target.File, target.Track, album, target.Release, stripFeaturedArtists, artistName) is not { } renamable)
                break;

            written.Add((target, renamable));
            _logger.Trace("Pre-import tag: tagged {File} → {Title} (track {TrackNum})", Path.GetFileName(target.File.Path), target.Track.Title, target.Track.AbsoluteTrackNumber);
        }

        return written;
    }

    // Lidarr groups a download by album tag and release id (TrackGroupingService), and its writer swallows a failed save,
    // so every file must read back as one album of the planned release, each with its own recording.
    private string? ReadBackFailure(IReadOnlyList<WholeDownloadTags.Target> targets)
    {
        try
        {
            List<(string? Album, string? ReleaseId, string? RecordingId)> read = [.. targets.Select(t => WrittenIdentity(t.File.Path))];
            if (read.Select(r => (r.Album, r.ReleaseId)).Distinct().Count() > 1)
                return "the written files read back as more than one album";

            if (targets[0].Release?.ForeignReleaseId is { } releaseId && read[0].ReleaseId != releaseId)
                return "the written files do not carry the planned release";

            int stale = targets.Zip(read).Count(p => !string.IsNullOrEmpty(p.First.Track.ForeignRecordingId) && p.Second.RecordingId != p.First.Track.ForeignRecordingId);
            return stale > 0 ? $"{stale} written file(s) do not carry their planned recording" : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Debug(ex, "Pre-import tag: could not read back the tags just written");
            return "the written files could not be read back";
        }
    }

    // Reads the plugin's merged TagLib 2.2, whose MusicBrainzTrackId is the recording frame Lidarr writes;
    // TagLib 2.5 (Lidarr 4.0) names that frame MusicBrainzRecordingId, so keep this off the host's TagLib.
    private static (string? Album, string? ReleaseId, string? RecordingId) WrittenIdentity(string path)
    {
        using TagLib.File file = TagLib.File.Create(path);
        return (file.Tag.Album, file.Tag.MusicBrainzReleaseId, file.Tag.MusicBrainzTrackId);
    }

    /// <summary>Tags one file: null when the tag write failed, else whether its featured credits were stripped and it may be renamed.</summary>
    private bool? TryTagSingleFile(LocalTrack localTrack, Track track, Album album, AlbumRelease? albumRelease, bool stripFeaturedArtists, string? artistName)
    {
        try
        {
            if (albumRelease != null && track.AlbumRelease == null)
                track.AlbumRelease = albumRelease;

            TrackFile transient = new()
            {
                Path = localTrack.Path,
                AlbumId = album.Id,
                Album = album,
                Artist = album.Artist?.Value!,
                Tracks = new LazyLoaded<List<Track>>(new List<Track> { track }),
                Quality = localTrack.Quality ?? new QualityModel(Quality.Unknown),
                Size = localTrack.Size
            };

            _audioTagService.WriteTags(transient, newDownload: true, force: true);
            return stripFeaturedArtists && StripFeaturedTags(transient.Path, artistName);
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Pre-import tag: write failed for {Path}", localTrack.Path);
            return null;
        }
    }

    // Store copies of DJ mixes and soundtracks put "(Mixed)" or "(Original Soundtrack)" on every
    // track title, which Lidarr's import scores against MusicBrainz titles without it.
    private void DropSharedBracketFromUntaggedFiles(IReadOnlyDictionary<string, string> originalTitles, IReadOnlyList<TaggedFile>? taggedFiles, Album album, CancellationToken ct)
    {
        // Every release's tracklist must be known: an unloaded one could carry the bracket.
        List<AlbumRelease>? releases = album.AlbumReleases?.Value;
        if (originalTitles.Count < 2 || releases is not { Count: > 0 } || releases.Any(r => r.Tracks?.Value is not { Count: > 0 }))
            return;

        IReadOnlySet<string> removable = SharedTrackQualifier.Removable([.. originalTitles.Values], releases.SelectMany(VariantQualifiers.TracklistOf));
        if (removable.Count == 0)
            return;

        HashSet<string> tagged = new((taggedFiles ?? []).Select(t => t.OriginalPath), StringComparer.Ordinal);
        try
        {
            foreach (string path in originalTitles.Keys.Where(p => !tagged.Contains(p)).Order(StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                using TagLib.File file = TagLib.File.Create(path);
                string title = file.Tag.Title ?? string.Empty;
                string without = SharedTrackQualifier.Without(title, removable);
                if (without == title)
                    continue;

                file.Tag.Title = without;
                file.Save();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Warn(ex, "Pre-import tag: shared-bracket strip failed for {Album}", album.Title);
        }
    }

    // Empty when the folder is missing or any title can't be read: a partial set can't judge what is shared.
    private IReadOnlyDictionary<string, string> ReadTitles(string folderPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!_diskProvider.FolderExists(folderPath))
            return new Dictionary<string, string>();

        try
        {
            // Exact paths: on a case-sensitive filesystem "A.flac" and "a.flac" are two files.
            Dictionary<string, string> titles = new(StringComparer.Ordinal);
            foreach (string path in EnumerateAudioFiles(folderPath))
            {
                ct.ThrowIfCancellationRequested();
                titles[path] = ReadTitle(path);
            }

            return titles;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Debug(ex, "Pre-import tag: could not read titles under {Folder}", folderPath);
            return new Dictionary<string, string>();
        }
    }

    private static string ReadTitle(string path)
    {
        using TagLib.File file = TagLib.File.Create(path);
        return file.Tag.Title ?? string.Empty;
    }

    // Deferred, so only a "(with …)" credit costs the lookup. A store can tag the main artists alone, leaving the guests a "(with X)" names untagged.
    private IEnumerable<string> MusicBrainzGuests(Album album, Artist artist)
    {
        if (string.IsNullOrEmpty(album.ForeignAlbumId) || string.IsNullOrEmpty(artist.ForeignArtistId))
            yield break;

        foreach (string guest in _musicBrainz.GuestsOf(album.ForeignAlbumId, artist.ForeignArtistId) ?? [])
            yield return guest;
    }

    // Files left with store tags still carry "(feat. X)" in title and album, which Lidarr's
    // import scores against MusicBrainz titles that never do.
    private void StripCreditsFromUntaggedFiles(string folderPath, IReadOnlyList<TaggedFile>? taggedFiles, string? artistName, IEnumerable<string> guests, CancellationToken ct)
    {
        if (!_diskProvider.FolderExists(folderPath))
            return;

        HashSet<string> tagged = new((taggedFiles ?? []).Select(t => t.FinalPath), StringComparer.Ordinal);
        foreach (string path in EnumerateAudioFiles(folderPath).Where(p => !tagged.Contains(p)))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using TagLib.File file = TagLib.File.Create(path);
                IEnumerable<string> credited = file.Tag.Performers.Concat(file.Tag.AlbumArtists).Concat(guests);
                string title = FeaturedArtistStripper.StripCredits(file.Tag.Title, credited);
                string albumTitle = FeaturedArtistStripper.StripCredits(file.Tag.Album, credited);
                string[] albumArtists = [.. file.Tag.AlbumArtists.Select(a => FeaturedArtistStripper.Strip(FeaturedArtistStripper.StripGuestCredits(a, artistName)))];
                if (title == (file.Tag.Title ?? string.Empty) && albumTitle == (file.Tag.Album ?? string.Empty) && albumArtists.SequenceEqual(file.Tag.AlbumArtists))
                    continue;

                file.Tag.Title = title;
                file.Tag.Album = albumTitle;
                file.Tag.AlbumArtists = albumArtists;
                ct.ThrowIfCancellationRequested();
                file.Save();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Warn(ex, "Pre-import tag: credit strip failed for {Path}", path);
            }
        }
    }

    /// <summary>
    /// After Lidarr's tag writer runs, re-open the file with TagLib and strip
    /// bracketed `(feat. X)` suffixes from Title / Performers / AlbumArtists.
    /// Best-effort: a failure is logged and the file keeps its name.
    /// </summary>
    private bool StripFeaturedTags(string path, string? artistName)
    {
        try
        {
            using TagLib.File file = TagLib.File.Create(path);
            file.Tag.Title = FeaturedArtistStripper.Strip(file.Tag.Title);
            file.Tag.Performers = file.Tag.Performers
                .Select(p => FeaturedArtistStripper.Strip(FeaturedArtistStripper.StripGuestCredits(p, artistName)))
                .ToArray();
            file.Tag.AlbumArtists = file.Tag.AlbumArtists
                .Select(a => FeaturedArtistStripper.Strip(FeaturedArtistStripper.StripGuestCredits(a, artistName)))
                .ToArray();
            file.Save();
            return true;
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Pre-import tag: feat-strip tag rewrite failed for {Path}", path);
            return false;
        }
    }

    /// <summary>Renames a stripped file from its cleaned title so Lidarr's importer sees the clean basename; returns its path.</summary>
    private string RenameWithoutFeatured(string path, Track track)
    {
        try
        {
            string? dir = Path.GetDirectoryName(path);
            string ext = Path.GetExtension(path);
            string cleanTitle = FeaturedArtistStripper.Strip(track.Title);
            if (string.IsNullOrWhiteSpace(cleanTitle) || string.IsNullOrEmpty(dir))
                return path;

            int trackNumber = track.AbsoluteTrackNumber;
            // The shared sanitizer: the OS list on Linux misses quotes, which break ffmpeg's probes of the file.
            string safeTitle = TidalPathSanitizer.CleanPath(cleanTitle).Trim();
            // CleanPath trims trailing dots: a title of "..." would leave a hidden ".flac".
            if (safeTitle.Length == 0)
                return path;
            string baseName = trackNumber > 0
                ? $"{trackNumber:D2} - {safeTitle}{ext}"
                : $"{safeTitle}{ext}";

            string newPath = Path.Combine(dir, baseName);
            if (string.Equals(newPath, path, StringComparison.OrdinalIgnoreCase))
                return path;
            if (File.Exists(newPath))
            {
                _logger.Trace("Pre-import tag: feat-strip rename target already exists, skipping: {NewPath}", newPath);
                return path;
            }

            try
            {
                File.Move(path, newPath);
            }
            catch (IOException ioEx) when (File.Exists(newPath))
            {
                // Lost a TOCTOU race: destination was created between our Exists check and Move.
                // Safer to leave the original file in place than clobber a sibling — matches the
                // pre-check's skip-on-collision semantics.
                _logger.Trace(ioEx, "Pre-import tag: feat-strip rename race hit for {Path} -> {NewPath}; leaving original", path, newPath);
                return path;
            }

            return newPath;
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Pre-import tag: feat-strip rename failed for {Path}", path);
            return path;
        }
    }

    private List<string> EnumerateAudioFiles(string folderPath)
    {
        List<string> result = new();
        try
        {
            foreach (string file in _diskProvider.GetFiles(folderPath, recursive: true))
            {
                if (AudioFormatHelper.IsPostProcessAudioFile(file))
                    result.Add(file);
            }
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Failed to enumerate audio files under {Folder}", folderPath);
        }
        return result;
    }

    private long SafeFileSize(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (Exception ex)
        {
            // 0-size makes Lidarr's Identify give the file effectively zero
            // weight; better than throwing, but still worth tracing so a
            // disappearing-mid-tag race surfaces in detailed logs.
            _logger.Trace(ex, "Pre-import tag: could not stat {Path}; treating as 0 bytes", path);
            return 0;
        }
    }

    private DateTime SafeFileModified(string path)
    {
        try { return File.GetLastWriteTimeUtc(path); }
        catch (Exception ex)
        {
            _logger.Trace(ex, "Pre-import tag: could not read mtime of {Path}; using now()", path);
            return DateTime.UtcNow;
        }
    }

    // ArtistTitle is only the first credit: a collaborator listed first or a DJ-pool URL scores the release as another artist's.
    private static void ApplyCredits(string path, ParsedTrackInfo info, ArtistCredit wantedArtist, HashSet<string> foreignArtistFiles)
    {
        switch (FileCredits.Judge(FileCredits.Read(path) ?? [info.ArtistTitle], wantedArtist))
        {
            case CreditVerdict.Named:
                info.ArtistTitle = wantedArtist.Name;
                break;
            case CreditVerdict.Foreign:
                foreignArtistFiles.Add(path);
                break;
        }
    }

    private ParsedTrackInfo SafeReadTags(string path)
    {
        try
        {
            ParsedTrackInfo? info = _audioTagService.ReadTags(path);
            if (info != null)
                return info;

            // ReadTags returned null (typically: file format not understood) —
            // also worth a Warn since we'll fall through to the [0]-track-number
            // seed and identification will silently match against the closest
            // release. Without this warning the user has no way to notice the
            // mismatch.
            _logger.Warn("Pre-import tag: ReadTags returned null for {Path}; identification will run with a [0] track-number seed and may misidentify the release.", path);
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Pre-import tag: could not read tags from {Path}; identification will run with a [0] track-number seed and may misidentify the release.", path);
        }

        // Lidarr's AggregateFilenameInfo does TrackNumbers.First() == 0 which
        // throws on an empty array. Seed with [0] so the "missing data" branch
        // fires gracefully instead.
        return new ParsedTrackInfo
        {
            TrackNumbers = new[] { 0 }
        };
    }
}
