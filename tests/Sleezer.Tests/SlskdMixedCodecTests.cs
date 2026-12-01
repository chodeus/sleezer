using Newtonsoft.Json;
using NLog;
using NzbDrone.Plugin.Sleezer.Core.Model;
using NzbDrone.Plugin.Sleezer.Core.Utilities;
using NzbDrone.Plugin.Sleezer.Indexers.Soulseek;
using Xunit;

namespace Sleezer.Tests;

// #274: 2 FLAC and an E-AC3 .m4a in one folder were sold as "[FLAC]" by a majority vote on extensions.
public class SlskdMixedCodecTests
{
    private const string Dir = @"Music\Moonward\Glass Harbour";
    private static readonly SlskdItemsParser Parser = new(LogManager.GetLogger("tests"));
    private static readonly SlskdSearchData AlbumSearch = new("Moonward", "Glass Harbour", false, false, 1, null);

    // Extension as GetFilteredFiles leaves it; slskd reports no bit depth for lossy files.
    private static SlskdFileData File(string dir, string name, int index) => Path.GetExtension(name) switch
    {
        ".flac" => new($@"{dir}\{name}", null, 16, 30_000_000 + index, 210 + index, ".flac", 44100, 0, false),
        ".m4a" or ".aac" => new($@"{dir}\{name}", 320, null, 8_000_000 + index, 210 + index, Path.GetExtension(name), 48000, 0, false),
        _ => new($@"{dir}\{name}", null, null, 2_000 + index, null, Path.GetExtension(name), null, 0, false),
    };

    private static IGrouping<string, SlskdFileData> Folder(string dir, params string[] names) =>
        names.Select((n, i) => File(dir, n, i)).GroupBy(f => SlskdTextProcessor.GetMergedDirectoryKey(f.Filename)).Single();

    private static AlbumData Release(string dir, int expectedTrackCount, params string[] names) =>
        Parser.CreateAlbumData(Folder(dir, names), AlbumSearch, new SlskdFolderData(dir, "", "", "", "peer", true, 1_000_000, 0, [], 0, 0, 0, [], 0), null, expectedTrackCount);

    // 3 tracks wanted (or a count not known): no one codec covers them, as with PYRO's 2 FLAC and an E-AC3 .m4a.
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void a_folder_mixing_codecs_is_rejected_and_names_them(int expectedTrackCount)
    {
        SlskdFolderVerdict v = Parser.JudgeFolder(Folder(Dir, "01 Lantern Song.flac", "02 Tidewater.flac", "03 Salt Road.m4a"), AlbumSearch, null, expectedTrackCount);

        Assert.False(v.Matched);
        Assert.Equal(["artist named", "album named", "mixed codecs (FLAC, AAC)"], v.Reasons);
    }

    // Lidarr parses "[Unknown] [WEB]" as MP3-320, so a mixed folder must not carry a WEB tag, even one its path names.
    [Theory]
    [InlineData(Dir, "Moonward - Glass Harbour [Unknown] [Soulseek]")]
    [InlineData(@"Music\Moonward\Moonward - Glass Harbour [WEB FLAC]", "Moonward - Glass Harbour [Unknown] [Soulseek]")]
    [InlineData(@"Music\Moonward\Moonward - Glass Harbour [CD FLAC]", "Moonward - Glass Harbour [Unknown] [CD] [Soulseek]")]
    public void a_mixed_folder_is_titled_with_no_codec_and_no_web_claim(string dir, string title)
    {
        AlbumData album = Release(dir, 3, "01 Lantern Song.flac", "02 Tidewater.flac", "03 Salt Road.m4a");

        Assert.False(album.MatchedSearchCriteria);
        Assert.Equal(title, album.ToReleaseInfo().Title);
    }

    [Fact]
    public void a_one_codec_folder_keeps_its_codec_tag_and_match()
    {
        AlbumData album = Release(Dir, 3, "01 Lantern Song.flac", "02 Tidewater.flac", "03 Salt Road.flac");

        Assert.True(album.MatchedSearchCriteria);
        Assert.Equal("Moonward - Glass Harbour [FLAC 16bit 44.1kHz] [WEB]", album.ToReleaseInfo().Title);
    }

