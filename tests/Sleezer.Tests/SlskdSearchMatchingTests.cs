using NLog;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Plugin.Sleezer.Core.Model;
using NzbDrone.Plugin.Sleezer.Core.Utilities;
using NzbDrone.Plugin.Sleezer.Download.Clients.Soulseek.Models;
using NzbDrone.Plugin.Sleezer.Indexers.Soulseek;
using NzbDrone.Plugin.Sleezer.Indexers.Soulseek.Search.Transformers;
using Xunit;

namespace Sleezer.Tests;

// Covers the slskd search/matching fixes from the 2026-07 audit: query
// normalization that used to fuse words ("G‐Eazy" → "GEazy" → zero results),
// disc-subfolder grouping, folder-name parsing splits, and multi-disc
// download-item path handling.
public class QueryNormalizerTests
{
    [Theory]
    [InlineData("G‐Eazy", "G-Eazy")]                    // U+2010 HYPHEN (MusicBrainz) → ASCII, not deleted
    [InlineData("Sigur Rós", "Sigur Ros")]
    [InlineData("Ágætis byrjun", "Agaetis byrjun")] // ligature æ folds to ae
    [InlineData("Don't", "Don't")]                            // kept for matching; ForPeers splits it for the search
    [InlineData("C’est la vie", "C'est la vie")]
    [InlineData("Superstylin’", "Superstylin'")]
    [InlineData("AC/DC", "AC DC")]
    [InlineData("Weezer+Blue Album", "Weezer Blue Album")]
    [InlineData("Him & I", "Him & I")]
    public void NormalizeText_produces_peer_matchable_terms(string input, string expected)
    {
        Assert.Equal(expected, QueryNormalizer.NormalizeText(input));
    }

    [Theory]
    [InlineData("B'z")]
    [InlineData("C’est la vie")]
    [InlineData("Don't Stop")]
    public void NormalizeText_keeps_the_name_a_folder_is_compared_with(string name)
    {
        Assert.Equal(ComparableText.Of(name), ComparableText.Of(QueryNormalizer.NormalizeText(name)));
    }

    [Theory]
    [InlineData("C'est la vie Artist", "C est la vie Artist")]
    [InlineData("Don’t Stop", "Don t Stop")]
    [InlineData("Superstylin' Artist", "Superstylin Artist")]
    public void ForPeers_splits_words_at_apostrophes(string searchText, string expected)
    {
        Assert.Equal(expected, QueryNormalizer.ForPeers(searchText));
    }
}

public class QueryBuilderTests
{
    [Fact]
    public void ConvertRomanNumeral_does_not_convert_the_pronoun_I()
    {
        Assert.Null(QueryBuilder.ConvertRomanNumeral("Him & I"));
    }

    [Fact]
    public void ConvertRomanNumeral_still_converts_real_numerals()
    {
        Assert.Equal("Led Zeppelin 4", QueryBuilder.ConvertRomanNumeral("Led Zeppelin IV"));
    }

    [Theory]
    [InlineData("Superstylin (remixes)", "Superstylin")]
    [InlineData("OK Computer (Deluxe Edition)", "OK Computer")]
    [InlineData("Canda! {The Darkside Returns}", "Canda!")]   // curly-braced metadata strips too
    [InlineData("Lateralus", null)]                           // nothing to strip
    public void StripEditionSuffixes_removes_bracketed_tails(string input, string? expected)
    {
        Assert.Equal(expected, QueryBuilder.StripEditionSuffixes(input));
    }

    // Live 2026-07-31: length-ranked selection kept the remixer credit and lost
    // the title — "Wait So Long (Agents of Time remix)" searched as
    // "Wait Agents remix", a guaranteed zero on Soulseek.
    [Theory]
    [InlineData("Wait So Long (Agents of Time remix)", "Wait Long")]         // title words only, credit dropped
    [InlineData("Wait So Long {Agents of Time remix}", "Wait Long")]         // curly-braced credit dropped too
    [InlineData("Happiness Is So Sad (extended mix)", "Happiness Sad")]      // variant words never selected
    [InlineData("Finally (extended mix)", null)]                             // too little left → skip the tier
    [InlineData("Everything Everything Everything (remixes)", null)]         // equals the stripped base EditionStripped already searches
    [InlineData("A State of Trance Year Mix", "State Trance")]               // no brackets: prior selection shape kept
    [InlineData("Ultimate Collection Deluxe!", "Ultimate Collection")]       // variant word filtered despite attached punctuation
    public void BuildPartial_selects_title_words_not_remix_credit(string input, string? expected)
    {
        Assert.Equal(expected, QueryBuilder.BuildPartial(input));
    }
}

