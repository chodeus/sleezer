using System.Text.Json;
using NLog;
using NzbDrone.Plugin.Sleezer.Indexers.Soulseek;
using NzbDrone.Plugin.Sleezer.Indexers.Soulseek.Search.Core;
using Xunit;

namespace Sleezer.Tests;

// SlskdItemsParser.JudgeFolder: the verdict and the reasons it gives.
public class SlskdFolderVerdictTests
{
    private static readonly SlskdItemsParser Parser = new(LogManager.GetLogger("tests"));

    private static SlskdFolderVerdict Judge(string folder, string[] fileNames, SlskdSearchData search, SlskdSettings? settings = null, int expected = 0)
    {
        List<SlskdFileData> files = [.. fileNames.Select((n, i) => new SlskdFileData($@"{folder}\{n}", null, 16, 30_000_000 + i, 210 + i, ".flac", 44100, 0, false))];
        return Parser.JudgeFolder(SlskdTextProcessor.GroupByRelease(files).Single(), search, settings, expected);
    }

    [Fact]
    public void a_single_named_like_its_album_is_not_found_in_another_track_of_that_album()
    {
        SlskdFolderVerdict v = Judge(@"Music\Moonward\Glass Harbour", ["Moonward - Glass Harbour - 04 - Lantern Song.flac"],
            new SlskdSearchData("Moonward", "Glass Harbour", false, false, 1, null, TrackCount: 1, Tracks: ["Glass Harbour"]),
            new SlskdSettings { MatchReleaseTracks = true }, expected: 1);

        Assert.False(v.Matched);
        Assert.Contains("holds none of the wanted tracks", v.Reasons);
    }

    [Fact]
    public void an_album_shared_as_two_sibling_disc_folders_is_one_matching_release()
    {
        string[] names =
        [
            @"Music\Moonward\Glass Harbour (CD1)\01 Lantern Song.flac", @"Music\Moonward\Glass Harbour (CD1)\02 Tidewater.flac",
            @"Music\Moonward\Glass Harbour (CD2)\01 Saltmarsh.flac", @"Music\Moonward\Glass Harbour (CD2)\02 Low Bells.flac",
        ];
        List<SlskdFileData> files = [.. names.Select((n, i) => new SlskdFileData(n, null, 16, 30_000_000 + i, 210 + i, ".flac", 44100, 0, false))];

        IGrouping<string, SlskdFileData> release = Assert.Single(SlskdTextProcessor.GroupByRelease(files));
        SlskdFolderVerdict v = Parser.JudgeFolder(release,
            new SlskdSearchData("Moonward", "Glass Harbour", false, false, 4, null, TrackCount: 4, Tracks: ["Lantern Song", "Tidewater", "Saltmarsh", "Low Bells"]),
            new SlskdSettings { MatchReleaseTracks = true }, 4);

        Assert.Equal(@"Music\Moonward\Glass Harbour", release.Key);
        Assert.True(v.Matched, string.Join("; ", v.Reasons));
        Assert.Equal(4, v.FilesToDownload.Count);
    }

    [Fact]
    public void a_hires_album_whose_names_carry_its_format_is_the_release()
    {
        SlskdFolderVerdict v = Judge(@"Music\Moonward\Glass Harbour", ["01 Lantern Song [24-96].flac", "02 Tidewater [24-96].flac"],
            new SlskdSearchData("Moonward", "Glass Harbour", false, false, 1, null, TrackCount: 2, Tracks: ["Lantern Song", "Tidewater"]),
            new SlskdSettings { MatchReleaseTracks = true }, expected: 2);

        Assert.True(v.Matched);
    }

    [Fact]
    public void a_folder_naming_the_artist_and_album_matches_and_says_so()
    {
        SlskdFolderVerdict v = Judge(@"Music\Moonward\Glass Harbour", ["01 Lantern Song.flac"], new SlskdSearchData("Moonward", "Glass Harbour", false, false, 1, null));

        Assert.True(v.Matched);
        Assert.Equal(["artist named", "album named"], v.Reasons);
    }

    [Fact]
    public void a_folder_naming_neither_the_artist_nor_the_album_says_both_checks_failed()
    {
        SlskdFolderVerdict v = Judge(@"Music\Salt Road\Driftwood", ["01 Lantern Song.flac"], new SlskdSearchData("Moonward", "Glass Harbour", false, false, 1, null));

        Assert.False(v.Matched);
        Assert.Equal(["artist not named", "album not named", "artist and album not named together"], v.Reasons);
    }

    [Theory]
    [InlineData(@"Music\Moonward\Moonward - ÷ (2017)", true)]
    [InlineData(@"Music\Moonward\Moonward - x (2014)", false)]
    [InlineData(@"Music\Moonward ÷ Tide\Glass Harbour", false)]
    [InlineData(@"Music\Moonward\Glass÷Harbour", false)]
    public void a_marks_only_album_needs_its_marks_in_the_album_folder(string folder, bool matched)
    {
        SlskdFolderVerdict v = Judge(folder, ["01 Lantern Song.flac"], new SlskdSearchData("Moonward", "÷", false, false, 1, null));

        Assert.Equal(matched, v.Matched);
        Assert.Contains(matched ? "album named" : "album not named", v.Reasons);
    }

