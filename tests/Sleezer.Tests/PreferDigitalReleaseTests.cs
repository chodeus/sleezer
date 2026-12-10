using NLog;
using NLog.Targets;
using NzbDrone.Common.Disk;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MediaFiles.TrackImport;
using NzbDrone.Core.MediaFiles.TrackImport.Identification;
using NzbDrone.Core.Music;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Plugin.Sleezer.Core.PostProcessing;
using NzbDrone.Plugin.Sleezer.Core.Utilities;
using Sleezer.Tests.Fakes;
using Xunit;
using Fake = Sleezer.Tests.PreImportTaggerWholeDownloadTests.Fake;

namespace Sleezer.Tests;

// The real tagger and its digital steering; Lidarr's services, the disk and MusicBrainz are faked.
public class PreferDigitalReleaseTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "prefer-digital-" + Guid.NewGuid().ToString("N"));
    private readonly string _dir;

    public PreferDigitalReleaseTests()
    {
        _dir = Path.Combine(_root, "Artist - Wanted Album");
        Directory.CreateDirectory(_dir);
    }

    public void Dispose() => Directory.Delete(_root, true);

    private string[] Files(params string[] titles) => [.. titles.Select((title, i) =>
    {
        string path = Path.Combine(_dir, $"{i + 1:00}.flac");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "silence.flac"), path);
        using TagLib.File file = TagLib.File.Create(path);
        file.Tag.Title = title;
        file.Tag.Album = "Store Album";
        file.Tag.Performers = ["Artist"];
        file.Save();
        return path;
    })];

    private static string ReleaseTag(string path)
    {
        using TagLib.File file = TagLib.File.Create(path);
        return file.Tag.MusicBrainzReleaseId;
    }

    private static AlbumRelease Release(string id, string format, bool monitored, params string[] titles) => new()
    {
        Title = "Wanted Album",
        ForeignReleaseId = id,
        TrackCount = titles.Length,
        Monitored = monitored,
        Media = [new Medium { Number = 1, Format = format }],
        Tracks = new LazyLoaded<List<Track>>([.. titles.Select((t, i) => new Track { Title = t, AbsoluteTrackNumber = i + 1, ForeignRecordingId = $"rec-{i + 1}", Duration = 200_000 })])
    };

    private static (Album Album, Artist Artist) AlbumOf(string type, params AlbumRelease[] releases) => AlbumOf(type, true, releases);

    private static (Album Album, Artist Artist) AlbumOf(string type, bool anyReleaseOk, params AlbumRelease[] releases)
    {
        Artist artist = new() { Metadata = new LazyLoaded<ArtistMetadata>(new ArtistMetadata { Name = "Artist" }) };
        Album album = new() { Title = "Wanted Album", AlbumType = type, AnyReleaseOk = anyReleaseOk, AlbumReleases = new LazyLoaded<List<AlbumRelease>>([.. releases]), Artist = new LazyLoaded<Artist>(artist), SecondaryTypes = [] };
        return (album, artist);
    }

    private static Distance Dist(double value)
    {
        Distance distance = new();
        distance.Add("track_title", value);
        return distance;
    }

    // Lidarr's identification: the forced release when there is one, else its own pick, at that release's album distance.
    private static List<LocalAlbumRelease> Identified(List<LocalTrack> files, AlbumRelease release, double distance)
    {
        TrackMapping mapping = new() { LocalExtra = [], MBExtra = [] };
        List<LocalTrack> ordered = [.. files.OrderBy(f => f.Path, StringComparer.Ordinal)];
        for (int i = 0; i < ordered.Count; i++)
        {
            ordered[i].Distance = Dist(0.0);
            mapping.Mapping.Add(ordered[i], Tuple.Create(release.Tracks.Value[i], ordered[i].Distance));
        }

        return [new LocalAlbumRelease(ordered) { Distance = Dist(distance), TrackMapping = mapping, AlbumRelease = release }];
    }

    // As Lidarr's writer: the track's own release id, which TrackGroupingService groups the download by.
    private static void WriteAsLidarr(TrackFile trackFile)
    {
        Track track = trackFile.Tracks.Value[0];
        using TagLib.File file = TagLib.File.Create(trackFile.Path);
        file.Tag.Album = "Wanted Album";
        file.Tag.MusicBrainzReleaseId = track.AlbumRelease.Value.ForeignReleaseId;
        ((TagLib.Ogg.XiphComment)file.GetTag(TagLib.TagTypes.Xiph, true)).SetField("MUSICBRAINZ_TRACKID", track.ForeignRecordingId);
        file.Save();
    }

    private static PreImportTagger Tagger(AlbumRelease lidarrPick, Logger logger, Func<AlbumRelease, double>? distanceOf = null, List<string>? identified = null)
    {
        IIdentificationService identify = Fake.Of<IIdentificationService>((_, a) =>
        {
            AlbumRelease release = ((IdentificationOverrides)a![1]!).AlbumRelease ?? lidarrPick;
            identified?.Add(release.ForeignReleaseId);
            return Identified((List<LocalTrack>)a[0]!, release, distanceOf?.Invoke(release) ?? 0.05);
        });
        IAudioTagService tags = Fake.Of<IAudioTagService>((m, a) =>
        {
            if (m.Name == nameof(IAudioTagService.ReadTags))
            {
                using TagLib.File file = TagLib.File.Create((string)a![0]!);
                return new ParsedTrackInfo { Title = file.Tag.Title, AlbumTitle = file.Tag.Album, ArtistTitle = "Artist", TrackNumbers = [0], Duration = TimeSpan.FromSeconds(200) };
            }

            if (m.Name == nameof(IAudioTagService.WriteTags))
                WriteAsLidarr((TrackFile)a![0]!);

            return null;
        });
        IDiskProvider disk = Fake.Of<IDiskProvider>((m, a) => m.Name switch
        {
            nameof(IDiskProvider.FolderExists) => Directory.Exists((string)a![0]!),
            nameof(IDiskProvider.GetFiles) => Directory.GetFiles((string)a![0]!, "*", SearchOption.AllDirectories),
            _ => throw new NotSupportedException(m.Name)
        });

        return new PreImportTagger(identify, tags, Fake.Of<IFingerprintingService>((m, _) => throw new NotSupportedException(m.Name)),
            Fake.Of<ITrackService>((m, _) => throw new NotSupportedException(m.Name)), Fake.Of<IReleaseService>((m, _) => throw new NotSupportedException(m.Name)),
            disk, Fake.Of<IMusicBrainzLookups>((_, _) => null), logger);
    }

    // As a store client runs it: the download came from a digital source.
    private Task<PreImportTagger.TaggingResult> TagFromStore(PreImportTagger tagger, Album album, Artist artist, bool preferDigitalMedia = true) =>
        tagger.TagCompletedDownloadAsync(album, artist, null, "download", _dir, 0.15, false, CancellationToken.None, preferDigitalMedia: preferDigitalMedia);

    [Fact]
    public async Task A_store_download_is_tagged_as_the_digital_release_when_Lidarr_picks_the_CD()
    {
        AlbumRelease cd = Release("cd-release", "CD", monitored: true, "Lantern Song", "Salt Road");
        (Album album, Artist artist) = AlbumOf("Album", cd, Release("digital-release", "Digital Media", monitored: false, "Lantern Song", "Salt Road"));
        string[] paths = Files("Lantern Song", "Salt Road");

        (Logger logger, MemoryTarget logs) = TestLogs.Capturing("tagger");

        PreImportTagger.TaggingResult result = await TagFromStore(Tagger(cd, logger), album, artist);

        Assert.Equal(2, result.Tagged);
        Assert.All(paths, p => Assert.Equal("digital-release", ReleaseTag(p)));
        Assert.Contains("Info|Pre-import tag: steering \"download\" onto Digital Media release \"Wanted Album [digital-release]\" (distance 0.050); Lidarr's pick within 0.150: \"Wanted Album [cd-release] at 0.050\"", logs.Logs);
    }

    [Fact]
    public async Task A_store_download_keeps_Lidarrs_pick_and_says_so_when_no_digital_release_has_its_length()
    {
        AlbumRelease cd = Release("cd-release", "CD", monitored: true, "Lantern Song", "Salt Road");
        (Album album, Artist artist) = AlbumOf("Album", cd, Release("digital-release", "Digital Media", monitored: false, "Lantern Song", "Salt Road", "Bonus Song"));
        string[] paths = Files("Lantern Song", "Salt Road");
        (Logger logger, MemoryTarget logs) = TestLogs.Capturing("tagger");

        PreImportTagger.TaggingResult result = await TagFromStore(Tagger(cd, logger), album, artist);

        Assert.Equal(2, result.Tagged);
        Assert.All(paths, p => Assert.Equal("cd-release", ReleaseTag(p)));
        Assert.Contains("Info|Pre-import tag: \"download\" came from a digital source but MusicBrainz has no 2-track Digital Media release for \"Wanted Album\"; Lidarr's pick within 0.150: \"Wanted Album [cd-release] at 0.050\"", logs.Logs);
    }

    // No release matches as an album, so the digital fallback is held and the title pass runs: against it, not the monitored CD.
    [Fact]
    public async Task A_store_EP_no_release_matches_is_tagged_by_title_as_the_digital_release()
    {
        AlbumRelease cd = Release("cd-release", "CD", monitored: true, "Lantern Song", "Salt Road");
        (Album album, Artist artist) = AlbumOf("EP", cd, Release("digital-release", "Digital Media", monitored: false, "Lantern Song", "Salt Road"));
        string[] paths = Files("Lantern Song", "Salt Road");

        (Logger logger, MemoryTarget logs) = TestLogs.Capturing("tagger");

        PreImportTagger.TaggingResult result = await TagFromStore(Tagger(cd, logger, _ => 0.5), album, artist);

        Assert.Equal(2, result.Tagged);
        Assert.All(paths, p => Assert.Equal("digital-release", ReleaseTag(p)));
        Assert.Contains("Warn|Pre-import tag: \"download\" came from a digital source but none of the 1 Digital Media release(s) for \"Wanted Album\" mapped within 0.150; Lidarr's pick within it: \"none\"", logs.Logs);
    }

    [Fact]
    public async Task A_store_download_keeps_Lidarrs_CD_when_the_digital_release_misses()
    {
        AlbumRelease cd = Release("cd-release", "CD", monitored: true, "Lantern Song", "Salt Road");
        (Album album, Artist artist) = AlbumOf("Album", cd, Release("digital-release", "Digital Media", monitored: false, "Lantern Song", "Salt Road"));
        string[] paths = Files("Lantern Song", "Salt Road");
        (Logger logger, MemoryTarget logs) = TestLogs.Capturing("tagger");

        PreImportTagger.TaggingResult result = await TagFromStore(Tagger(cd, logger, r => r == cd ? 0.05 : 0.5), album, artist);

        Assert.Equal(2, result.Tagged);
        Assert.All(paths, p => Assert.Equal("cd-release", ReleaseTag(p)));
        Assert.Contains("Warn|Pre-import tag: \"download\" came from a digital source but none of the 1 Digital Media release(s) for \"Wanted Album\" mapped within 0.150; Lidarr's pick within it: \"Wanted Album [cd-release] at 0.050\"", logs.Logs);
    }

    [Fact]
    public async Task A_store_download_Lidarr_already_tags_as_the_digital_release_is_identified_once()
    {
        AlbumRelease digital = Release("digital-release", "Digital Media", monitored: false, "Lantern Song", "Salt Road");
        (Album album, Artist artist) = AlbumOf("Album", Release("cd-release", "CD", monitored: true, "Lantern Song", "Salt Road"), digital);
        string[] paths = Files("Lantern Song", "Salt Road");
        List<string> identified = [];

        PreImportTagger.TaggingResult result = await TagFromStore(Tagger(digital, LogManager.CreateNullLogger(), identified: identified), album, artist);

        Assert.Equal(2, result.Tagged);
        Assert.All(paths, p => Assert.Equal("digital-release", ReleaseTag(p)));
        Assert.Equal(["digital-release"], identified);
    }

    // A Soulseek download can be a rip of any pressing, so Lidarr's CD stands.
    [Fact]
    public async Task A_download_not_from_a_store_keeps_Lidarrs_CD()
    {
        AlbumRelease cd = Release("cd-release", "CD", monitored: true, "Lantern Song", "Salt Road");
        (Album album, Artist artist) = AlbumOf("Album", cd, Release("digital-release", "Digital Media", monitored: false, "Lantern Song", "Salt Road"));
        string[] paths = Files("Lantern Song", "Salt Road");

        PreImportTagger.TaggingResult result = await TagFromStore(Tagger(cd, LogManager.CreateNullLogger()), album, artist, preferDigitalMedia: false);

        Assert.Equal(2, result.Tagged);
        Assert.All(paths, p => Assert.Equal("cd-release", ReleaseTag(p)));
    }

    [Fact]
    public async Task A_store_download_steered_off_a_poorly_matched_CD_says_Lidarr_had_no_pick_within_the_threshold()
    {
        AlbumRelease cd = Release("cd-release", "CD", monitored: true, "Lantern Song", "Salt Road");
        (Album album, Artist artist) = AlbumOf("Album", cd, Release("digital-release", "Digital Media", monitored: false, "Lantern Song", "Salt Road"));
        string[] paths = Files("Lantern Song", "Salt Road");
        (Logger logger, MemoryTarget logs) = TestLogs.Capturing("tagger");

        PreImportTagger.TaggingResult result = await TagFromStore(Tagger(cd, logger, r => r == cd ? 0.5 : 0.05), album, artist);

        Assert.Equal(2, result.Tagged);
        Assert.All(paths, p => Assert.Equal("digital-release", ReleaseTag(p)));
        Assert.Contains("Info|Pre-import tag: steering \"download\" onto Digital Media release \"Wanted Album [digital-release]\" (distance 0.050); Lidarr's pick within 0.150: \"none\"", logs.Logs);
    }

    // Any Release OK off: Lidarr imports only the pinned release, so a store download stays on it.
    [Fact]
    public async Task A_store_download_of_a_pinned_release_is_not_steered_onto_the_digital_release()
    {
        AlbumRelease cd = Release("cd-release", "CD", monitored: true, "Lantern Song", "Salt Road");
        (Album album, Artist artist) = AlbumOf("Album", false, cd, Release("digital-release", "Digital Media", monitored: false, "Lantern Song", "Salt Road"));
        string[] paths = Files("Lantern Song", "Salt Road");
        List<string> identified = [];

        PreImportTagger.TaggingResult result = await TagFromStore(Tagger(cd, LogManager.CreateNullLogger(), identified: identified), album, artist);

        Assert.Equal(2, result.Tagged);
        Assert.All(paths, p => Assert.Equal("cd-release", ReleaseTag(p)));
        Assert.Equal(["cd-release"], identified);
    }
}