public class SlskdTextProcessorTests
{
    [Theory]
    [InlineData(@"@@x\Artist\Album\CD1\01.flac", @"@@x\Artist\Album")]
    [InlineData(@"@@x\Artist\Album\Disc 2\01.flac", @"@@x\Artist\Album")]
    [InlineData(@"@@x\Artist\Album\01.flac", @"@@x\Artist\Album")]
    [InlineData(@"@@x\Artist\CD Collection\01.flac", @"@@x\Artist\CD Collection")] // not a disc leaf
    [InlineData(@"@@x\Artist\Album (CD1)\01.flac", @"@@x\Artist\Album (CD1)")]     // the download side folds bare leaves only
    [InlineData("@@x\\Artist\\Album\\CD\u0661\\01.flac", @"@@x\Artist\Album")]       // Arabic-Indic digit
    public void GetMergedDirectoryKey_folds_disc_subfolders(string filename, string expected)
    {
        Assert.Equal(expected, SlskdTextProcessor.GetMergedDirectoryKey(filename));
    }

    private static SlskdFileData File(string filename) => new(filename, null, 16, 30_000_000, 300, Path.GetExtension(filename), 44100, 0, false);

    // One audio file per directory; the group key each directory's file lands under.
    private static string[] Keys(params string[] directories)
    {
        List<SlskdFileData> files = [.. directories.Select(d => File(d.Length == 0 ? "01.flac" : $@"{d}\01.flac"))];
        Dictionary<SlskdFileData, string> keys = SlskdTextProcessor.GroupByRelease(files).SelectMany(g => g.Select(f => (f, g.Key))).ToDictionary(x => x.f, x => x.Key);
        return [.. files.Select(f => keys[f])];
    }

    [Theory]
    [InlineData(@"@@x\Artist\Album\CD1", @"@@x\Artist\Album")]
    [InlineData(@"@@x\Artist\Album\Disc 2", @"@@x\Artist\Album")]
    [InlineData(@"@@x\Artist\Album", @"@@x\Artist\Album")]
    [InlineData(@"@@x\Artist\CD Collection", @"@@x\Artist\CD Collection")] // not a disc leaf
    [InlineData(@"@@x\Artist\Album (CD1)", @"@@x\Artist\Album (CD1)")]
    [InlineData(@"@@x\complete\CD1 - Mixed by One", @"@@x\complete\CD1 - Mixed by One")]
    [InlineData(@"@@x", @"@@x")]
    [InlineData("", "")]
    public void A_folder_alone_folds_only_a_bare_disc_leaf(string directory, string expected)
    {
        Assert.Equal([expected], Keys(directory));
    }

    [Theory]
    [InlineData("Album (CD1)", "Album (CD2)", "Album")]
    [InlineData("Album [Disc 1]", "Album {disc 2}", "Album")]
    [InlineData("Greatest Hits CD1", "Greatest Hits CD2", "Greatest Hits")]
    [InlineData("Album - disc1", "Album - disc2", "Album")]
    [InlineData("Album – CD1", "Album – CD2", "Album")]
    [InlineData("Artist-1997-Album.Name.CD1", "Artist-1997-Album.Name.CD2", "Artist-1997-Album.Name")]
    [InlineData("Album Name! Disc 1", "Album Name! Disc 2", "Album Name!")]
    [InlineData("Live At Somewhere - CD1 (Live)", "Live At Somewhere - CD2 (Live)", "Live At Somewhere (Live)")]
    [InlineData("Album (CD 1 of 2)", "Album (CD 2 of 2)", "Album")]
    [InlineData("Label - Album [Disc 1] 2011 [MP3 @ 320](x)", "Label - Album [Disc 2] 2011 [MP3 @ 320](x)", "Label - Album 2011 [MP3 @ 320](x)")]
    [InlineData("Album (cd1)", "ALBUM (CD2)", "Album")]
    public void Sibling_disc_folders_of_one_album_share_its_name_as_their_key(string disc1, string disc2, string album)
    {
        Assert.Equal([$@"@@x\Artist\{album}", $@"@@x\Artist\{album}"], Keys($@"@@x\Artist\{disc1}", $@"@@x\Artist\{disc2}"));
    }

    [Theory]
    [InlineData("CD1 - Mixed by One", "CD2 - Mixed by Two")]
    [InlineData("(Disc 1) First Title", "(Disc 2) Second Title")]
    [InlineData("CD1-First Title", "Disc 2 - Second Title")]
    public void Named_disc_folders_share_their_album_folder_as_their_key(string disc1, string disc2)
    {
        Assert.Equal([@"@@x\Album (2CD)", @"@@x\Album (2CD)"], Keys($@"@@x\Album (2CD)\{disc1}", $@"@@x\Album (2CD)\{disc2}"));
    }

    [Fact]
    public void Three_disc_folders_with_forward_slashes_share_one_key()
    {
        Assert.Equal(["music/Artist/Album", "music/Artist/Album", "music/Artist/Album"],
            Keys("music/Artist/Album (CD1)", "music/Artist/Album (CD2)", "music/Artist/Album (CD3)"));
    }