    [Fact]
    public void spaced_marks_match_the_same_marks_in_the_folder()
    {
        SlskdFolderVerdict v = Judge(@"Music\Moonward\Moonward - ✞ ✦", ["01 Lantern Song.flac"], new SlskdSearchData("Moonward", "✞ ✦", false, false, 1, null));

        Assert.True(v.Matched);
        Assert.Contains("album named", v.Reasons);
    }

    // "++" is another album; "+" with folder punctuation around it is this one.
    [Theory]
    [InlineData(@"Music\Moonward\Moonward - ++", false)]
    [InlineData(@"Music\Moonward\Moonward - + (2019)", true)]
    [InlineData(@"Music\Moonward\Moonward-+", true)]
    public void a_mark_album_is_not_named_by_a_longer_run_of_marks(string folder, bool named)
    {
        SlskdFolderVerdict v = Judge(folder, ["01 Lantern Song.flac"], new SlskdSearchData("Moonward", "+", false, false, 1, null));

        Assert.Contains(named ? "album named" : "album not named", v.Reasons);
    }

    // With no artist to name, a parent folder's "+" would otherwise pass any album beneath it.
    [Fact]
    public void marks_in_a_parent_folder_do_not_name_the_album()
    {
        SlskdFolderVerdict v = Judge(@"Music\Moon+Ward\Driftwood", ["01 Lantern Song.flac"], new SlskdSearchData(null, "+", false, false, 1, null));

        Assert.False(v.Matched);
        Assert.Contains("album not named", v.Reasons);
    }

    [Fact]
    public void a_different_volume_says_the_volume_differs()
    {
        SlskdFolderVerdict v = Judge(@"Music\Moonward\Glass Harbour Vol. 3", ["01 Lantern Song.flac"], new SlskdSearchData("Moonward", "Glass Harbour Vol. 2", false, false, 1, null));

        Assert.False(v.Matched);
        Assert.Contains("volume series differs", v.Reasons);
        Assert.DoesNotContain("album not named", v.Reasons);
    }

    [Fact]
    public void an_artist_only_search_gives_no_album_reason()
    {
        SlskdFolderVerdict v = Judge(@"Music\Moonward\Glass Harbour", ["01 Lantern Song.flac"], new SlskdSearchData("Moonward", null, false, false, 1, null));

        Assert.True(v.Matched);
        Assert.Equal(["artist named"], v.Reasons);
    }