    [Fact]
    public void two_extensions_of_one_codec_are_one_codec()
    {
        AlbumData album = Release(Dir, 2, "01 Lantern Song.m4a", "02 Tidewater.aac");

        Assert.True(album.MatchedSearchCriteria);
        Assert.Equal(AudioFormat.AAC, album.Codec);
    }

    // A bonus video (.mp4 reads as AAC) must not sink a whole FLAC album.
    [Fact]
    public void a_codec_that_covers_the_release_is_kept_and_the_rest_left_out()
    {
        AlbumData album = Release(Dir, 3, "01 Lantern Song.flac", "02 Tidewater.flac", "03 Salt Road.flac", "Glass Harbour (Live Video).mp4");

        Assert.True(album.MatchedSearchCriteria);
        Assert.Equal(["01 Lantern Song.flac", "02 Tidewater.flac", "03 Salt Road.flac"], JsonConvert.DeserializeObject<List<SlskdFileData>>(album.CustomString)!.Select(f => Path.GetFileName(f.Filename!.Replace('\\', '/'))));
        Assert.Equal("Moonward - Glass Harbour [FLAC 16bit 44.1kHz] [WEB]", album.ToReleaseInfo().Title);
    }

    // Match Release Tracks must count the kept files, not the video beside them.
    [Fact]
    public void match_release_tracks_counts_only_the_kept_codec()
    {
        SlskdFolderVerdict v = Parser.JudgeFolder(Folder(Dir, "01 Lantern Song.flac", "02 Tidewater.flac", "03 Salt Road.flac", "Glass Harbour (Live Video).mp4"),
            AlbumSearch, new SlskdSettings { MatchReleaseTracks = true }, 3);

        Assert.True(v.Matched);
        Assert.Equal(["artist named", "album named", "took the 3 FLAC files, left out 1 AAC"], v.Reasons);
    }

    [Fact]
    public void when_two_codecs_each_cover_the_release_the_lossless_one_is_kept()
    {
        SlskdFolderVerdict v = Parser.JudgeFolder(
            Folder(Dir, "01 Lantern Song.m4a", "02 Tidewater.m4a", "03 Salt Road.m4a", "01 Lantern Song.flac", "02 Tidewater.flac", "03 Salt Road.flac"), AlbumSearch, null, 3);

        Assert.True(v.Matched);
        Assert.Equal(["artist named", "album named", "took the 3 FLAC files, left out 3 AAC"], v.Reasons);
        Assert.All(v.FilesToDownload, f => Assert.EndsWith(".flac", f.Filename));
    }

    [Fact]
    public void extras_beside_the_audio_are_not_a_codec()
    {
        SlskdFolderVerdict v = Parser.JudgeFolder(Folder(Dir, "01 Lantern Song.flac", "02 Tidewater.flac", "Glass Harbour.cue", "rip.log", "cover.jpg"), AlbumSearch, null, 0);

        Assert.True(v.Matched);
        Assert.Equal(["artist named", "album named"], v.Reasons);
    }

    // The wanted track is the odd codec out: judged after plucking, no codec reason claims the FLAC files.
    [Fact]
    public void a_single_taken_from_a_mixed_folder_is_judged_on_the_track_taken()
    {
        SlskdFolderVerdict v = Parser.JudgeFolder(Folder(Dir, "01 Tidewater.m4a", "02 Lantern Song.flac", "03 Salt Road.flac"),
            new SlskdSearchData("Moonward", "Tidewater", false, false, 1, null, TrackCount: 1, Tracks: ["Tidewater"], AlbumType: "Single"), null, 1);

        Assert.True(v.Matched);
        Assert.Equal("01 Tidewater.m4a", Path.GetFileName(v.FilesToDownload.Single().Filename!.Replace('\\', '/')));
        Assert.Contains("took 1 of 3 audio files", v.Reasons);
        Assert.DoesNotContain(v.Reasons, r => r.StartsWith("took the "));
    }
}