    [Theory]
    [InlineData("Album [Label CD 11 AX] CD", "Album [Label CD 12 AX] CD")] // catalogue numbers
    [InlineData("Album [Label CD 11] 3CD", "Album [Label CD 12] 3CD")]
    [InlineData("Album (incl. CD3)", "Album (incl. CD4)")]
    [InlineData("ABCD 2", "ABCD 3")]                                       // no separator before "CD"
    [InlineData("Album (CD1)", "Album [CD1]")]                             // the same disc twice
    [InlineData("First Album (CD1)", "Second Album (CD2)")]
    [InlineData("Album box cd1 First Title", "Album box cd2 Second Title")] // a bare marker mid-name is not read
    public void Folders_that_are_not_discs_of_one_album_keep_their_own_keys(string first, string second)
    {
        string[] directories = [$@"@@x\Artist\{first}", $@"@@x\Artist\{second}"];
        Assert.Equal(directories, Keys(directories));
    }

    [Fact]
    public void Disc_folders_under_different_parents_keep_their_own_keys()
    {
        string[] directories = [@"@@x\One\Album (CD1)", @"@@x\Two\Album (CD2)"];
        Assert.Equal(directories, Keys(directories));
    }

    [Fact]
    public void A_plain_edition_beside_two_disc_folders_stays_apart_from_them()
    {
        string[] directories = [@"@@x\Artist\Album", @"@@x\Artist\Album (CD1)", @"@@x\Artist\Album (CD2)"];
        Assert.Equal(directories, Keys(directories));
    }

    [Theory]
    [InlineData(@"@@x\Album")]
    [InlineData(@"@@x\Artist\Album (CD1)")] // a disc folder itself
    public void Named_discs_beside_audio_in_their_album_folder_keep_their_own_keys(string album)
    {
        string[] directories = [album, album + @"\CD1 - One", album + @"\CD2 - Two"];
        Assert.Equal(directories, Keys(directories));
    }

    [Fact]
    public void Artwork_in_the_album_folder_does_not_keep_named_discs_apart()
    {
        List<SlskdFileData> files = [File(@"@@x\Album (2CD)\cover.jpg"), File(@"@@x\Album (2CD)\CD1 - One\01.flac"), File(@"@@x\Album (2CD)\CD2 - Two\01.flac")];

        IGrouping<string, SlskdFileData> release = Assert.Single(SlskdTextProcessor.GroupByRelease(files));

        Assert.Equal(@"@@x\Album (2CD)", release.Key);
        Assert.Equal(3, release.Count());
    }

    [Fact]
    public void A_bare_disc_and_a_named_disc_share_their_album_folder()
    {
        Assert.Equal([@"@@x\Album", @"@@x\Album"], Keys(@"@@x\Album\CD1", @"@@x\Album\CD2 - Bonus Tracks"));
    }

    [Theory]
    [InlineData(@"@@x\Covermounts\CD 12 - Summer", @"@@x\Covermounts\CD 13 - Winter")] // two releases, not discs 1 and 2
    [InlineData(@"@@x\Artist\Album (CD2)", @"@@x\Artist\Album (CD3)")]                 // no disc 1
    [InlineData(@"@@x\Artist\- (CD1)", @"@@x\Artist\- (CD2)")]                         // no album name left
    public void Discs_that_do_not_run_from_1_or_name_no_album_keep_their_own_keys(string first, string second)
    {
        Assert.Equal([first, second], Keys(first, second));
    }

    [Theory]
    [InlineData(@"@@x\Artist\Album (CD1 of 3)", @"@@x\Artist\Album (CD2 of 3)")] // disc 3 of 3 missing
    [InlineData(@"@@x\Artist\Album\CD1 of 3", @"@@x\Artist\Album\CD2 of 3")]
    [InlineData(@"@@x\Artist\Album\CD1 of 3 - Saturday", @"@@x\Artist\Album\CD2 of 3 - Sunday")]
    [InlineData(@"@@x\Glass Harbour\CD1 - Instrumentals", @"@@x\Glass Harbour\CD2 - Instrumentals")] // the qualifier stays in each key
    [InlineData(@"@@x\Glass Harbour\CD1 - Live in Paris", @"@@x\Glass Harbour\CD2 - Live in Paris")]
    [InlineData(@"@@x\Glass Harbour\CD1 - Instrumentals - Saturday", @"@@x\Glass Harbour\CD2 - Instrumentals - Sunday")]
    public void Discs_short_of_their_declared_total_or_named_as_a_variant_keep_their_own_keys(string first, string second)
    {
        Assert.Equal([first, second], Keys(first, second));
    }

    [Theory]
    [InlineData(@"@@x\Artist\Album\CD1 of 2 - Saturday", @"@@x\Artist\Album\CD2 of 2 - Sunday")]
    [InlineData(@"@@x\Artist\Album\CD1 of 2", @"@@x\Artist\Album\CD2 of 2")]
    [InlineData(@"@@x\Artist\Album\(Disc 1)", @"@@x\Artist\Album\(Disc 2)")]
    public void Discs_that_open_with_their_marker_named_or_not_share_their_album_folder(string first, string second)
    {
        Assert.Equal([@"@@x\Artist\Album", @"@@x\Artist\Album"], Keys(first, second));
    }

