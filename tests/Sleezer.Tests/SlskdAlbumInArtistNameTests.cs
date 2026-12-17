using NLog;
using NzbDrone.Plugin.Sleezer.Core.Model;
using NzbDrone.Plugin.Sleezer.Indexers.Soulseek;
using Xunit;

namespace Sleezer.Tests;

// An album whose words lie inside the artist's name (self-titled, "Road" by Salt Road): its folder names it only by the album's name, beside the artist's and years.
public class SlskdAlbumInArtistNameTests
{
    private static readonly SlskdItemsParser Parser = new(LogManager.GetLogger("tests"));

    private static readonly string[] Untitled = ["01.flac", "02.flac", "03.flac", "04.flac"];
    private static readonly string[] OwnTitles = ["01 - Ember Line.flac", "02 - North Gate.flac", "03 - Quiet Hours.flac", "04 - Lantern Drift.flac"];

    private static AlbumData Release(string folder, string album = "Salt Road", string artist = "Salt Road", string[]? files = null, bool interactive = false, SlskdSettings? settings = null)
    {
        List<SlskdFileData> list = [.. (files ?? Untitled).Select((name, i) =>
            new SlskdFileData($@"{folder}\{name}", null, 16, 30_000_000 + (i * 1_000_000), 200, "flac", 44100, 0, false))];
        IGrouping<string, SlskdFileData> group = SlskdTextProcessor.GroupByRelease(list).Single();
        SlskdFolderData folderData = Parser.ParseFolderName(group.Key) with { Username = "user", HasFreeUploadSlot = true, FileCount = list.Count };
        SlskdSearchData search = new(artist, album, interactive, false, 1, null, TrackCount: 4,
            Tracks: ["Ember Line", "North Gate", "Quiet Hours", "Lantern Drift"], AlbumType: "Album", TrackDurations: [200_000, 200_000, 200_000, 200_000]);
        return Parser.CreateAlbumData(group, search, folderData, settings, 4);
    }

    [Theory]
    [InlineData(@"Music\Salt Road - Glass Harbour (2001)")]
    [InlineData(@"Music\Salt Road\Salt Road - [1996] - Glass Harbour {2004 remaster}")]
    [InlineData(@"Music\Salt Road\Glass Harbour (2001)")]
    [InlineData(@"Music\Salt Road - Salt Road's Night Circus")]
    [InlineData(@"Music\Kaleidoscope - Salt Road (1967)")]
    [InlineData(@"Music\Salt Road\2001")]
    [InlineData(@"Music\Salt Road (Greatest Hits)")]
    [InlineData(@"Music\Salt Road\Salt Road [Glass Harbour]")]
    [InlineData(@"Music\SaltRoad - Glass Harbour")]
    public void a_folder_naming_the_artist_beside_another_title_is_not_the_self_titled_album(string folder) =>
        Assert.False(Release(folder).MatchedSearchCriteria);

    [Theory]
    [InlineData(@"Music\Salt Road - Salt Road (2001)")]
    [InlineData(@"Music\Salt Road\Salt Road")]
    [InlineData(@"Music\Salt Road\1999 - Salt Road")]
    [InlineData(@"Music\Salt Road (2001)")]
    [InlineData(@"Music\Salt Road\Salt Road （2001）")]
    [InlineData(@"Music\Salt Road - Salt Road [2001]")]
    [InlineData(@"Music\Salt Road – Salt Road (2001)")]
    [InlineData(@"Music\Salt_Road_-_Salt_Road_(2001)")]
    [InlineData(@"Music\Salt Road ~ Salt Road")]
    [InlineData(@"Music\SaltRoad - Salt Road (2001)")]
    public void a_folder_of_the_name_alone_is_the_self_titled_album(string folder)
    {
        AlbumData release = Release(folder);

        Assert.True(release.MatchedSearchCriteria);
        Assert.StartsWith("Salt Road - Salt Road ", release.ToReleaseInfo().Title);
    }

    [Fact]
    public void disc_folders_are_named_by_their_album_folder() =>
        Assert.True(Release(@"Music\Salt Road - Salt Road (2001)", files: [@"CD1\01.flac", @"CD1\02.flac", @"CD2\01.flac", @"CD2\02.flac"]).MatchedSearchCriteria);

