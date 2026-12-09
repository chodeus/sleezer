using NLog;
using NzbDrone.Common.Disk;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MediaFiles.TrackImport;
using NzbDrone.Core.MediaFiles.TrackImport.Aggregation;
using NzbDrone.Core.MediaFiles.TrackImport.Identification;
using NzbDrone.Core.MetadataSource;
using NzbDrone.Core.Music;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Plugin.Sleezer.Core.PostProcessing;
using NzbDrone.Plugin.Sleezer.Core.Utilities;
using Xunit;
using Fake = Sleezer.Tests.PreImportTaggerWholeDownloadTests.Fake;

namespace Sleezer.Tests;

// Two releases of one album share four recordings; track 4 is another cut on each. By default the files are B's, named with A's spellings.
// Lidarr's real identification and candidate services; its database, settings, AcoustID, disk and tag I/O and file-info augmenting are faked.
public class FingerprintSiblingReleaseTests : IDisposable
{
    private const string HeldOnTrack4 = "fingerprint says 04.flac is a different recording than 'Lantern Song (Moss club extended remix)'";

    private static readonly Logger Log = LogManager.CreateNullLogger();

    private static readonly (string Title, string RecordingId, int DurationMs)[] TracksOfA =
    [
        ("Lantern Song (Fern remix)", "rec-1", 492_000),
        ("Lantern Song (Moonward remix)", "rec-2", 472_000),
        ("Lantern Song (Ostrander & Kiehl remix)", "rec-3", 409_000),
        ("Lantern Song (Moss club extended remix)", "rec-4a", 368_785),
        ("Lantern Song (Moss instrumental remix)", "rec-5", 362_931),
    ];

    private static readonly (string Title, string RecordingId, int DurationMs)[] TracksOfB =
    [
        ("Lantern Song (Fern remix)", "rec-1", 492_000),
        ("Lantern Song (Moonward remix)", "rec-2", 472_000),
        ("Lantern Song (Ostrander & Kiel remix)", "rec-3", 409_000),
        ("Lantern Song (Moss extended club remix)", "rec-4b", 359_000),
        ("Lantern Song (Moss remix instrumental)", "rec-5", 361_000),
    ];