    [Fact]
    public void Discs_numbered_in_Arabic_Indic_digits_share_one_key()
    {
        Assert.Equal([@"@@x\Artist\Album", @"@@x\Artist\Album"], Keys("@@x\\Artist\\Album (CD\u0661)", "@@x\\Artist\\Album (CD\u0662)"));
    }

    [Fact]
    public void An_artwork_only_folder_marked_as_a_disc_does_not_keep_audio_discs_apart()
    {
        List<SlskdFileData> files = [File(@"@@x\Artist\Album (CD1)\01.flac"), File(@"@@x\Artist\Album (CD2)\01.flac"), File(@"@@x\Artist\Album [CD1]\cover.jpg")];

        Dictionary<string, string> keys = SlskdTextProcessor.GroupByRelease(files).SelectMany(g => g.Select(f => (f.Filename!, g.Key))).ToDictionary(x => x.Item1, x => x.Key);

        Assert.Equal(@"@@x\Artist\Album", keys[@"@@x\Artist\Album (CD1)\01.flac"]);
        Assert.Equal(@"@@x\Artist\Album", keys[@"@@x\Artist\Album (CD2)\01.flac"]);
    }

    [Fact]
    public void GetDirectoryFromFilename_handles_posix_separators()
    {
        Assert.Equal("music/Artist/Album", SlskdTextProcessor.GetDirectoryFromFilename("music/Artist/Album/01.flac"));
    }
}

public class SlskdItemsParserTests
{
    private static readonly SlskdItemsParser Parser = new(LogManager.GetCurrentClassLogger());

    [Fact]
    public void NormalizeString_treats_backslash_as_separator()
    {
        string normalized = SlskdItemsParser.NormalizeString(@"@@va15b\Music\Taylor Swift\1989 (2014) [FLAC]");
        Assert.Contains("taylor swift 1989", normalized);
    }

    [Fact]
    public void NormalizeString_never_returns_empty_for_stopword_names()
    {
        Assert.Equal("the the", SlskdItemsParser.NormalizeString("The The"));
    }

    [Fact]
    public void ParseFolderName_keeps_hyphenated_artist_names_intact()
    {
        SlskdFolderData data = Parser.ParseFolderName(@"@@u\Jay-Z - The Blueprint (2001)");
        Assert.Equal("Jay-Z", data.Artist);
        Assert.Equal("The Blueprint", data.Album);
        Assert.Equal("2001", data.Year);
    }

    [Fact]
    public void ParseFolderName_parses_year_led_discography_folders()
    {
        SlskdFolderData data = Parser.ParseFolderName(@"@@u\Nirvana\1993 - In Utero");
        Assert.Equal("Nirvana", data.Artist);
        Assert.Equal("In Utero", data.Album);
        Assert.Equal("1993", data.Year);
    }

    [Fact]
    public void ParseFolderName_parses_year_artist_album_folders()
    {
        SlskdFolderData data = Parser.ParseFolderName(@"@@u\1969 - The Stooges - The Stooges");
        Assert.Equal("The Stooges", data.Artist);
        Assert.Equal("The Stooges", data.Album);
        Assert.Equal("1969", data.Year);
    }

    [Fact]
    public void ParseFolderName_rejects_share_roots_as_artist()
    {
        SlskdFolderData data = Parser.ParseFolderName(@"@@abc123\Nevermind (1991)");
        Assert.NotEqual("@@abc123", data.Artist);
    }
}

public class SlskdDownloadItemMultiDiscTests
{
    private static SlskdDownloadItem NewItem(params string[] filenames)
    {
        string source = "[" + string.Join(",", filenames.Select(f =>
            $"{{\"Filename\":{System.Text.Json.JsonSerializer.Serialize(f)},\"Size\":1000}}")) + "]";
        return new SlskdDownloadItem(new ReleaseInfo { Source = source, Title = "t", DownloadUrl = "u" });
    }

    [Fact]
    public void Single_directory_items_are_not_multi_directory()
    {
        SlskdDownloadItem item = NewItem(@"@@x\Artist\Album\01.flac", @"@@x\Artist\Album\02.flac");
        Assert.False(item.IsMultiDirectory);
    }

    [Fact]
    public void Disc_subfolders_make_a_multi_directory_item_with_album_output_folder()
    {
        SlskdDownloadItem item = NewItem(@"@@x\Artist\Album\CD1\01.flac", @"@@x\Artist\Album\CD2\01.flac");
        Assert.True(item.IsMultiDirectory);
        Assert.Equal("Album", item.LocalAlbumFolderName());
        Assert.Equal(new HashSet<string> { "CD1", "CD2" }, new HashSet<string>(item.RemoteDirectoryLeaves()));
    }