    [Theory]
    [InlineData(@"Music\Salt Road - Self Titled")]
    [InlineData(@"Music\Salt Road (Deluxe Edition) [FLAC]")]
    public void the_album_s_track_titles_still_carry_a_folder_with_other_words(string folder)
    {
        Assert.True(Release(folder, files: OwnTitles).MatchedSearchCriteria);
        Assert.False(Release(folder).MatchedSearchCriteria);
    }

    [Fact]
    public void a_name_with_brackets_names_its_own_album() =>
        Assert.True(Release(@"Music\(ash) v.k. - (ash) v.k. (1997)", album: "(ash) v.k.", artist: "(ash) v.k.").MatchedSearchCriteria);

    [Theory]
    [InlineData(@"Music\Salt Road - Road (2016)", true)]
    [InlineData(@"Music\Salt Road\Road", true)]
    [InlineData(@"Music\Salt Road - Glass Harbour (2016)", false)]
    [InlineData(@"Music\Salt Road - Road Trip", false)]
    [InlineData(@"Music\Salt Road\Salt Road", false)]
    public void an_album_inside_the_artist_s_name_is_named_only_beside_it(string folder, bool matched) =>
        Assert.Equal(matched, Release(folder, album: "Road").MatchedSearchCriteria);

    [Theory]
    [InlineData(@"Music\The The - The The (1983)", true)]
    [InlineData(@"Music\The The - Soul Mining", false)]
    public void a_name_of_stop_words_is_its_own_album_only_alone(string folder, bool matched) =>
        Assert.Equal(matched, Release(folder, album: "The The", artist: "The The").MatchedSearchCriteria);

    [Theory]
    [InlineData(@"Music\The 1987 - The 1987 (2013)", "The 1987", "The 1987", true)]
    [InlineData(@"Music\Salt Road 2000 - Glass Harbour", "Road", "Salt Road 2000", false)]
    public void a_number_in_the_name_is_not_taken_for_a_year(string folder, string album, string artist, bool matched) =>
        Assert.Equal(matched, Release(folder, album: album, artist: artist).MatchedSearchCriteria);

    [Theory]
    [InlineData(@"Music\Salt RoadKings - Salt Road Kings (1984)", true)]
    [InlineData(@"Music\SaltRoad Kings - SaltRoad Kings (1984)", true)]
    [InlineData(@"Music\Salt RoadKings - Glass Harbour", false)]
    public void a_name_run_together_in_part_is_the_artist_too(string folder, bool matched) =>
        Assert.Equal(matched, Release(folder, album: "Salt Road Kings", artist: "Salt Road Kings").MatchedSearchCriteria);

    // A Windows share stores "K>O" as "K_O", read "ko".
    [Theory]
    [InlineData(@"Music\K_O - K_O (2001)", "K>O", true)]
    [InlineData(@"Music\K_O - KO (2001)", "KO", true)]
    [InlineData(@"Music\K_O - Glass Harbour (2001)", "KO", false)]
    public void a_windows_share_s_spelling_of_the_name_is_the_artist_too(string folder, string album, bool matched) =>
        Assert.Equal(matched, Release(folder, album: album, artist: "K>O").MatchedSearchCriteria);

    [Theory]
    [InlineData("Glass Harbour", @"Music\Salt Road - Glass Harbour")]
    [InlineData("Salt Flats", @"Music\Salt Road\Salt Flats (2003)")]
    public void an_album_outside_the_artist_s_name_is_named_as_before(string album, string folder) =>
        Assert.True(Release(folder, album: album).MatchedSearchCriteria);

    [Fact]
    public void an_interactive_search_lists_the_other_album_under_its_own_title()
    {
        AlbumData release = Release(@"Music\Salt Road - Glass Harbour (2001)", interactive: true);

        Assert.False(release.MatchedSearchCriteria);
        Assert.StartsWith("Salt Road - Glass Harbour ", release.ToReleaseInfo().Title);
    }

    [Fact]
    public void an_unmatched_folder_drops_the_artist_s_name_from_its_album() =>
        Assert.Equal("Glass Harbour", Release(@"Music\Salt Road Glass Harbour", album: "Quiet Water", interactive: true).AlbumName);

    [Fact]
    public void match_release_tracks_still_takes_the_self_titled_album() =>
        Assert.True(Release(@"Music\Salt Road - Salt Road (2001)", files: OwnTitles, settings: new SlskdSettings { MatchReleaseTracks = true }).MatchedSearchCriteria);
}