    private static readonly string[] HeardAsB = ["rec-1", "rec-2", "rec-3", "rec-4b", "rec-5"];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "sibling-release-" + Guid.NewGuid().ToString("N"));
    private readonly string _dir;
    private readonly string[] _paths;
    private int _identifyCalls;
    private int _lookups;
    private IdentificationService? _lidarr;
    private IAudioTagService? _tags;

    public FingerprintSiblingReleaseTests()
    {
        _dir = Path.Combine(_root, "Artist - Wanted Album");
        Directory.CreateDirectory(_dir);
        _paths = [.. TracksOfA.Select((t, i) =>
        {
            string path = Path.Combine(_dir, $"{i + 1:00}.flac");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "silence.flac"), path);
            using TagLib.File file = TagLib.File.Create(path);
            file.Tag.Title = t.Title;
            file.Tag.Album = "Wanted Album";
            file.Tag.Performers = ["Artist"];
            file.Tag.Track = (uint)(i + 1);
            file.Save();
            return path;
        })];
    }

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    [Fact]
    public async Task Without_fingerprints_the_tags_pick_the_monitored_release()
    {
        (Album album, Artist artist) = Library();

        PreImportTagger.TaggingResult result = await Tag(Tagger(album, HeardAsB), album, artist, verify: false);

        Assert.Equal(5, result.Tagged);
        Assert.Equal(1, _identifyCalls);
        Assert.All(_paths, p => Assert.Equal("release-a", Written(p).ReleaseId));
    }

    [Fact]
    public async Task A_download_that_is_another_release_of_the_album_is_tagged_as_that_release()
    {
        (Album album, Artist artist) = Library();

        PreImportTagger.TaggingResult result = await Tag(Tagger(album, HeardAsB), album, artist);

        Assert.Equal(5, result.Tagged);
        Assert.Null(result.WrongRecording);
        Assert.Equal(2, _identifyCalls);
        Assert.All(_paths, p => Assert.Equal("release-b", Written(p).ReleaseId));
        Assert.Equal(["rec-1", "rec-2", "rec-3", "rec-4b", "rec-5"], _paths.Select(p => Written(p).RecordingId));
    }

    // Release A, but file 02 is the instrumental again under track 2's name: no release of the album fits that download.
    [Fact]
    public async Task A_file_that_is_another_song_of_the_album_stays_held()
    {
        (Album album, Artist artist) = Library();
        int[] lengths = [492_000, 362_000, 409_000, 368_785, 362_931];

        PreImportTagger.TaggingResult result = await Tag(Tagger(album, ["rec-1", "rec-5", "rec-3", "rec-4a", "rec-5"], lengths), album, artist);

        Assert.Equal(0, result.Tagged);
        Assert.Equal("fingerprint says 02.flac is a different recording than 'Lantern Song (Moonward remix)'", result.WrongRecording);
        Assert.Equal(2, _identifyCalls);
        Assert.All(_paths, p => Assert.Null(Written(p).ReleaseId));
    }

    // With Any Release OK off Lidarr imports only the pinned release, so no other release is tried.
    [Fact]
    public async Task A_pinned_release_is_not_picked_again()
    {
        (Album album, Artist artist) = Library(anyReleaseOk: false);

        PreImportTagger.TaggingResult result = await Tag(Tagger(album, HeardAsB), album, artist);

        Assert.Equal(0, result.Tagged);
        Assert.Equal(HeldOnTrack4, result.WrongRecording);
        Assert.Equal(1, _identifyCalls);
        Assert.All(_paths, p => Assert.Null(Written(p).ReleaseId));
    }

    [Fact]
    public async Task A_rolled_back_write_of_the_other_release_keeps_the_hold()
    {
        (Album album, Artist artist) = Library();

        PreImportTagger.TaggingResult result = await Tag(Tagger(album, HeardAsB, failWritesOf: "release-b"), album, artist);

        Assert.Equal((0, 1), (result.Tagged, result.TagWriteFailed));
        Assert.Equal(HeldOnTrack4, result.WrongRecording);
        Assert.Equal(_paths[3], result.WrongRecordingFile);
        Assert.All(_paths, p => Assert.Null(Written(p).ReleaseId));
    }

    // Lidarr set never to fingerprint, and a DJ pool's album tag: the tags put A past sleezer's 0.15, so the monitored fallback forces A first.
    [Fact]
    public async Task After_the_monitored_fallback_the_release_the_fingerprints_name_is_still_picked()
    {
        (Album album, Artist artist) = Library();
        Retag("Club Promo Pool");
        PreImportTagger tagger = Tagger(album, HeardAsB, fingerprinting: AllowFingerprinting.Never);
        List<LocalTrack> files = [.. _paths.Select(p => new LocalTrack { Path = p, FileTrackInfo = _tags!.ReadTags(p) })];
        IdentificationOverrides forcedA = new() { Artist = artist, Album = album, AlbumRelease = album.AlbumReleases.Value[0] };
        Assert.InRange(_lidarr!.Identify(files, forcedA, new ImportDecisionMakerConfig { NewDownload = true, SingleRelease = true })[0].Distance.NormalizedDistance(), 0.1501, 0.20);

        PreImportTagger.TaggingResult result = await Tag(tagger, album, artist);

        Assert.Equal(5, result.Tagged);
        Assert.Equal(3, _identifyCalls);
        Assert.All(_paths, p => Assert.Equal("release-b", Written(p).ReleaseId));
    }

    [Fact]
    public async Task A_download_the_fingerprints_confirm_is_identified_once()
    {
        (Album album, Artist artist) = Library();

        PreImportTagger.TaggingResult result = await Tag(Tagger(album, ["rec-1", "rec-2", "rec-3", "rec-4a", "rec-5"], [.. TracksOfA.Select(t => t.DurationMs)]), album, artist);

        Assert.Equal(5, result.Tagged);
        Assert.Equal(1, _identifyCalls);
        Assert.All(_paths, p => Assert.Equal("release-a", Written(p).ReleaseId));
    }

    // The DJ pool's tag and file 02's length make the tags a poor match, so Lidarr fingerprints its first pick itself.
    [Fact]
    public async Task A_pick_lidarr_already_fingerprinted_is_not_made_again()
    {
        (Album album, Artist artist) = Library();
        Retag("Club Promo Pool");

        PreImportTagger.TaggingResult result = await Tag(Tagger(album, ["rec-1", "rec-5", "rec-3", "rec-4a", "rec-5"], [492_000, 362_000, 409_000, 368_785, 362_931]), album, artist);

        Assert.Equal(0, result.Tagged);
        Assert.Equal(2, _identifyCalls);
        Assert.All(_paths, p => Assert.Null(Written(p).ReleaseId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_a_recording_from_acoustid_the_pick_is_not_made_again(bool answeredEmpty)
    {
        (Album album, Artist artist) = Library();
        Retag("Club Promo Pool");

        PreImportTagger.TaggingResult result = await Tag(Tagger(album, [null, null, null, null, null], fingerprinting: AllowFingerprinting.Never, answeredEmpty: answeredEmpty), album, artist);

        Assert.Equal(0, result.Tagged);
        Assert.Equal(2, _identifyCalls);
        Assert.All(_paths, p => Assert.Null(Written(p).ReleaseId));
    }

    // Lidarr's own lookup goes unanswered on its tags-only pick and answers during the fallback: fingerprints sleezer never asked for.
    [Fact]
    public async Task A_download_sleezer_did_not_fingerprint_is_not_identified_again()
    {
        (Album album, Artist artist) = Library();
        Retag("Club Promo Pool");

        PreImportTagger.TaggingResult result = await Tag(Tagger(album, HeardAsB, unansweredLookups: 1), album, artist, verify: false);

        Assert.Equal(0, result.Tagged);
        Assert.Equal((2, 2), (_identifyCalls, _lookups));
        Assert.All(_paths, p => Assert.Null(Written(p).ReleaseId));
    }

    [Fact]
    public async Task A_failed_second_identification_keeps_the_hold()
    {
        (Album album, Artist artist) = Library();

        PreImportTagger.TaggingResult result = await Tag(Tagger(album, HeardAsB, failIdentifyCall: 2), album, artist);

        Assert.Equal((0, 0), (result.Tagged, result.TagWriteFailed));
        Assert.Equal(HeldOnTrack4, result.WrongRecording);
        Assert.All(_paths, p => Assert.Null(Written(p).ReleaseId));
    }

    private Task<PreImportTagger.TaggingResult> Tag(PreImportTagger tagger, Album album, Artist artist, bool verify = true) =>
        tagger.TagCompletedDownloadAsync(album, artist, null, "download", _dir, 0.15 /* PostProcessRunner.TagConfidenceThreshold */, false, CancellationToken.None,
            verifyAllWithFingerprint: verify, fingerprintTitleFallback: true, preferDigitalMedia: false);

    private static (Album Album, Artist Artist) Library(bool anyReleaseOk = true)
    {
        ArtistMetadata metadata = new() { ForeignArtistId = "artist-id", Name = "Artist" };
        Artist artist = new() { Metadata = new LazyLoaded<ArtistMetadata>(metadata) };
        Album album = new()
        {
            Id = 10, Title = "Wanted Album", AlbumType = "Album", AnyReleaseOk = anyReleaseOk, SecondaryTypes = [],
            ArtistMetadata = new LazyLoaded<ArtistMetadata>(metadata), Artist = new LazyLoaded<Artist>(artist)
        };
        album.AlbumReleases = new LazyLoaded<List<AlbumRelease>>([Release(album, 1, "release-a", "Label A", true, TracksOfA), Release(album, 2, "release-b", "Label B", false, TracksOfB)]);
        return (album, artist);
    }

    private static AlbumRelease Release(Album album, int id, string foreignId, string label, bool monitored, (string Title, string RecordingId, int DurationMs)[] tracks) => new()
    {
        Id = id, AlbumId = album.Id, Title = album.Title, ForeignReleaseId = foreignId, Monitored = monitored, TrackCount = tracks.Length,
        Label = [label], Country = ["United States"], Media = [new Medium { Number = 1, Format = "Digital Media" }], Album = new LazyLoaded<Album>(album),
        Tracks = new LazyLoaded<List<Track>>([.. tracks.Select((t, i) => new Track
        {
            Title = t.Title, ForeignRecordingId = t.RecordingId, Duration = t.DurationMs, AbsoluteTrackNumber = i + 1, MediumNumber = 1, AlbumReleaseId = id
        })])
    };

    /// <param name="heard">The recording AcoustID names for each file; null for none.</param>
    /// <param name="answeredEmpty">A null is an answer naming no recording, as Lidarr stores one; otherwise a failed lookup.</param>
    /// <param name="lengthsMs">Each file's length; B's tracks' by default.</param>
    /// <param name="fingerprinting">Lidarr's own setting; the live server's by default.</param>
    /// <param name="unansweredLookups">How many lookups of files, first to last, AcoustID leaves unanswered.</param>
    private PreImportTagger Tagger(Album album, string?[] heard, int[]? lengthsMs = null, string? failWritesOf = null, int failIdentifyCall = 0,
        AllowFingerprinting fingerprinting = AllowFingerprinting.AllFiles, bool answeredEmpty = false, int unansweredLookups = 0)
    {
        List<AlbumRelease> releases = album.AlbumReleases.Value;
        IReleaseService releaseService = ReleaseService(releases);
        ITrackService trackService = TrackService(releases);
        IFingerprintingService acoustId = AcoustId(heard, answeredEmpty, unansweredLookups);
        IAudioTagService tags = AudioTags(lengthsMs ?? [.. TracksOfB.Select(t => t.DurationMs)], failWritesOf);
        IConfigService config = Fake.Of<IConfigService>((m, _) => m.Name == "get_" + nameof(IConfigService.AllowFingerprinting)
            ? fingerprinting
            : throw new NotSupportedException(m.Name));
        CandidateService candidates = new(Unused<ISearchForNewAlbum>(), Unused<IArtistService>(), Unused<IAlbumService>(), releaseService, Unused<IMediaFileService>(), Log);
        IdentificationService lidarr = new(trackService, Unused<ITrackGroupingService>(), acoustId, tags, Fake.Of<IAugmentingService>((_, a) => a![0]), candidates, config, Log);
        (_lidarr, _tags) = (lidarr, tags);

        return new PreImportTagger(Counted(lidarr, failIdentifyCall), tags, acoustId, trackService, releaseService, Disk(), Fake.Of<IMusicBrainzLookups>((_, _) => null), Log);
    }

    private static IReleaseService ReleaseService(List<AlbumRelease> releases) => Fake.Of<IReleaseService>((m, a) => m.Name switch
    {
        nameof(IReleaseService.GetReleasesByAlbum) => releases.Where(r => r.AlbumId == (int)a![0]!).ToList(),
        nameof(IReleaseService.GetReleasesByRecordingIds) => releases.Where(r => r.Tracks.Value.Any(t => ((List<string>)a![0]!).Contains(t.ForeignRecordingId))).ToList(),
        _ => throw new NotSupportedException(m.Name)
    });

    private static ITrackService TrackService(List<AlbumRelease> releases) => Fake.Of<ITrackService>((m, a) => m.Name == nameof(ITrackService.GetTracksByReleases)
        ? releases.Where(r => ((List<int>)a![0]!).Contains(r.Id)).SelectMany(r => r.Tracks.Value).ToList()
        : throw new NotSupportedException(m.Name));

    private IFingerprintingService AcoustId(string?[] heard, bool answeredEmpty, int unansweredLookups) => Fake.Of<IFingerprintingService>((m, a) =>
    {
        if (m.Name == nameof(IFingerprintingService.Lookup) && a![0] is List<LocalTrack> { Count: > 0 } files && ++_lookups > unansweredLookups)
        {
            foreach (LocalTrack file in files.Where(f => heard[Index(f.Path)] != null || answeredEmpty))
                file.AcoustIdResults = heard[Index(file.Path)] is { } recording ? [recording] : [];
        }

        return m.Name == nameof(IFingerprintingService.IsSetup) ? true : null;
    });

    private static IAudioTagService AudioTags(int[] lengths, string? failWritesOf) => Fake.Of<IAudioTagService>((m, a) => m.Name switch
    {
        nameof(IAudioTagService.ReadTags) => ReadTags((string)a![0]!, lengths),
        nameof(IAudioTagService.WriteTags) => WriteTags((TrackFile)a![0]!, failWritesOf),
        _ => null
    });

    private static ParsedTrackInfo ReadTags(string path, int[] lengths)
    {
        using TagLib.File file = TagLib.File.Create(path);
        return new ParsedTrackInfo
        {
            Title = file.Tag.Title, CleanTitle = file.Tag.Title.CleanTrackTitle(), AlbumTitle = file.Tag.Album, ArtistTitle = file.Tag.FirstPerformer,
            TrackNumbers = [(int)file.Tag.Track], DiscNumber = 1, DiscCount = 1, Duration = TimeSpan.FromMilliseconds(lengths[Index(path)])
        };
    }

    private static object? WriteTags(TrackFile written, string? failWritesOf)
    {
        Track track = written.Tracks.Value[0];
        if (track.AlbumRelease.Value.ForeignReleaseId == failWritesOf)
            throw new IOException("tag write refused");

        using TagLib.File file = TagLib.File.Create(written.Path);
        file.Tag.MusicBrainzReleaseId = track.AlbumRelease.Value.ForeignReleaseId;
        file.Tag.MusicBrainzTrackId = track.ForeignRecordingId;
        file.Save();
        return null;
    }

    private IIdentificationService Counted(IdentificationService lidarr, int failIdentifyCall) => Fake.Of<IIdentificationService>((_, a) =>
    {
        if (++_identifyCalls == failIdentifyCall)
            throw new InvalidOperationException("identification failed");

        return lidarr.Identify((List<LocalTrack>)a![0]!, (IdentificationOverrides)a[1]!, (ImportDecisionMakerConfig)a[2]!);
    });

    private static IDiskProvider Disk() => Fake.Of<IDiskProvider>((m, a) => m.Name switch
    {
        nameof(IDiskProvider.FolderExists) => Directory.Exists((string)a![0]!),
        nameof(IDiskProvider.GetFiles) => Directory.GetFiles((string)a![0]!, "*", SearchOption.AllDirectories),
        _ => throw new NotSupportedException(m.Name)
    });

    private static T Unused<T>()
        where T : class => Fake.Of<T>((m, _) => throw new NotSupportedException(m.Name));

    private void Retag(string albumTag)
    {
        foreach (string path in _paths)
        {
            using TagLib.File file = TagLib.File.Create(path);
            file.Tag.Album = albumTag;
            file.Save();
        }
    }

    private static int Index(string path) => int.Parse(Path.GetFileNameWithoutExtension(path)) - 1;

    private static (string? ReleaseId, string? RecordingId) Written(string path)
    {
        using TagLib.File file = TagLib.File.Create(path);
        return (file.Tag.MusicBrainzReleaseId, file.Tag.MusicBrainzTrackId);
    }
}