    [Fact]
    public void Ownership_lookup_matches_enqueued_files()
    {
        SlskdDownloadItem item = NewItem(@"@@x\Artist\Album\CD1\01.flac", @"@@x\Artist\Album\CD2\01.flac");
        Assert.True(item.OwnsFile(@"@@x\Artist\Album\CD2\01.flac"));
        Assert.False(item.OwnsFile(@"@@x\Artist\Other\01.flac"));
    }
}

// Live 2026-07-28: two Alix Perez singles from different peers both landed in
// downloads/_Unknown Album (slskd keys the local folder by the PEER'S directory
// name); the first import's cleanup deleted the second's un-imported file.
// Release-derived destinations make the local folder peer-independent.
public class SlskdDestinationFolderTests
{
    private static SlskdDownloadItem NewItem(params string[] filenames)
    {
        string source = "[" + string.Join(",", filenames.Select(f =>
            $"{{\"Filename\":{System.Text.Json.JsonSerializer.Serialize(f)},\"Size\":1000}}")) + "]";
        return new SlskdDownloadItem(new ReleaseInfo { Source = source, Title = "t", DownloadUrl = "u" });
    }

    private static NzbDrone.Core.Music.Album Album(string artist, string title) => new()
    {
        Title = title,
        Artist = new NzbDrone.Core.Music.Artist { Name = artist }
    };

    [Fact]
    public void Release_metadata_names_the_destination()
    {
        SlskdDownloadItem item = NewItem(@"@@x\shared\_Untagged\Alix Perez_Unknown Artist\_Unknown Album\01 - Cape Reinga.flac");
        item.ResolvedAlbum = Album("Alix Perez", "Cape Reinga");
        Assert.Equal("Alix Perez - Cape Reinga", item.PreferredDestinationFolderName());
    }

    [Fact]
    public void Share_leaf_is_the_fallback_without_metadata()
    {
        SlskdDownloadItem item = NewItem(@"@@x\Artist\Album\01.flac");
        Assert.Equal("Album", item.PreferredDestinationFolderName());
    }

    [Fact]
    public void Destination_never_nests_or_carries_invalid_chars()
    {
        SlskdDownloadItem item = NewItem(@"@@x\a\b\01.flac");
        item.ResolvedAlbum = Album("AC/DC", "Fear / Loathing");
        Assert.Equal("AC_DC - Fear _ Loathing", item.PreferredDestinationFolderName());
    }

    [Fact]
    public void Destination_sanitizes_windows_invalid_chars_even_on_linux()
    {
        SlskdDownloadItem item = NewItem(@"@@x\a\b\01.flac");
        item.ResolvedAlbum = Album("Front: 242", "Wait * See");
        Assert.Equal("Front_ 242 - Wait _ See", item.PreferredDestinationFolderName());
    }

    [Fact]
    public void Two_peers_generic_folders_get_distinct_destinations()
    {
        SlskdDownloadItem a = NewItem(@"@@x\shared\_Untagged\Alix Perez_Unknown Artist\_Unknown Album\01 - Cape Reinga.flac");
        a.ResolvedAlbum = Album("Alix Perez", "Cape Reinga");
        SlskdDownloadItem b = NewItem(@"@@y\music\_Unknown Album\01 - Mother Cell.flac");
        b.ResolvedAlbum = Album("Alix Perez", "Mother Cell");

        Assert.Equal("_Unknown Album", a.LocalAlbumFolderName());     // the collision the destinations avoid
        Assert.Equal("_Unknown Album", b.LocalAlbumFolderName());
        Assert.NotEqual(a.PreferredDestinationFolderName(), b.PreferredDestinationFolderName());
    }
}

public class ShareInfoTests
{
    [Fact]
    public void ToShareInfo_carries_priority_as_seeders_and_match_flag()
    {
        AlbumData albumData = new("Slskd", "SoulseekDownloadProtocol")
        {
            ArtistName = "Artist",
            AlbumName = "Album",
            AlbumId = "/api/v0/transfers/downloads/user",
            Priotity = 4321,
            MatchedSearchCriteria = true,
        };

        ShareInfo release = albumData.ToShareInfo();
        Assert.Equal(4321, release.Seeders);
        Assert.True(release.MatchedSearchCriteria);
    }
}

// Single/EP-target handling: pluck only the wanted track(s) from an album share
// (don't haul the whole album), reject a source that holds none of them, and
// prefer a coherent source over a partial one for a multi-track single/EP.
public class SlskdSingleSourceTests
{
    private static readonly SlskdItemsParser Parser = new(LogManager.GetCurrentClassLogger());

    private static SlskdFileData F(string filename, string ext) => new(
        Filename: filename, BitRate: 900, BitDepth: 16, Size: 1000, Length: 200,
        Extension: ext, SampleRate: 44100, Code: 1, IsLocked: false);