    [Fact]
    public void the_track_title_share_reads_the_same_in_any_culture()
    {
        System.Globalization.CultureInfo saved = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            SlskdFolderVerdict v = Judge(@"Music\Unsorted", ["01 Lantern Song.flac", "02 Tidewater.flac"],
                new SlskdSearchData("Moonward", "Glass Harbour", false, false, 1, null, TrackCount: 2, Tracks: ["Lantern Song", "Tidewater"]));

            Assert.Contains("track titles 100%", v.Reasons);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = saved;
        }
    }

    [Fact]
    public void a_volume_search_names_the_volume_route()
    {
        SlskdFolderVerdict v = Judge(@"Music\Moonward\Glass Harbour Vol. 2", ["01 Lantern Song.flac"], new SlskdSearchData("Moonward", "Glass Harbour Vol. 2", false, false, 1, null));

        Assert.True(v.Matched);
        Assert.Contains("volume series matches", v.Reasons);
    }

    [Fact]
    public void track_titles_that_carry_the_match_are_counted()
    {
        SlskdFolderVerdict v = Judge(@"Music\Unsorted", ["01 Lantern Song.flac", "02 Tidewater.flac"],
            new SlskdSearchData("Moonward", "Glass Harbour", false, false, 1, null, TrackCount: 2, Tracks: ["Lantern Song", "Tidewater"]));

        Assert.True(v.Matched);
        Assert.Contains("track titles 100%", v.Reasons);
    }

    // A single has one wanted title; alone, in a folder naming neither artist nor album, it proves nothing.
    [Theory]
    [InlineData(@"Music\Salt Road\Driftwood (2024)", "02 - Harbour (Lantern Song).flac")]
    [InlineData(@"Music\Rox Oxley\Double Trouble", "-12-Lantern Song.flac")]
    public void one_track_title_does_not_stand_in_for_an_artist_named_nowhere(string folder, string file)
    {
        SlskdFolderVerdict v = Judge(folder, [file], new SlskdSearchData("Ox", "Lantern Song", false, false, 1, null, TrackCount: 1, Tracks: ["Lantern Song"]));

        Assert.False(v.Matched);
        Assert.Contains("one track title, neither artist nor album named", v.Reasons);
    }

    // The artist's name inside the wanted title is the title, not the artist.
    [Fact]
    public void a_title_word_is_not_the_artist_named_in_the_file()
    {
        SlskdFolderVerdict v = Judge(@"Music\Salt Road\Driftwood", ["01 Ox Lantern Song.flac"],
            new SlskdSearchData("Ox", "Glass Harbour", false, false, 1, null, TrackCount: 1, Tracks: ["Ox Lantern Song"]));

        Assert.False(v.Matched);
        Assert.Contains("one track title, neither artist nor album named", v.Reasons);
    }

    // The track number is not the artist either.
    [Fact]
    public void a_track_number_is_not_the_artist_named_in_the_file()
    {
        SlskdFolderVerdict v = Judge(@"Music\Salt Road\Driftwood", ["2 - Lantern Song.flac"],
            new SlskdSearchData("2", "Glass Harbour", false, false, 1, null, TrackCount: 1, Tracks: ["Lantern Song"]));

        Assert.False(v.Matched);
        Assert.Contains("one track title, neither artist nor album named", v.Reasons);
    }

    // Two files end with the title; the one naming the artist counts, whichever comes first.
    [Theory]
    [InlineData("Other - Lantern Song.flac", "Moonward - Lantern Song.flac")]
    [InlineData("Moonward - Lantern Song.flac", "Other - Lantern Song.flac")]
    public void the_file_naming_the_artist_counts_whatever_the_order(string first, string second)
    {
        SlskdFolderVerdict v = Judge(@"Music\Unsorted", [first, second],
            new SlskdSearchData("Moonward", "Glass Harbour", false, false, 1, null, TrackCount: 1, Tracks: ["Lantern Song"]));

        Assert.True(v.Matched);
    }

    // Only the file's own title is taken out, so another wanted title that is the artist's name still names the artist.
    [Fact]
    public void a_wanted_title_equal_to_the_artist_still_leaves_the_artist_in_the_file()
    {
        SlskdFolderVerdict v = Judge(@"Music\Unsorted", ["Moonward - Lantern Song.flac"],
            new SlskdSearchData("Moonward", "Glass Harbour", false, false, 1, null, TrackCount: 2, Tracks: ["Lantern Song", "Moonward"]));

        Assert.True(v.Matched);
        Assert.Contains("track titles 50%", v.Reasons);
    }

    [Fact]
    public void one_track_title_carries_when_its_file_names_the_artist()
    {
        SlskdFolderVerdict v = Judge(@"Music\Unsorted", ["Moonward - Lantern Song.flac"],
            new SlskdSearchData("Moonward", "Glass Harbour", false, false, 1, null, TrackCount: 1, Tracks: ["Lantern Song"]));

        Assert.True(v.Matched);
        Assert.Contains("track titles 100%", v.Reasons);
    }

    [Fact]
    public void one_track_title_carries_in_a_folder_naming_the_artist()
    {
        SlskdFolderVerdict v = Judge(@"Music\Moonward\Singles", ["01 Lantern Song.flac"],
            new SlskdSearchData("Moonward", "Glass Harbour", false, false, 1, null, TrackCount: 1, Tracks: ["Lantern Song"]));

        Assert.True(v.Matched);
        Assert.Contains("track titles 100%", v.Reasons);
    }

    [Fact]
    public void one_track_title_carries_a_search_without_an_artist()
    {
        SlskdFolderVerdict v = Judge(@"Music\Unsorted", ["01 Lantern Song.flac"],
            new SlskdSearchData(null, "Glass Harbour", false, false, 1, null, TrackCount: 1, Tracks: ["Lantern Song"]));

        Assert.True(v.Matched);
        Assert.Contains("track titles 100%", v.Reasons);
    }

    private static SlskdFolderVerdict JudgeLengths(string folder, (string Name, int? Seconds)[] files, SlskdSearchData search, SlskdSettings? settings = null)
    {
        List<SlskdFileData> data = [.. files.Select((f, i) => new SlskdFileData($@"{folder}\{f.Name}", null, 16, 30_000_000 + i, f.Seconds, ".flac", 44100, 0, false))];
        return Parser.JudgeFolder(SlskdTextProcessor.GroupByRelease(data).Single(), search, settings, search.TrackCount);
    }

    private static SlskdSearchData GlassHarbourSingle(params (string Title, int Ms)[] tracks) =>
        new("Moonward", "Glass Harbour", false, false, 1, null, TrackCount: tracks.Length, Tracks: [.. tracks.Select(t => t.Title)],
            AlbumType: "Single", TrackDurations: [.. tracks.Select(t => t.Ms)]);

    // Another artist's song of the same name: the folder names only the title, which the file title repeats.
    [Theory]
    [InlineData(289, false)]
    [InlineData(290, true)]
    [InlineData(296, true)]
    [InlineData(297, false)]
    public void a_title_that_only_repeats_the_album_needs_its_length_when_no_path_names_the_artist(int seconds, bool matched)
    {
        SlskdFolderVerdict v = JudgeLengths(@"shared\Labels\Tidewater - Glass Harbour", [("01 Tidewater - Glass Harbour (Extended Mix).flac", seconds)],
            GlassHarbourSingle(("Glass Harbour (extended mix)", 293_000)), new SlskdSettings { MatchReleaseTracks = true });

        Assert.Equal(matched, v.Matched);
        Assert.Contains(matched ? "lengths within 3s, artist named nowhere" : "artist named nowhere and titles only repeat the album's name: lengths not within 3s", v.Reasons);
    }

    [Fact]
    public void two_versions_of_the_album_title_do_not_stand_in_for_the_artist()
    {
        SlskdFolderVerdict v = JudgeLengths(@"Music\Hardcore Singles", [("Tidewater - Glass Harbour (extended mix).flac", 299), ("Tidewater - Glass Harbour (radio edit).flac", 259)],
            GlassHarbourSingle(("Glass Harbour (extended mix)", 293_000), ("Glass Harbour (radio edit)", 210_000)));

        Assert.False(v.Matched);
        Assert.Contains("artist named nowhere and titles only repeat the album's name: lengths not within 3s", v.Reasons);
    }

    // A collaboration filed under the other artist: the share names only the partner, and the length agrees.
    [Fact]
    public void a_collaboration_shared_under_the_other_artist_matches_by_length()
    {
        SlskdFolderVerdict v = JudgeLengths(@"music\Salt Road\Salt Road - Glass Harbour (2019)", [("01 - Glass Harbour.flac", 293)],
            GlassHarbourSingle(("Glass Harbour", 293_400)), new SlskdSettings { MatchReleaseTracks = true });

        Assert.True(v.Matched, string.Join("; ", v.Reasons));
    }

    [Theory]
    [InlineData(null, 293_000, "a file has no length")]
    [InlineData(293, 0, "a track's length is unknown")]
    public void a_missing_length_cannot_back_a_title_that_only_repeats_the_album(int? seconds, int releaseMs, string why)
    {
        SlskdFolderVerdict v = JudgeLengths(@"shared\Labels\Tidewater - Glass Harbour", [("01 Tidewater - Glass Harbour.flac", seconds)],
            GlassHarbourSingle(("Glass Harbour", releaseMs)));

        Assert.False(v.Matched);
        Assert.Contains("artist named nowhere and titles only repeat the album's name: " + why, v.Reasons);
    }

    // A release track without a title is in the lengths but not the titles: a title's place no longer finds its own length.
    [Fact]
    public void titles_and_lengths_that_do_not_line_up_give_no_length()
    {
        SlskdFolderVerdict v = JudgeLengths(@"shared\Labels\Tidewater - Glass Harbour", [("01 Tidewater - Glass Harbour.flac", 293)],
            GlassHarbourSingle(("Glass Harbour", 293_000)) with { TrackDurations = [100_000, 293_000] });

        Assert.False(v.Matched);
        Assert.Contains("artist named nowhere and titles only repeat the album's name: a track's length is unknown", v.Reasons);
    }

    // Each file is held to its own title's track: the extended mix's length doesn't vouch for a file titled as the plain version.
    [Theory]
    [InlineData(361, false)]
    [InlineData(181, true)]
    public void a_file_is_held_to_the_length_of_the_track_whose_title_it_holds(int seconds, bool matched)
    {
        SlskdFolderVerdict v = JudgeLengths(@"shared\Labels\Tidewater - Glass Harbour", [("01 Tidewater - Glass Harbour.flac", seconds)],
            GlassHarbourSingle(("Glass Harbour", 180_000), ("Glass Harbour (extended mix)", 360_000)));

        Assert.Equal(matched, v.Matched);
        Assert.Contains(matched ? "lengths within 3s, artist named nowhere" : "artist named nowhere and titles only repeat the album's name: lengths not within 3s", v.Reasons);
    }

    // The album's name holds the titles ("Glass Harbour" on "Glass Harbour EP"), so they still only repeat it.
    [Fact]
    public void titles_inside_a_longer_album_name_still_need_their_lengths()
    {
        SlskdFolderVerdict v = JudgeLengths(@"Music\Hardcore Singles", [("Tidewater - Glass Harbour.flac", 250), ("Tidewater - Glass Harbour (radio edit).flac", 199)],
            GlassHarbourSingle(("Glass Harbour", 293_000), ("Glass Harbour (radio edit)", 210_000)) with { Album = "Glass Harbour EP" });

        Assert.False(v.Matched);
        Assert.Contains("artist named nowhere and titles only repeat the album's name: lengths not within 3s", v.Reasons);
    }

    // An alias that is a word of the album's name ("Harbour") names nobody in a folder named after the album.
    [Fact]
    public void an_alias_inside_the_album_name_does_not_stand_in_for_the_artist()
    {
        SlskdFolderVerdict v = JudgeLengths(@"shared\Labels\Tidewater - Glass Harbour", [("01 Tidewater - Glass Harbour.flac", 250)],
            GlassHarbourSingle(("Glass Harbour", 293_000)) with { Aliases = ["Harbour"] });

        Assert.False(v.Matched);
        Assert.Contains("artist named nowhere and titles only repeat the album's name: lengths not within 3s", v.Reasons);
    }

    [Fact]
    public void every_file_must_report_its_length_when_the_titles_only_repeat_the_album()
    {
        SlskdFolderVerdict v = JudgeLengths(@"Music\Hardcore Singles", [("Tidewater - Glass Harbour (extended mix).flac", 293), ("Tidewater - Glass Harbour (radio edit).flac", null)],
            GlassHarbourSingle(("Glass Harbour (extended mix)", 293_000), ("Glass Harbour (radio edit)", 210_000)));

        Assert.False(v.Matched);
        Assert.Contains("artist named nowhere and titles only repeat the album's name: a file has no length", v.Reasons);
    }

    // The artist under another of its names is named: the share keeps today's match, with no length needed.
    [Theory]
    [InlineData(null, false)]
    [InlineData(new[] { "", "Salt Road" }, true)]
    public void a_folder_naming_an_alias_of_the_artist_needs_no_length(string[]? aliases, bool matched)
    {
        SlskdFolderVerdict v = JudgeLengths(@"Music\Salt Road\Salt Road - Glass Harbour", [("01 Glass Harbour.flac", null)],
            GlassHarbourSingle(("Glass Harbour", 293_000)) with { Aliases = aliases?.ToList() });

        Assert.Equal(matched, v.Matched);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(new[] { "Salt Road" }, true)]
    public void a_file_naming_an_alias_of_the_artist_beside_the_title_needs_no_length(string[]? aliases, bool matched)
    {
        SlskdFolderVerdict v = JudgeLengths(@"Music\Hardcore Singles", [("Salt Road - Glass Harbour (extended mix).flac", null), ("Salt Road - Glass Harbour (radio edit).flac", null)],
            GlassHarbourSingle(("Glass Harbour (extended mix)", 293_000), ("Glass Harbour (radio edit)", 210_000)) with { Aliases = aliases?.ToList() });

        Assert.Equal(matched, v.Matched);
    }

    // File names beside their titles name the artist as each share spells it: "X_Y" on Windows, its own words elsewhere.
    [Theory]
    [InlineData("X_Y", true)]
    [InlineData("X Y", true)]
    [InlineData("X_Z", false)]
    public void a_file_naming_an_artist_windows_cant_store_beside_the_title_needs_no_length(string named, bool matched)
    {
        SlskdFolderVerdict v = JudgeLengths(@"Music\Hardcore Singles", [($"{named} - Glass Harbour (extended mix).flac", null), ($"{named} - Glass Harbour (radio edit).flac", null)],
            GlassHarbourSingle(("Glass Harbour (extended mix)", 293_000), ("Glass Harbour (radio edit)", 210_000)) with { Artist = "X>Y" });

        Assert.Equal(matched, v.Matched);
    }

    // A Windows share stores an alias's "X>Y" as "X_Y", as it does the artist's.
    [Theory]
    [InlineData(null, false)]
    [InlineData(new[] { "X>Y" }, true)]
    public void a_folder_naming_an_alias_windows_cant_store_needs_no_length(string[]? aliases, bool matched)
    {
        SlskdFolderVerdict v = JudgeLengths(@"Music\X_Y\X_Y - Glass Harbour", [("01 Glass Harbour.flac", null)],
            GlassHarbourSingle(("Glass Harbour", 293_000)) with { Aliases = aliases?.ToList() });

        Assert.Equal(matched, v.Matched);
    }

    // A name made only of stop words is a whole part of the path; an article inside one ("A Glass Harbour"), an index folder ("A\\"),
    // "A-ha" and "Pt. A" name no "A".
    [Theory]
    [InlineData("The The", @"Music\The The\The The - Glass Harbour", true)]
    [InlineData("A", @"Music\A\A - Glass Harbour", true)]
    [InlineData("A", @"Music\Moonward\A Glass Harbour", false)]
    [InlineData("A", @"Music\A\Moonward - Glass Harbour", false)]
    [InlineData("A", @"Music\A-ha\A-ha - Glass Harbour", false)]
    [InlineData("A", @"Music\Moonward\Glass Harbour Pt. A", false)]
    [InlineData("The The", @"Music\Moonward\Moonward - Glass Harbour", false)]
    public void a_folder_naming_an_artist_made_of_stop_words_needs_no_length(string artist, string folder, bool matched)
    {
        SlskdFolderVerdict v = JudgeLengths(folder, [("01 Glass Harbour.flac", null)], GlassHarbourSingle(("Glass Harbour", 293_000)) with { Artist = artist });

        Assert.Equal(matched, v.Matched);
    }

    [Theory]
    [InlineData("The The", true)]
    [InlineData("A", true)]
    [InlineData("Moonward", false)]
    public void a_file_naming_an_artist_made_of_stop_words_beside_the_title_needs_no_length(string named, bool matched)
    {
        SlskdFolderVerdict v = JudgeLengths(@"Music\Hardcore Singles", [($"{named} - Glass Harbour (extended mix).flac", null), ($"{named} - Glass Harbour (radio edit).flac", null)],
            GlassHarbourSingle(("Glass Harbour (extended mix)", 293_000), ("Glass Harbour (radio edit)", 210_000)) with { Artist = "The The" });
        SlskdFolderVerdict a = JudgeLengths(@"Music\Hardcore Singles", [($"{named} - Glass Harbour (extended mix).flac", null), ($"{named} - Glass Harbour (radio edit).flac", null)],
            GlassHarbourSingle(("Glass Harbour (extended mix)", 293_000), ("Glass Harbour (radio edit)", 210_000)) with { Artist = "A" });

        Assert.Equal(matched && named == "The The", v.Matched);
        Assert.Equal(matched && named == "A", a.Matched);
    }

    // A title made of the artist's stop words (a single "The The") is the title in a file name; the artist is a second such piece.
    [Theory]
    [InlineData("Moonward", false)]
    [InlineData("The The", true)]
    public void a_title_holding_an_artist_made_of_stop_words_is_not_the_artist(string named, bool matched)
    {
        SlskdFolderVerdict v = JudgeLengths(@"Music\Hardcore Singles", [($"{named} - The The.flac", null)],
            new SlskdSearchData("The The", "The The", false, false, 1, null, TrackCount: 1, Tracks: ["The The"], AlbumType: "Single", TrackDurations: [293_000]));

        Assert.Equal(matched, v.Matched);
        if (!matched)
            Assert.Contains("one track title, neither artist nor album named", v.Reasons);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(new[] { "The The" }, true)]
    public void a_folder_naming_an_alias_made_of_stop_words_needs_no_length(string[]? aliases, bool matched)
    {
        SlskdFolderVerdict v = JudgeLengths(@"Music\The The\The The - Glass Harbour", [("01 Glass Harbour.flac", null)],
            GlassHarbourSingle(("Glass Harbour", 293_000)) with { Aliases = aliases?.ToList() });

        Assert.Equal(matched, v.Matched);
    }

    // A single titled like the alias ("The The") holds that piece as its title: the alias is a second one.
    [Theory]
    [InlineData("01 - The The.flac", false)]
    [InlineData("01 - The The - The The.flac", true)]
    public void a_title_holding_an_alias_made_of_stop_words_is_not_the_alias(string file, bool matched)
    {
        SlskdFolderVerdict v = JudgeLengths(@"Music\Hardcore Singles", [(file, null)],
            new SlskdSearchData("Moonward", "The The", false, false, 1, null, TrackCount: 1, Tracks: ["The The"], AlbumType: "Single",
                TrackDurations: [293_000], Aliases: ["The The"]));

        Assert.Equal(matched, v.Matched);
        if (!matched)
            Assert.Contains("one track title, neither artist nor album named", v.Reasons);
    }

    // A folder naming the artist under an alias takes one title, as one naming the artist does.
    [Theory]
    [InlineData(null, false)]
    [InlineData(new[] { "Salt Road" }, true)]
    public void one_title_in_a_folder_naming_an_alias_matches(string[]? aliases, bool matched)
    {
        SlskdFolderVerdict v = JudgeLengths(@"Music\Salt Road\Singles", [("01 Glass Harbour.flac", null)],
            GlassHarbourSingle(("Glass Harbour", 293_000)) with { Aliases = aliases?.ToList() });

        Assert.Equal(matched, v.Matched);
        if (!matched)
            Assert.Contains("one track title, neither artist nor album named", v.Reasons);
    }

    // The album's title repeated back to back in a path is all taken out: "Harbour" left behind would pass for the alias.
    [Fact]
    public void an_album_title_repeated_in_the_path_is_all_taken_out_before_aliases()
    {
        SlskdFolderVerdict v = JudgeLengths(@"Music\Glass Harbour\Glass Harbour", [("01 Glass Harbour.flac", 250)],
            GlassHarbourSingle(("Glass Harbour", 293_000)) with { Aliases = ["Harbour"] });

        Assert.False(v.Matched);
        Assert.Contains("artist named nowhere and titles only repeat the album's name: lengths not within 3s", v.Reasons);
    }

    // An alias names the artist as whole words only: "Water" inside another artist's "Tidewater" names nobody.
    [Fact]
    public void an_alias_inside_another_artists_name_does_not_stand_in_for_the_artist()
    {
        SlskdFolderVerdict v = JudgeLengths(@"shared\Labels\Tidewater - Glass Harbour", [("01 Tidewater - Glass Harbour.flac", 250)],
            GlassHarbourSingle(("Glass Harbour", 293_000)) with { Aliases = ["Water"] });

        Assert.False(v.Matched);
        Assert.Contains("artist named nowhere and titles only repeat the album's name: lengths not within 3s", v.Reasons);
    }

    // An alias of marks only normalizes to nothing, which a file name that is just the title would hold.
    [Fact]
    public void an_alias_of_marks_only_names_nobody()
    {
        SlskdFolderVerdict v = JudgeLengths(@"shared\Labels\Tidewater - Glass Harbour", [("01 Glass Harbour.flac", 250)],
            GlassHarbourSingle(("Glass Harbour", 293_000)) with { Aliases = ["****"] });

        Assert.False(v.Matched);
        Assert.Contains("artist named nowhere and titles only repeat the album's name: lengths not within 3s", v.Reasons);
    }

    [Fact]
    public void an_alias_differing_only_in_case_and_accents_still_names_the_artist()
    {
        SlskdFolderVerdict v = JudgeLengths(@"Music\salt road\Salt Road - Glass Harbour", [("01 Glass Harbour.flac", null)],
            GlassHarbourSingle(("Glass Harbour", 293_000)) with { Aliases = ["SALT RÖAD"] });

        Assert.True(v.Matched, string.Join("; ", v.Reasons));
    }

    // The limit holds against the track's measured length: 3.5 s off is refused, 2.5 s off passes.
    [Theory]
    [InlineData(293_500, 297, false)]
    [InlineData(292_500, 289, false)]
    [InlineData(293_500, 296, true)]
    public void the_three_second_limit_is_checked_against_the_measured_track_length(int trackMs, int fileSeconds, bool matched)
    {
        SlskdFolderVerdict v = JudgeLengths(@"shared\Labels\Tidewater - Glass Harbour", [("01 Tidewater - Glass Harbour.flac", fileSeconds)],
            GlassHarbourSingle(("Glass Harbour", trackMs)));

        Assert.Equal(matched, v.Matched);
    }

    // File names naming the artist beside the title need no length, however far off.
    [Fact]
    public void file_names_naming_the_artist_skip_the_length_check()
    {
        SlskdFolderVerdict v = JudgeLengths(@"Music\Hardcore Singles", [("Moonward - Glass Harbour (extended mix).flac", 100), ("Moonward - Glass Harbour (radio edit).flac", 100)],
            GlassHarbourSingle(("Glass Harbour (extended mix)", 293_000), ("Glass Harbour (radio edit)", 210_000)));

        Assert.True(v.Matched, string.Join("; ", v.Reasons));
        Assert.DoesNotContain(v.Reasons, r => r.Contains("artist named nowhere"));
    }

    // A search queued before this change carries no aliases: it reads as none.
    [Fact]
    public void search_data_without_aliases_reads_as_none() =>
        Assert.Null(SlskdSearchData.FromJson("""{"artist":"Moonward","album":"Glass Harbour","interactive":false,"expandDirectory":false,"minimumFiles":1}""").Aliases);

    // A word of a track's title is the title, not an alias: "Lantern" in "Lantern Song" names no one, in a file name or a folder.
    [Theory]
    [InlineData(@"Music\Unsorted\Other", "01 Other - Lantern Song.flac", false)]
    [InlineData(@"Music\Unsorted\Lantern Song", "01 Lantern Song.flac", false)]
    [InlineData(@"Music\Unsorted\Other", "01 Salt Road - Lantern Song.flac", true)]
    [InlineData(@"Music\Salt Road\Lantern Song", "01 Lantern Song.flac", true)]
    public void a_title_word_is_not_an_alias_named_in_a_name(string folder, string file, bool matched)
    {
        SlskdFolderVerdict v = JudgeLengths(folder, [(file, 200)],
            GlassHarbourSingle(("Lantern Song", 200_000)) with { Aliases = ["Lantern", "Salt Road"] });

        Assert.Equal(matched, v.Matched);
        if (!matched)
            Assert.Contains("one track title, neither artist nor album named", v.Reasons);
    }

    // Another track's title is a title too, even with no file of its own: "Salt Road" the track names no one.
    [Fact]
    public void an_alias_that_is_another_tracks_title_does_not_name_the_artist()
    {
        SlskdFolderVerdict v = JudgeLengths(@"Music\Unsorted\Salt Road - Glass Harbour", [("01 Glass Harbour.flac", null)],
            GlassHarbourSingle(("Glass Harbour", 293_000), ("Salt Road", 200_000)) with { Aliases = ["Salt Road"] });

        Assert.False(v.Matched);
        Assert.Contains("artist named nowhere and titles only repeat the album's name: a file has no length", v.Reasons);
    }

    // The album's title inside the track's ("Glass Harbour" in "Glass Harbour Lights") still takes out every word of both.
    [Fact]
    public void a_track_title_holding_the_album_title_leaves_no_title_word_for_aliases()
    {
        SlskdFolderVerdict v = JudgeLengths(@"Music\Unsorted\Other", [("01 Other - Glass Harbour Lights.flac", 200)],
            GlassHarbourSingle(("Glass Harbour Lights", 200_000)) with { Aliases = ["Lights"] });

        Assert.False(v.Matched);
        Assert.Contains("one track title, neither artist nor album named", v.Reasons);
    }

    // A remix credit in the album's brackets names the artist under its alias: the length isn't needed.
    [Fact]
    public void an_alias_credited_in_the_album_brackets_names_the_artist()
    {
        SlskdFolderVerdict v = JudgeLengths(@"Music\Glass Harbour - Salt Road Bootleg (2014)", [("01-01 - Glass Harbour - Salt Road Bootleg.mp3", null)],
            GlassHarbourSingle(("Glass Harbour (Salt Road bootleg)", 293_000)) with { Album = "Glass Harbour (Salt Road bootleg)", Aliases = ["Salt Road"] });

        Assert.True(v.Matched, string.Join("; ", v.Reasons));
    }

    // The aliases reach the parser through the search request's JSON, without the blank and short ones searches skip too.
    [Fact]
    public void the_artists_aliases_survive_the_search_request()
    {
        SearchContext context = new("Moonward", "Glass Harbour", "2020", false, 1, ["", "MW", "Salt Road"], ["Glass Harbour"], new SlskdSettings(), []);
        string json = JsonSerializer.Serialize(SearchQuery.FromContext(context).ToSearchData(1, null));

        Assert.Equal(["Salt Road"], SlskdSearchData.FromJson(json).Aliases);
    }

    // The tighter length is for an artist named nowhere; a folder naming the artist keeps Match Release Tracks' 8 s.
    [Fact]
    public void a_folder_naming_the_artist_keeps_the_eight_second_tolerance()
    {
        SlskdFolderVerdict v = JudgeLengths(@"Music\Moonward\Glass Harbour", [("01 Glass Harbour (Extended Mix).flac", 287)],
            GlassHarbourSingle(("Glass Harbour (extended mix)", 293_000)), new SlskdSettings { MatchReleaseTracks = true });

        Assert.True(v.Matched, string.Join("; ", v.Reasons));
    }

    // A title other than the album's is evidence of its own, as before: no length needed.
    [Fact]
    public void a_title_other_than_the_album_carries_in_a_folder_naming_the_album()
    {
        SlskdFolderVerdict v = JudgeLengths(@"Music\Salt Road\Glass Harbour", [("01 Lantern Song.flac", null)],
            new SlskdSearchData("Moonward", "Glass Harbour", false, false, 1, null, TrackCount: 1, Tracks: ["Lantern Song"], TrackDurations: [200_000]));

        Assert.True(v.Matched, string.Join("; ", v.Reasons));
        Assert.Contains("track titles 100%", v.Reasons);
    }

    [Fact]
    public void a_different_remix_is_rejected_with_its_reason()
    {
        SlskdFolderVerdict v = Judge(@"Music\Moonward\Lantern Song (Harbour Remix)", ["01 Lantern Song (Harbour Remix).flac"],
            new SlskdSearchData("Moonward", "Lantern Song", false, false, 1, null));

        Assert.False(v.Matched);
        Assert.Contains("remix or version qualifier differs", v.Reasons);
    }

    [Fact]
    public void the_artist_folder_names_no_version_but_another_parent_folder_does()
    {
        SlskdSearchData search = new("Moonward Live", "Glass Harbour", false, false, 1, null);
        SlskdFolderVerdict own = Judge(@"Music\Moonward Live\Glass Harbour", ["01 Lantern Song.flac", "02 Tidewater.flac"], search);
        SlskdFolderVerdict other = Judge(@"Music\Live\Glass Harbour", ["01 Lantern Song.flac", "02 Tidewater.flac"], search);

        Assert.True(own.Matched, string.Join("; ", own.Reasons));
        Assert.Contains("remix or version qualifier differs", other.Reasons);
    }

    [Fact]
    public void the_artist_folder_a_windows_share_stores_names_no_version()
    {
        SlskdFolderVerdict own = Judge(@"Music\X_Y Live\Glass Harbour", ["01 Lantern Song.flac", "02 Tidewater.flac"],
            new SlskdSearchData("X>Y Live", "Glass Harbour", false, false, 1, null));

        Assert.True(own.Matched, string.Join("; ", own.Reasons));
    }

    [Fact]
    public void a_single_absent_from_the_folder_is_rejected_with_its_reason()
    {
        SlskdFolderVerdict v = Judge(@"Music\Moonward\Glass Harbour", ["01 Tidewater.flac", "02 Salt Road.flac"],
            new SlskdSearchData("Moonward", "Glass Harbour", false, false, 1, null, TrackCount: 1, Tracks: ["Lantern Song"], AlbumType: "Single"), expected: 1);

        Assert.False(v.Matched);
        Assert.Contains("holds none of the wanted tracks", v.Reasons);
    }

    [Fact]
    public void a_single_taken_from_a_bigger_folder_says_how_many_files()
    {
        SlskdFolderVerdict v = Judge(@"Music\Moonward\Glass Harbour", ["01 Tidewater.flac", "02 Lantern Song.flac", "03 Salt Road.flac"],
            new SlskdSearchData("Moonward", "Lantern Song", false, false, 1, null, TrackCount: 1, Tracks: ["Lantern Song"], AlbumType: "Single"), expected: 1);

        Assert.Contains("took 1 of 3 audio files", v.Reasons);
        Assert.Single(v.FilesToDownload);
    }

    [Fact]
    public void a_partial_source_under_whole_albums_only_is_rejected_with_its_reason()
    {
        SlskdFolderVerdict v = Judge(@"Music\Moonward\Glass Harbour", ["01 Lantern Song.flac"],
            new SlskdSearchData("Moonward", "Glass Harbour", false, false, 1, null, TrackCount: 2, Tracks: ["Lantern Song", "Tidewater"], AlbumType: "EP"),
            new SlskdSettings().WithWholeAlbumsOnly(true), expected: 2);

        Assert.False(v.Matched);
        Assert.Contains("holds 1 of 2 matchable tracks and Whole Albums Only is on", v.Reasons);
    }

    [Fact]
    public void match_release_tracks_names_the_mismatch()
    {
        SlskdFolderVerdict v = Judge(@"Music\Moonward\Glass Harbour", ["01 Lantern Song.flac", "02 Tidewater.flac", "03 Bonus.flac"],
            new SlskdSearchData("Moonward", "Glass Harbour", false, false, 1, null, TrackCount: 2, Tracks: ["Lantern Song", "Tidewater"], AlbumType: "Album"),
            new SlskdSettings { MatchReleaseTracks = true }, expected: 2);

        Assert.False(v.Matched);
        Assert.Contains("Match Release Tracks: 3 audio file(s) for 2 track(s)", v.Reasons);
    }
}
