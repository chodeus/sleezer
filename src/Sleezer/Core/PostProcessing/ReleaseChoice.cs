using NLog;
using NzbDrone.Core.MediaFiles.TrackImport;
using NzbDrone.Core.MediaFiles.TrackImport.Identification;
using NzbDrone.Core.Music;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Plugin.Sleezer.Core.PostProcessing;

/// <summary>Picks the release of the album that one download is tagged as.</summary>
// Lidarr's pick, a digital release, the monitored fallback, or Lidarr's pick again once the files carry fingerprints.
internal sealed class ReleaseChoice
{
    // Bounded so an album with many same-length digital pressings (regional editions)
    // cannot spin here.
    private const int MaxDigitalAttempts = 3;

    private readonly IIdentificationService _identificationService;
    private readonly Logger _logger;
    private readonly Album _album;
    private readonly Artist _artist;
    private readonly List<LocalTrack> _localTracks;
    private readonly double _confidenceThreshold;
    private readonly bool _preferDigitalMedia;
    private readonly string _sourceId;

    private readonly ImportDecisionMakerConfig _config = new()
    {
        NewDownload = true,
        SingleRelease = true,
        IncludeExisting = false,
        AddNewArtists = false
    };

    private bool _pickedFromTags;
    private bool _lidarrPicked;

    public ReleaseChoice(IIdentificationService identificationService, Logger logger, Album album, Artist artist, List<LocalTrack> localTracks,
        double confidenceThreshold, bool preferDigitalMedia, string sourceId)
    {
        _identificationService = identificationService;
        _logger = logger;
        _album = album;
        _artist = artist;
        _localTracks = localTracks;
        _confidenceThreshold = confidenceThreshold;
        _preferDigitalMedia = preferDigitalMedia;
        _sourceId = sourceId;
    }

    /// <summary>The release the download is held to; null while it is Lidarr's pick.</summary>
    public AlbumRelease? Chosen { get; private set; }

    /// <summary>The release the title fallback matches against.</summary>
    public AlbumRelease? ForTitles => Chosen ?? MonitoredOrFirst;

    private AlbumRelease? MonitoredOrFirst =>
        _album.AlbumReleases?.Value?.FirstOrDefault(r => r.Monitored) ?? _album.AlbumReleases?.Value?.FirstOrDefault();

    /// <summary>Lidarr's identification of the download, held to <paramref name="albumRelease"/> when one is given.</summary>
    public List<LocalAlbumRelease> Identify(AlbumRelease? albumRelease)
    {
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
        Chosen = albumRelease;
        IdentificationOverrides overrides = new()
        {
            Artist = _artist,
            Album = _album
        };
        if (albumRelease != null)
            overrides.AlbumRelease = albumRelease;

        List<LocalAlbumRelease> releases = _identificationService.Identify(_localTracks, overrides, _config);

        // All still null: Lidarr's pick read the tags alone (it fingerprints only when they find a poor match or none, and its setting allows).
        _pickedFromTags = _localTracks.All(t => t.AcoustIdResults == null);
        return releases;
    }

    /// <summary>The releases to plan the tags from: steered onto a digital release, or the fallback when nothing matched.</summary>
    public List<LocalAlbumRelease> Settle(List<LocalAlbumRelease> releases, Func<LocalTrack, Track, FingerprintVerdict> verdictOf)
    {
        // Before the fallback, not after: the fallback forces a release unconditionally, and
        // assigning one here would skip the remaining ranked digital candidates.
        if (_preferDigitalMedia && Chosen == null)
            (releases, Chosen) = PreferDigitalRelease(releases);

        // Before the monitored fallback: a pin, the caller or a digital source chose the release, so it can't be picked again.
        _lidarrPicked = Chosen == null;

        // Fallback: if the unconstrained Identify call found no release within
        // confidence (e.g. genuinely ambiguous metadata) and the caller didn't
        // pick one for us, retry constrained to the monitored release. This
        // preserves the pre-fix behaviour for the edge case where track-count
        // matching can't disambiguate, while still letting the common case
        // benefit from CandidateService's track-count ranking.
        // A release the fingerprint hears whole is a match whatever its distance.
        if (Chosen == null && !releases.Any(r =>
                (Confidence(r) <= _confidenceThreshold && r.TrackMapping != null) || WholeDownloadTags.HeardWhole(r.TrackMapping, verdictOf)))
        {
            // A digital source can only have produced a digital release, so it steers the
            // fallback too — the monitored release is usually the CD the album is wrong on.
            AlbumRelease? fallback = (_preferDigitalMedia
                                         ? DigitalReleaseSelector.Rank(_album.AlbumReleases?.Value, _localTracks.Count).FirstOrDefault()
                                         : null)
                                     ?? MonitoredOrFirst;
            if (fallback != null)
            {
                _logger.Debug("Pre-import tag: no release matched within confidence for {SourceId} via track-count ranking; retrying constrained to {Fallback} (digital={IsDigital})",
                    _sourceId, fallback.Title, DigitalReleaseSelector.IsDigital(fallback));
                Chosen = fallback;
                releases = _identificationService.Identify(_localTracks, new IdentificationOverrides { Artist = _artist, Album = _album, AlbumRelease = fallback }, _config);
            }
        }

        foreach (LocalAlbumRelease release in releases)
        {
            release.AlbumRelease ??= Chosen;

            // Lidarr's import sets this (ImportDecisionMaker), so its close-match rule judges these as it will.
            release.NewDownload = true;
        }

        return releases;
    }