    private static SlskdFileData Audio(string filename) => F(filename, "flac");

    private static AlbumData Build(string dirKey, string[] files, string artist, string album,
        string[] tracks, int expectedTrackCount, SlskdSettings? settings = null, string? albumType = null)
    {
        IGrouping<string, SlskdFileData> group = files.Select(Audio).GroupBy(_ => dirKey).Single();
        SlskdFolderData folder = Parser.ParseFolderName(dirKey) with
        {
            Username = "user",
            HasFreeUploadSlot = true,
            FileCount = files.Length
        };
        SlskdSearchData search = new(artist, album, false, false, 1, null,
            TrackCount: expectedTrackCount, Tracks: tracks.ToList(), AlbumType: albumType);
        return Parser.CreateAlbumData(group, search, folder, settings, expectedTrackCount);
    }

    private static int FlacCount(string customString) => customString.Split(".flac").Length - 1;

    [Fact]
    public void Single_target_plucks_only_the_matched_track_from_an_album_source()
    {
        const string dir = @"@@u\Van Halen\5150 (Expanded Edition)";
        AlbumData a = Build(dir,
            new[]
            {
                dir + @"\01 - Good Enough.flac",
                dir + @"\04 - Dreams.flac",
                dir + @"\05 - Summer Nights.flac",
                dir + @"\06 - Best of Both Worlds.flac",
            },
            artist: "Van Halen", album: "Dreams", tracks: new[] { "Dreams" }, expectedTrackCount: 1);

        Assert.True(a.MatchedSearchCriteria);
        Assert.Equal(1, FlacCount(a.CustomString));           // only the wanted track downloads
        Assert.Contains("Dreams", a.CustomString);
        Assert.DoesNotContain("Best of Both Worlds", a.CustomString);
    }

    [Fact]
    public void Single_target_source_that_matches_by_name_but_holds_no_wanted_track_is_rejected()
    {
        // Folder name matches the single (passes the album-name gate) but no file
        // title-matches the wanted track — rejected even at equal size.
        const string dir = @"@@u\Control Alt Delete\Blackout";
        AlbumData a = Build(dir,
            new[] { dir + @"\01 - Intro Theme.flac" },
            artist: "Control Alt Delete", album: "Blackout", tracks: new[] { "Blackout" }, expectedTrackCount: 1);

        Assert.False(a.MatchedSearchCriteria);
    }

    [Fact]
    public void Audio_files_are_recognized_when_extension_metadata_is_empty()
    {
        // Empty Extension must fall back to the filename, else a valid .flac is
        // treated as non-audio and the (album-matching) source gets rejected.
        const string dir = @"@@u\Van Halen\Dreams";
        IGrouping<string, SlskdFileData> group = new[]
        {
            F(dir + @"\01 - Dreams.flac", ""),
            F(dir + @"\02 - Panama.flac", ""),
            F(dir + @"\03 - Jump.flac", ""),
        }.GroupBy(_ => dir).Single();
        SlskdFolderData folder = Parser.ParseFolderName(dir) with { Username = "user", HasFreeUploadSlot = true, FileCount = 3 };
        SlskdSearchData search = new("Van Halen", "Dreams", false, false, 1, null, TrackCount: 1, Tracks: new() { "Dreams" });
        AlbumData a = Parser.CreateAlbumData(group, search, folder, null, 1);

        Assert.True(a.MatchedSearchCriteria);         // recognized as audio via filename fallback
        Assert.Equal(1, FlacCount(a.CustomString));   // and the Dreams track is plucked
    }

    [Fact]
    public void Single_target_pluck_ignores_a_same_named_non_audio_file()
    {
        // A .cue sharing the track's basename must not be claimed ahead of the .flac.
        const string dir = @"@@u\Artist\5150";
        IGrouping<string, SlskdFileData> group = new[]
        {
            F(dir + @"\04 - Dreams.cue", "cue"),
            F(dir + @"\04 - Dreams.flac", "flac"),
            F(dir + @"\01 - Panama.flac", "flac"),
            F(dir + @"\02 - Jump.flac", "flac"),
        }.GroupBy(_ => dir).Single();
        SlskdFolderData folder = Parser.ParseFolderName(dir) with { Username = "user", HasFreeUploadSlot = true, FileCount = 4 };
        SlskdSearchData search = new("Artist", "Dreams", false, false, 1, null, TrackCount: 1, Tracks: new() { "Dreams" });
        AlbumData a = Parser.CreateAlbumData(group, search, folder, null, 1);

        Assert.True(a.MatchedSearchCriteria);
        Assert.Equal(1, FlacCount(a.CustomString));   // the flac, not the cue, is plucked
        Assert.DoesNotContain(".cue", a.CustomString);
    }

    [Fact]
    public void Multitrack_single_with_overlapping_titles_needs_a_distinct_file_per_title()
    {
        // "Falling" is a substring of "Falling Slowly": a lone "Falling Slowly" file
        // must not satisfy both titles and pass as a complete source.
        string[] tracks = { "Falling", "Falling Slowly" };
        SlskdSettings strict = new() { RequireCoherentSingleSource = true };

        const string dir = @"@@u\Artist\Comp";
        AlbumData a = Build(dir,
            new[] { dir + @"\01 - Falling Slowly.flac", dir + @"\02 - Other Song.flac" },
            artist: "Artist", album: "Falling", tracks: tracks, expectedTrackCount: 2, settings: strict);

        Assert.False(a.MatchedSearchCriteria);   // only 1 of 2 titles has a distinct file → partial → rejected
    }

    [Fact]
    public void Multitrack_single_prefers_a_coherent_source_over_a_partial_one()
    {
        string[] tracks = { "Reborn", "God In You", "I Want My Freedom" };

        const string coh = @"@@u\Tinlicker\Reborn";
        AlbumData coherent = Build(coh,
            new[] { coh + @"\01 - Reborn.flac", coh + @"\02 - God In You.flac", coh + @"\03 - I Want My Freedom.flac" },
            artist: "Tinlicker", album: "Reborn", tracks: tracks, expectedTrackCount: 3);

        const string par = @"@@v\VA\Some Compilation";
        AlbumData partial = Build(par,
            new[] { par + @"\07 - Reborn.flac", par + @"\08 - God In You.flac", par + @"\09 - Unrelated Song.flac" },
            artist: "Tinlicker", album: "Reborn", tracks: tracks, expectedTrackCount: 3);

        Assert.True(coherent.MatchedSearchCriteria);
        Assert.True(partial.MatchedSearchCriteria);           // partial still allowed by default…
        Assert.True(coherent.Priotity > partial.Priotity);    // …but ranked below the coherent source
    }

    [Fact]
    public void Multitrack_single_rejects_a_partial_source_when_require_coherent_is_on()
    {
        string[] tracks = { "Reborn", "God In You", "I Want My Freedom" };
        SlskdSettings strict = new() { RequireCoherentSingleSource = true };

        const string par = @"@@v\VA\Some Compilation";
        AlbumData partial = Build(par,
            new[] { par + @"\07 - Reborn.flac", par + @"\08 - God In You.flac", par + @"\09 - Unrelated Song.flac" },
            artist: "Tinlicker", album: "Reborn", tracks: tracks, expectedTrackCount: 3, settings: strict);

        Assert.False(partial.MatchedSearchCriteria);
    }

    [Fact]
    public void Album_target_larger_than_the_single_ceiling_is_not_narrowed()
    {
        const string dir = @"@@u\Artist\Big Album";
        string[] files =
        {
            dir + @"\01 - Dreams.flac", dir + @"\02 - Panama.flac", dir + @"\03 - Jump.flac",
            dir + @"\04 - Eruption.flac", dir + @"\05 - Fair Warning.flac", dir + @"\06 - Unchained.flac",
            dir + @"\07 - Mean Street.flac",
        };
        AlbumData a = Build(dir, files, artist: "Artist", album: "Big Album",
            tracks: new[] { "Dreams", "Panama", "Jump", "Eruption", "Fair Warning", "Unchained", "Mean Street" },
            expectedTrackCount: 7);                            // > SmallTargetTrackCeiling → whole album kept

        Assert.Equal(7, FlacCount(a.CustomString));
    }

    // Fixture for the AlbumType gate: the source is deliberately LARGER than the
    // target and every wanted title is matchable, so track-count-only logic WOULD
    // narrow it. Only consulting AlbumType keeps the album whole — a fixture sized
    // at the target would pass either way and prove nothing.
    private const string ShortAlbumDir = @"@@u\Artist\Tiny Album";
    private static readonly string[] ShortAlbumFiles =
    {
        ShortAlbumDir + @"\01 - Dreams.flac",   ShortAlbumDir + @"\02 - Panama.flac",
        ShortAlbumDir + @"\03 - Jump.flac",     ShortAlbumDir + @"\04 - Eruption.flac",
        ShortAlbumDir + @"\05 - Bonus Cut.flac", ShortAlbumDir + @"\06 - Outtake.flac",
    };
    private static readonly string[] ShortAlbumTracks = { "Dreams", "Panama", "Jump", "Eruption" };

    private static AlbumData BuildShortAlbum(string? albumType) =>
        Build(ShortAlbumDir, ShortAlbumFiles, artist: "Artist", album: "Tiny Album",
            tracks: ShortAlbumTracks, expectedTrackCount: 4, albumType: albumType);

    [Theory]
    [InlineData("Album")]
    [InlineData("Broadcast")]
    [InlineData("")]        // empty is a real value, not a missing field
    public void Non_single_album_types_are_never_narrowed(string albumType)
    {
        AlbumData a = BuildShortAlbum(albumType);

        Assert.Equal(6, FlacCount(a.CustomString));          // whole source kept
        Assert.Contains("Bonus Cut", a.CustomString);        // extras retained, not stripped
    }