    /// <summary>Lidarr's pick now that the files carry their fingerprints, when its plan may be written; null keeps the refusal.</summary>
    // The first pick read the tags alone: Lidarr weighs AcoustID's recordings only once the files carry them.
    public WholeDownloadTags.Plan? Again(bool verifyAllWithFingerprint, Func<LocalTrack, Track, FingerprintVerdict> verdictOf)
    {
        // Only on sleezer's own fingerprints: a storefront's download keeps its digital steering.
        bool heardSincePick = verifyAllWithFingerprint && _pickedFromTags && _localTracks.Any(t => t.AcoustIdResults is { Count: > 0 });
        if (!_lidarrPicked || !heardSincePick)
            return null;

        List<LocalAlbumRelease> releases;
        try
        {
            releases = _identificationService.Identify(_localTracks, new IdentificationOverrides { Artist = _artist, Album = _album }, _config);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Warn(ex, "Pre-import tag: {SourceId} could not be identified again with its fingerprints; keeping the refusal", _sourceId);
            return null;
        }

        foreach (LocalAlbumRelease release in releases)
            release.NewDownload = true;

        WholeDownloadTags.Plan plan = WholeDownloadTags.FromReleases(releases, _localTracks.Count, _confidenceThreshold, _preferDigitalMedia, verdictOf);
        if (plan.Refusal != null)
        {
            _logger.Debug("Pre-import tag: {SourceId} identified again with its fingerprints, still refused: {Refusal}", _sourceId, plan.Refusal);
            return null;
        }

        AlbumRelease? heard = plan.Targets[0].Release;
        _logger.Info("Pre-import tag: {SourceId} identified again with its fingerprints as release {ReleaseId} ({Labels})",
            _sourceId, heard?.ForeignReleaseId, string.Join(", ", heard?.Label ?? []));
        return plan;
    }

    /// <summary>Re-identifies against digital releases, keeping the first within confidence.</summary>
    private (List<LocalAlbumRelease> Releases, AlbumRelease? Chosen) PreferDigitalRelease(List<LocalAlbumRelease> releases)
    {
        IReadOnlyList<AlbumRelease> digital = DigitalReleaseSelector.Rank(_album.AlbumReleases?.Value, _localTracks.Count);
        if (digital.Count == 0)
        {
            // Actionable: a digital download with no digital release of its length is an
            // album that wants a Harmony import into MusicBrainz.
            _logger.Info("Pre-import tag: {SourceId} came from a digital source but MusicBrainz has no {TrackCount}-track Digital Media release for {Album}",
                _sourceId, _localTracks.Count, _album.Title);
            return (releases, null);
        }

        LocalAlbumRelease? winner = releases.FirstOrDefault(r => Confidence(r) <= _confidenceThreshold && r.TrackMapping != null);
        if (DigitalReleaseSelector.IsDigital(winner?.AlbumRelease))
            return (releases, null);

        foreach (AlbumRelease candidate in digital.Take(MaxDigitalAttempts))
        {
            IdentificationOverrides overrides = new() { Artist = _artist, Album = _album, AlbumRelease = candidate };
            List<LocalAlbumRelease> attempt = _identificationService.Identify(_localTracks, overrides, _config);

            LocalAlbumRelease? matched = attempt.FirstOrDefault(r => Confidence(r) <= _confidenceThreshold && r.TrackMapping != null);
            if (matched == null)
            {
                _logger.Debug("Pre-import tag: digital release {Digital} ({DigitalTracks} tracks) missed {Threshold:F3} for {SourceId}",
                    candidate.Title, candidate.TrackCount, _confidenceThreshold, _sourceId);
                continue;
            }

            // Both distances logged so a swap can be traced back to the ranking.
            _logger.Info("Pre-import tag: steering {SourceId} onto Digital Media release {Digital} (distance {DigitalDistance:F3}) instead of {Kept} (distance {KeptDistance:F3})",
                _sourceId, candidate.Title, Confidence(matched), winner?.AlbumRelease?.Title ?? "<unknown>", winner is null ? 1.0 : Confidence(winner));
            return (attempt, candidate);
        }

        // Without a pick of Lidarr's within confidence, the fallback decides what is kept.
        if (winner == null)
        {
            _logger.Warn("Pre-import tag: {SourceId} came from a digital source but none of the {Count} Digital Media release(s) for {Album} mapped within {Threshold:F3}",
                _sourceId, digital.Count, _album.Title, _confidenceThreshold);
            return (releases, null);
        }

        _logger.Warn("Pre-import tag: {SourceId} came from a digital source but none of the {Count} Digital Media release(s) for {Album} mapped within {Threshold:F3} — keeping {Kept}",
            _sourceId, digital.Count, _album.Title, _confidenceThreshold, winner.AlbumRelease?.Title ?? "<unknown>");
        return (releases, null);
    }

    private static double Confidence(LocalAlbumRelease release) => release.Distance?.NormalizedDistance() ?? 1.0;
}