    // A search queued before AlbumType existed carries null — the track-count
    // heuristic is the intended fallback, and on this fixture it DOES narrow.
    [Fact]
    public void Null_album_type_falls_back_to_the_track_count_guess()
    {
        AlbumData a = BuildShortAlbum(null);

        Assert.Equal(4, FlacCount(a.CustomString));
        Assert.Contains("Dreams", a.CustomString);
        Assert.DoesNotContain("Bonus Cut", a.CustomString);
    }

    [Theory]
    [InlineData("Single")]
    [InlineData("EP")]
    [InlineData("single")]   // MusicBrainz casing varies
    public void Single_and_ep_album_types_still_get_single_handling(string albumType)
    {
        const string dir = @"@@u\Artist\Big Comp";
        string[] files =
        {
            dir + @"\01 - Dreams.flac", dir + @"\02 - Panama.flac",
            dir + @"\03 - Jump.flac", dir + @"\04 - Eruption.flac",
        };
        AlbumData a = Build(dir, files, artist: "Artist", album: "Dreams",
            tracks: new[] { "Dreams" }, expectedTrackCount: 1, albumType: albumType);

        Assert.Equal(1, FlacCount(a.CustomString));
        Assert.Contains("Dreams", a.CustomString);
        Assert.DoesNotContain("Eruption", a.CustomString);
    }

    // The discriminating EP case: 8 tracks is ABOVE SmallTargetTrackCeiling, so
    // track-count-only logic would leave all 10 files. Narrowing proves the gate
    // consulted AlbumType.
    [Fact]
    public void Ep_type_narrows_even_above_the_track_count_ceiling()
    {
        const string dir = @"@@u\Artist\Long EP";
        string[] titles = { "Dreams", "Panama", "Jump", "Eruption", "Unchained", "Atomic Punk", "Little Guitars", "Mean Street" };
        List<string> files = titles.Select((t, i) => $@"{dir}\{i + 1:D2} - {t}.flac").ToList();
        files.Add(dir + @"\09 - Bonus Cut.flac");
        files.Add(dir + @"\10 - Outtake.flac");

        AlbumData a = Build(dir, files.ToArray(), artist: "Artist", album: "Long EP",
            tracks: titles, expectedTrackCount: 8, albumType: "EP");

        Assert.Equal(8, FlacCount(a.CustomString));
        Assert.DoesNotContain("Bonus Cut", a.CustomString);
    }

    // A search queued before AlbumType existed carries null — the track-count
    // heuristic is the intended fallback there.
    [Fact]
    public void Null_album_type_still_uses_the_track_count_fallback()
    {
        const string dir = @"@@u\Artist\Big Comp";
        string[] files =
        {
            dir + @"\01 - Dreams.flac", dir + @"\02 - Panama.flac",
            dir + @"\03 - Jump.flac", dir + @"\04 - Eruption.flac",
        };
        AlbumData a = Build(dir, files, artist: "Artist", album: "Dreams",
            tracks: new[] { "Dreams" }, expectedTrackCount: 1, albumType: null);

        Assert.Equal(1, FlacCount(a.CustomString));   // plucked via the fallback
    }

    // Regression: a track whose title normalizes below the 4-char floor
    // ("The End" -> stop-word stripped -> "end") can't be title-matched, so a
    // COMPLETE source must NOT be plucked-incomplete or treated as partial.
    [Fact]
    public void Exact_ep_with_an_unmatchable_track_title_is_not_plucked_incomplete()
    {
        const string dir = @"@@u\Artist\Twilight EP";
        AlbumData a = Build(dir,
            new[] { dir + @"\01 - Dawn.flac", dir + @"\02 - Nightfall.flac", dir + @"\03 - The End.flac" },
            artist: "Artist", album: "Twilight EP",
            tracks: new[] { "Dawn", "Nightfall", "The End" }, expectedTrackCount: 3);

        Assert.True(a.MatchedSearchCriteria);
        Assert.Equal(3, FlacCount(a.CustomString));           // all three kept, incl. the unmatchable track
    }

    [Fact]
    public void Complete_ep_with_an_unmatchable_track_is_not_rejected_under_require_coherent()
    {
        const string dir = @"@@u\Artist\Twilight EP";
        SlskdSettings strict = new() { RequireCoherentSingleSource = true };
        AlbumData a = Build(dir,
            new[] { dir + @"\01 - Dawn.flac", dir + @"\02 - Nightfall.flac", dir + @"\03 - The End.flac" },
            artist: "Artist", album: "Twilight EP",
            tracks: new[] { "Dawn", "Nightfall", "The End" }, expectedTrackCount: 3, settings: strict);

        Assert.True(a.MatchedSearchCriteria);                  // covers every MATCHABLE title → coherent, not rejected
    }
}
