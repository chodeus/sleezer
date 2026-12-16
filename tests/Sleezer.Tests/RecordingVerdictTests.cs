using NzbDrone.Core.Music;
using NzbDrone.Plugin.Sleezer.Core.PostProcessing;
using Xunit;

namespace Sleezer.Tests;

// Cases below are the real ones measured on a live instance 2026-07-28, where a
// bare recording-id comparison vetoed correct files: AcoustID answers with a
// different MusicBrainz recording of the same song, and Lidarr's metadata can hold
// a wanted id that 404s upstream.
public class RecordingVerdictTests
{
    private const string WantedId = "be79672b-e88c-4f40-a36a-bf1200895d60";
    private const string OtherId = "31caa51e-648f-4353-8af4-a6ac8d44cd57";

    private static Dictionary<string, IReadOnlyList<KnownTrack>> Known(params (string Id, string Title)[] entries) =>
        Timed([.. entries.Select(e => (e.Id, e.Title, 0))]);

    private static Dictionary<string, IReadOnlyList<KnownTrack>> Timed(params (string Id, string Title, int Seconds)[] entries) =>
        entries.GroupBy(e => e.Id).ToDictionary(
            g => g.Key,
            g => (IReadOnlyList<KnownTrack>)[.. g.Select(e => new KnownTrack(e.Title, e.Seconds * 1000))],
            StringComparer.OrdinalIgnoreCase);

    private static WantedRecording Wanted(string title, IReadOnlyList<string>? oldIds = null, int seconds = 0, params string[] credited) =>
        new(WantedId, oldIds, title, seconds * 1000, credited);

    private static FingerprintVerdict Resolve(IReadOnlyList<string>? acoustIds, WantedRecording wanted, Dictionary<string, IReadOnlyList<KnownTrack>>? known, int fileSeconds = 0) =>
        RecordingVerdict.Resolve(acoustIds, TimeSpan.FromSeconds(fileSeconds), wanted, known);

    [Fact]
    public void Exact_recording_id_match_is_verified()
    {
        Assert.Equal(FingerprintVerdict.Verified, Resolve(new[] { WantedId }, Wanted("Voices"), Known()));
    }

    [Fact]
    public void Merged_away_old_recording_id_is_verified()
    {
        Assert.Equal(FingerprintVerdict.Verified, Resolve(new[] { OtherId }, Wanted("Voices", new[] { OtherId }), Known()));
    }

    // Dimension: grabbed the single "Angel", the file was "Guardian Angel".
    // AcoustID returned the Guardian Angel recording with score 1.0 — the catch
    // this whole gate exists for, and it must survive every relaxation.
    [Fact]
    public void Different_title_on_a_known_recording_is_a_mismatch()
    {
        Assert.Equal(FingerprintVerdict.Mismatch, Resolve(new[] { OtherId }, Wanted("Angel"), Known((OtherId, "Guardian Angel"))));
    }

    // Brooks: wanted "Voices (feat. TZAR)" whose id 404s in MusicBrainz; AcoustID
    // answered with the sibling "Voices" recording. Ambiguous, so defer — never
    // veto, but never green-light either.
    [Fact]
    public void Same_title_on_a_different_recording_defers_instead_of_vetoing()
    {
        Assert.Equal(FingerprintVerdict.Unverifiable, Resolve(new[] { OtherId }, Wanted("Voices (feat. TZAR)"), Known((OtherId, "Voices"))));
    }

    // Lee Mvtthews: AcoustID mapped the audio to a recording credited to another
    // artist entirely — nothing Lidarr knows, so it decides nothing.
    [Fact]
    public void Recording_ids_unknown_to_lidarr_are_unverifiable()
    {
        Assert.Equal(FingerprintVerdict.Unverifiable,
            Resolve(new[] { "4fb3bb38-2956-4551-b4f7-7ac7b70d3631" }, Wanted("Come Down"), Known((OtherId, "Something Else"))));
    }

    // Version qualifiers are identity, not credit: a plain 2008 recording must not
    // satisfy a "(Taylor's Version)" target.
    [Fact]
    public void Version_qualifiers_still_read_as_a_different_recording()
    {
        Assert.Equal(FingerprintVerdict.Mismatch,
            Resolve(new[] { OtherId }, Wanted("Should've Said No (Taylor's Version)"), Known((OtherId, "Should've Said No"))));
    }

    [Fact]
    public void No_acoustid_answer_is_unverifiable()
    {
        Assert.Equal(FingerprintVerdict.Unverifiable, Resolve(null, Wanted("Voices"), Known()));
        Assert.Equal(FingerprintVerdict.Unverifiable, Resolve(Array.Empty<string>(), Wanted("Voices"), Known()));
    }

    [Fact]
    public void Featured_credit_differences_normalize_away()
    {
        Assert.Equal(RecordingVerdict.NormalizeTitle("Voices"),
                     RecordingVerdict.NormalizeTitle("Voices (feat. TZAR)"));
        Assert.NotEqual(RecordingVerdict.NormalizeTitle("Should've Said No"),
                        RecordingVerdict.NormalizeTitle("Should've Said No (Taylor's Version)"));
    }

    // Lidarr files one recording under a title per release; the first one read was often not the wanted one.
    [Fact]
    public void A_recording_filed_under_the_wanted_title_on_any_release_defers()
    {
        Dictionary<string, IReadOnlyList<KnownTrack>> known = Known((OtherId, "Lantern Song (radio edit)"), (OtherId, "Lantern Song"));

        Assert.Equal(FingerprintVerdict.Unverifiable, Resolve(new[] { OtherId }, Wanted("Lantern Song"), known));
    }

    [Fact]
    public void Known_tracks_hold_every_title_of_each_named_recording_and_no_other_recording()
    {
        const string UnnamedId = "0d1e2f3a-4b5c-4d6e-8f70-81a2b3c4d5e6";
        Track[] tracks =
        [
            new() { ForeignRecordingId = OtherId, Title = "Lantern Song", Duration = 200_000 },
            new() { ForeignRecordingId = OtherId, Title = "Lantern Song (radio edit)", Duration = 181_000 },
            new() { ForeignRecordingId = OtherId, Title = "" },
            new() { ForeignRecordingId = UnnamedId, Title = "Salt Road" },
        ];

        Dictionary<string, IReadOnlyList<KnownTrack>> known = RecordingVerdict.KnownTracks([OtherId.ToUpperInvariant()], tracks);

        Assert.Equal([OtherId], known.Keys);
        Assert.Equal([new KnownTrack("Lantern Song", 200_000), new KnownTrack("Lantern Song (radio edit)", 181_000)], known[OtherId]);
    }

    [Theory]
    [InlineData("Salt Road", FingerprintVerdict.Unverifiable)]
    [InlineData("Quiet Hours", FingerprintVerdict.Mismatch)]
    public void A_with_clause_naming_a_credited_artist_is_no_part_of_the_title(string guest, FingerprintVerdict expected)
    {
        WantedRecording wanted = Wanted("Lantern Song (with Salt Road) - Moonward Remix", credited: ["Glass Harbour", guest]);

        Assert.Equal(expected, Resolve(new[] { OtherId }, wanted, Known((OtherId, "Lantern Song (Moonward remix)"))));
    }

    [Theory]
    [InlineData("Lantern Song (Moonward remix)", "Lantern Song (Moonward)", FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song - Moonward", "Lantern Song (Moonward Remix)", FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song - Moonward Remix", "Lantern Song (Moonward)", FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song – Moonward Remix", "Lantern Song (Moonward)", FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song（Moonward Remix）", "Lantern Song (Moonward)", FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song (Remix)", "Lantern Song", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song - Remix", "Lantern Song", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Moonward remix)", "Lantern Song", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Extended Mix)", "Lantern Song (Extended Remix)", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Edit)", "Lantern Song (Remix Edit)", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Moonward)", "Lantern Song (Moonward Remix Edit)", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Instrumental)", "Lantern Song (Instrumental Remix)", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Club)", "Lantern Song (Club Remix)", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song - Radio Edit", "Lantern Song - Radio Remix Edit", FingerprintVerdict.Mismatch)]
    public void A_remixer_named_without_the_word_remix_is_the_same_remix(string wantedTitle, string knownTitle, FingerprintVerdict expected)
    {
        Assert.Equal(expected, Resolve(new[] { OtherId }, Wanted(wantedTitle), Known((OtherId, knownTitle))));
    }

    [Theory]
    [InlineData("÷", "×", FingerprintVerdict.Mismatch)]
    [InlineData("÷", "÷", FingerprintVerdict.Unverifiable)]
    public void A_title_of_marks_only_compares_by_its_marks(string wantedTitle, string knownTitle, FingerprintVerdict expected)
    {
        Assert.Equal(expected, Resolve(new[] { OtherId }, Wanted(wantedTitle), Known((OtherId, knownTitle))));
    }

    [Fact]
    public void Title_matching_still_tells_a_named_remix_from_its_remixer()
    {
        Assert.NotEqual(RecordingVerdict.NormalizeTitle("Lantern Song (Moonward remix)"), RecordingVerdict.NormalizeTitle("Lantern Song (Moonward)"));
    }

    // Live 2026-10-21: AcoustID named the 155s original for three remix files of 155s, 173s and 176s.
    [Theory]
    [InlineData(173, 172, 155, FingerprintVerdict.Unverifiable)]
    [InlineData(175, 172, 155, FingerprintVerdict.Unverifiable)]
    [InlineData(176, 172, 155, FingerprintVerdict.Mismatch)]
    [InlineData(173, 172, 162, FingerprintVerdict.Unverifiable)]
    [InlineData(173, 172, 168, FingerprintVerdict.Unverifiable)]
    [InlineData(173, 172, 176, FingerprintVerdict.Mismatch)]
    [InlineData(173, 172, 177, FingerprintVerdict.Mismatch)]
    [InlineData(173, 172, 178, FingerprintVerdict.Unverifiable)]
    [InlineData(173, 172, 0, FingerprintVerdict.Mismatch)]
    [InlineData(173, 0, 155, FingerprintVerdict.Mismatch)]
    [InlineData(0, 2, 155, FingerprintVerdict.Mismatch)]
    [InlineData(2, 0, 155, FingerprintVerdict.Mismatch)]
    public void A_recording_far_off_the_files_length_defers_only_when_the_file_fits_the_wanted_length(int fileSeconds, int wantedSeconds, int knownSeconds, FingerprintVerdict expected)
    {
        FingerprintVerdict verdict = Resolve(new[] { OtherId }, Wanted("Lantern Song (Moonward remix)", seconds: wantedSeconds),
            Timed((OtherId, "Lantern Song", knownSeconds)), fileSeconds);

        Assert.Equal(expected, verdict);
    }

    // No remix or cut of the named title: within 10 s of the file, AcoustID may have heard it right.
    [Theory]
    [InlineData(162, FingerprintVerdict.Unverifiable)]
    [InlineData(163, FingerprintVerdict.Mismatch)]
    public void Another_take_far_off_the_files_length_defers_only_past_ten_seconds(int knownSeconds, FingerprintVerdict expected)
    {
        Assert.Equal(expected, Resolve(new[] { OtherId }, Wanted("Lantern Song (acoustic)", seconds: 172), Timed((OtherId, "Lantern Song", knownSeconds)), 173));
    }

    [Theory]
    [InlineData("Lantern Song (instrumental)", "Lantern Song", 224, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song (clean)", "Lantern Song (explicit)", 224, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song", "Lantern Song [Dirty]", 224, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song - Instrumental", "Lantern Song", 224, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song – Instrumental Version", "Lantern Song", 224, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song（clean）", "Lantern Song (explicit)", 224, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song - Clean Harbour", "Lantern Song (Harbour)", 224, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (instrumental)", "Lantern Song", 230, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (acoustic)", "Lantern Song", 224, FingerprintVerdict.Mismatch)]
    [InlineData("Quiet Hours (instrumental)", "Lantern Song", 224, FingerprintVerdict.Mismatch)]
    public void AcoustID_cannot_hear_an_instrumental_or_clean_cut_apart_from_the_vocal(string wantedTitle, string knownTitle, int fileSeconds, FingerprintVerdict expected)
    {
        FingerprintVerdict verdict = Resolve(new[] { OtherId }, Wanted(wantedTitle, seconds: 224), Timed((OtherId, knownTitle, 225)), fileSeconds);

        Assert.Equal(expected, verdict);
    }

    // A clean edit without AcoustID data of its own: a 216 s rip defers to the 220 s album cut only within these lengths.
    [Theory]
    [InlineData("Lantern Song (PO Clean Edit)", "Lantern Song", 220, 216, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song (clean edit)", "Lantern Song (explicit)", 220, 216, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song (clean)", "Lantern Song", 220, 216, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song - Dirty Edit", "Lantern Song", 223, 229, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song (radio edit)", "Lantern Song", 220, 216, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (instrumental)", "Lantern Song", 220, 216, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (clean)", "Lantern Song", 210, 216, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (clean)", "Lantern Song", 220, 200, FingerprintVerdict.Mismatch)]
    [InlineData("Quiet Hours (clean edit)", "Lantern Song", 220, 216, FingerprintVerdict.Mismatch)]
    public void A_clean_edit_defers_to_the_album_cut_of_its_length(string wantedTitle, string knownTitle, int knownSeconds, int fileSeconds, FingerprintVerdict expected)
    {
        FingerprintVerdict verdict = Resolve(new[] { OtherId }, Wanted(wantedTitle, seconds: 222), Timed((OtherId, knownTitle, knownSeconds)), fileSeconds);

        Assert.Equal(expected, verdict);
    }

    [Fact]
    public void The_mismatch_log_names_each_recording_by_its_titles_and_lengths()
    {
        Dictionary<string, IReadOnlyList<KnownTrack>> known = Timed((OtherId, "Lantern Song (radio edit)", 180), (OtherId, "Lantern Song (radio edit)", 181));

        string described = RecordingVerdict.DescribeMatches(new[] { OtherId, WantedId }, known);

        Assert.Equal($"{OtherId} \"Lantern Song (radio edit)\" (180s/181s); {WantedId} (not in Lidarr)", described);
    }

    // A recording Lidarr holds nowhere, as MusicBrainz files it: measured on real refusals, its title may only defer.
    private const string ElsewhereId = "0e9c6d8b-3f1a-4c52-9b7e-2d4f6a8c1e30";

    [Theory]
    [InlineData("Lantern Song (Moss remix)", 0)]
    [InlineData("Lantern Song (Moss remix) (instrumental)", 224)]
    public void A_recording_only_MusicBrainz_holds_under_the_wanted_title_defers(string elsewhereTitle, int fileSeconds)
    {
        WantedRecording wanted = Wanted("Lantern Song (Moss remix)", seconds: 224);
        Dictionary<string, IReadOnlyList<KnownTrack>> known = Timed((OtherId, "Lantern Song (Fern dub)", 224));
        Assert.Equal(FingerprintVerdict.Mismatch, RecordingVerdict.Resolve(new[] { OtherId, ElsewhereId }, TimeSpan.FromSeconds(fileSeconds), wanted, known));

        FingerprintVerdict verdict = RecordingVerdict.Resolve(new[] { OtherId, ElsewhereId }, TimeSpan.FromSeconds(fileSeconds), wanted, known, [new KnownTrack(elsewhereTitle, 224000)]);

        Assert.Equal(FingerprintVerdict.Unverifiable, verdict);
    }

    // Lidarr's recording is too far off the file's length to be heard, so this defers; judged like Lidarr's own,
    // MusicBrainz's same-length recording under another title would refuse it.
    [Fact]
    public void A_recording_only_MusicBrainz_holds_under_another_title_never_refuses()
    {
        WantedRecording wanted = Wanted("Lantern Song (1976)", seconds: 117);
        Dictionary<string, IReadOnlyList<KnownTrack>> known = Timed((OtherId, "Lantern Song", 139));
        Assert.Equal(FingerprintVerdict.Unverifiable, RecordingVerdict.Resolve(new[] { OtherId, ElsewhereId }, TimeSpan.FromSeconds(116), wanted, known));

        FingerprintVerdict verdict = RecordingVerdict.Resolve(new[] { OtherId, ElsewhereId }, TimeSpan.FromSeconds(116), wanted,
            known, [new KnownTrack("Lantern Song", 117000)]);

        Assert.Equal(FingerprintVerdict.Unverifiable, verdict);
    }

    // Each one is a rate-limited MusicBrainz request.
    [Fact]
    public void Recordings_only_MusicBrainz_holds_are_read_until_one_names_the_wanted()
    {
        List<string> read = [];
        IEnumerable<KnownTrack> Elsewhere()
        {
            foreach (string title in new[] { "Lantern Song (Moss remix)", "Salt Road", "Tide Clock" })
            {
                read.Add(title);
                yield return new KnownTrack(title, 0);
            }
        }

        FingerprintVerdict verdict = RecordingVerdict.Resolve(new[] { OtherId, ElsewhereId }, TimeSpan.Zero, Wanted("Lantern Song (Moss remix)"),
            Known((OtherId, "Lantern Song (Fern dub)")), Elsewhere());

        Assert.Equal(FingerprintVerdict.Unverifiable, verdict);
        Assert.Equal(["Lantern Song (Moss remix)"], read);
    }

    [Fact]
    public void Another_title_MusicBrainz_holds_leaves_a_mismatch_standing()
    {
        FingerprintVerdict verdict = RecordingVerdict.Resolve(new[] { OtherId, ElsewhereId }, TimeSpan.Zero, Wanted("Angel"),
            Known((OtherId, "Guardian Angel")), [new KnownTrack("Guardian Angel (live)", 0)]);

        Assert.Equal(FingerprintVerdict.Mismatch, verdict);
    }

    [Fact]
    public void The_mismatch_log_says_when_acoustid_named_nothing()
    {
        Assert.Equal("no recordings", RecordingVerdict.DescribeMatches(null, Known()));
        Assert.Equal("no recordings", RecordingVerdict.DescribeMatches(Array.Empty<string>(), null));
    }

    // Forms of one song that live refusals turned down (2026-11-05: about two thirds of 55 logged refusals).
    [Theory]
    [InlineData("Ember Gate (from “Glass Harbour”)", "Ember Gate - From “Glass Harbour” Soundtrack")]
    [InlineData("Ember Gate (Moonward remix)", "Ember Gate (Moonward remix) - From “Glass Harbour” Soundtrack")]
    [InlineData("Ember Gate", "Ember Gate (From \"Glass Harbour\" Soundtrack)")]
    [InlineData("Lantern Song", "Moonward, Fern: Lantern Song")]
    [InlineData("Salt Road (from “Quiet Hours”)", "Quiet Hours: Salt Road")]
    [InlineData("Give the Po'Lantern a Break", "Give the Po' Lantern a Break")]
    [InlineData("Going Out My Lantern", "Going Out of My Lantern")]
    [InlineData("We Were Lanterns", "We Were Lanterms")]
    [InlineData("Lantern Song (Live in Moonward / 2005)", "Lantern Song (live)")]
    [InlineData("Lantern Song (Live - Moonward 2005)", "Lantern Song (live)")]
    [InlineData("Lantern Song - Live (Moonward [2005])", "Lantern Song (live)")]
    [InlineData("Lantern Song (Acoustic Version)", "Lantern Song (acoustic)")]
    [InlineData("Lantern Song (UK radio edit)", "Lantern Song (UK edit)")]
    [InlineData("Lantern Song (2022 Moonward remix)", "Lantern Song (2022 remix)")]
    [InlineData("Lantern Song (666 Moonward Re-mix)", "Lantern Song (666 Moonward remix)")]
    [InlineData("Salt And Lantern", "The Salt and the Lantern (Be Still Now)")]
    [InlineData("Lantern Song (Unreleased Take from The Harbour Tapes)", "Lantern Song")]
    [InlineData("Lantern Song (live)", "Lantern Song (Live from Moonward)")]
    public void A_form_of_the_wanted_song_defers(string wantedTitle, string knownTitle)
    {
        Assert.Equal(FingerprintVerdict.Unverifiable,
            Resolve(new[] { OtherId }, Wanted(wantedTitle, seconds: 200), Timed((OtherId, knownTitle, 201)), fileSeconds: 200));
    }

    // AcoustID files a remix under its original, so equal lengths cannot tell them apart (a remix proven distinct by its audio).
    [Fact]
    public void A_plain_title_of_the_wanted_remixs_length_defers()
    {
        Assert.Equal(FingerprintVerdict.Unverifiable,
            Resolve(new[] { OtherId }, Wanted("Lantern Song (Fern remix)", seconds: 205), Timed((OtherId, "Lantern Song", 205)), fileSeconds: 205));
    }

    private const string CutId = "5b0f3c2e-8d4a-4e6f-a1b9-7c3d2e8f0a14";

    // Live 2026-11-09: AcoustID named the plain take and the album cut for an alternative cut of its own length; the three cuts fingerprint apart.
    [Theory]
    [InlineData("Lantern Song - (alternative cut)", "Lantern Song", FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song (alternate cut)", "Lantern Song", FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song - (alternative cut)", "Lantern Song (acoustic)", FingerprintVerdict.Mismatch)]
    public void A_plain_title_of_the_wanted_cuts_length_defers(string wantedTitle, string knownTitle, FingerprintVerdict expected)
    {
        Dictionary<string, IReadOnlyList<KnownTrack>> known = Timed((OtherId, knownTitle, 193), (OtherId, knownTitle, 191), (CutId, "Lantern Song - (album cut)", 196));

        Assert.Equal(expected, Resolve(new[] { OtherId, CutId }, Wanted(wantedTitle, seconds: 191), known, fileSeconds: 191));
    }

    // Live 2026-11-09: AcoustID named the original's 260 s extended mix for a 255 s file of the remix's extended mix, bit for bit the library's copy.
    [Theory]
    [InlineData("Lantern Song - Fern Remix Extended", "Lantern Song (extended)", 260, 255, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song (Fern remix)", "Lantern Song", 245, 255, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song (alternative cut)", "Lantern Song (album version)", 260, 255, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song (Fern remix)", "Lantern Song (Remastered 2011)", 260, 255, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song (from “Glass Harbour”) (Fern remix)", "Glass Harbour: Lantern Song", 260, 255, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song - Fern Remix Extended", "Lantern Song (extended)", 259, 255, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song - Fern Remix Extended", "Lantern Song (extended)", 257, 255, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song - Fern Remix Extended", "Lantern Song (extended)", 260, 258, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song - Fern Remix Extended", "Lantern Song (extended)", 0, 255, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song - Fern Remix Extended", "Lantern Song (Moss remix)", 260, 255, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song - Fern Remix Extended", "Quiet Hours (extended)", 260, 255, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (acoustic)", "Lantern Song", 260, 255, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Cut Me Loose)", "Lantern Song", 260, 255, FingerprintVerdict.Mismatch)]
    public void An_original_off_the_files_length_defers_to_a_wanted_remix_the_file_fits(string wantedTitle, string knownTitle, int knownSeconds, int fileSeconds, FingerprintVerdict expected)
    {
        Assert.Equal(expected,
            Resolve(new[] { OtherId }, Wanted(wantedTitle, seconds: 254), Timed((OtherId, knownTitle, knownSeconds)), fileSeconds));
    }

    [Fact]
    public void An_original_on_any_release_of_the_files_length_still_refuses()
    {
        Dictionary<string, IReadOnlyList<KnownTrack>> known = Timed((OtherId, "Lantern Song (extended)", 260), (OtherId, "Lantern Song (extended)", 256));

        Assert.Equal(FingerprintVerdict.Mismatch, Resolve(new[] { OtherId }, Wanted("Lantern Song - Fern Remix Extended", seconds: 254), known, fileSeconds: 255));
    }

    [Fact]
    public void Another_song_heard_at_the_files_length_still_refuses_beside_an_original_off_it()
    {
        Dictionary<string, IReadOnlyList<KnownTrack>> known = Timed((OtherId, "Lantern Song (extended)", 260), (CutId, "Quiet Hours", 255));

        Assert.Equal(FingerprintVerdict.Mismatch, Resolve(new[] { OtherId, CutId }, Wanted("Lantern Song - Fern Remix Extended", seconds: 254), known, fileSeconds: 255));
    }

    // Live 2026-11-09: AcoustID named a remixer's 140 s "Edit" for a 138 s DJ-mix segment of the same remixer's "Remix".
    [Theory]
    [InlineData("Lantern Song (Moonward remix)", "Lantern Song (Moonward Edit)", 138, 140, 138, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song (Moonward Edit)", "Lantern Song (Moonward mix)", 138, 140, 138, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song (Moonward remix)", "Lantern Song (Moonward Edit)", 300, 140, 140, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Moonward remix)", "Lantern Song (Moonward Edit)", 300, 140, 200, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Moonward remix)", "Lantern Song (Moonward Edit)", 138, 140, 200, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Moonward remix)", "Lantern Song (Moonward Edit)", 138, 145, 138, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Dance Mix)", "Lantern Song (Dance Edit)", 138, 140, 138, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Single Mix)", "Lantern Song (Single Edit)", 138, 140, 138, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song - Moonward Remix", "Lantern Song - Moonward Edit", 138, 140, 138, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song (Moonward remix)", "Lantern Song (Fern Edit)", 138, 140, 138, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Remix)", "Lantern Song (Edit)", 138, 140, 138, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Radio Mix)", "Lantern Song (Radio Edit)", 138, 140, 138, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Moonward remix)", "Lantern Song (Moonward Remix Edit)", 138, 140, 138, FingerprintVerdict.Mismatch)]
    public void One_remixers_edit_is_their_remix(string wantedTitle, string knownTitle, int wantedSeconds, int knownSeconds, int fileSeconds, FingerprintVerdict expected)
    {
        Assert.Equal(expected,
            Resolve(new[] { OtherId }, Wanted(wantedTitle, seconds: wantedSeconds), Timed((OtherId, knownTitle, knownSeconds)), fileSeconds));
    }

    [Theory]
    [InlineData("Salt Road", 189, "Ember Gate", 190, 189, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Fern remix)", 258, "Lantern Song", 266, 267, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (radio edit)", 238, "Lantern Song (UK radio edit)", 222, 222, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song", 155, "Lantern Song Two", 153, 156, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song", 170, "Lantern Song (Fern remix)", 172, 173, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (extended mix)", 238, "Lantern Song (Fern remix)", 243, 238, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song", 200, "Lantern Song (Fern)", 201, 200, FingerprintVerdict.Mismatch)]
    [InlineData("Lap Song", 200, "Map Song", 200, 200, FingerprintVerdict.Mismatch)]
    [InlineData("Moonward", 200, "Moonwrd", 201, 200, FingerprintVerdict.Mismatch)]
    public void Another_song_or_another_cut_of_it_is_still_a_mismatch(string wantedTitle, int wantedSeconds, string knownTitle, int knownSeconds, int fileSeconds, FingerprintVerdict expected)
    {
        Assert.Equal(expected,
            Resolve(new[] { OtherId }, Wanted(wantedTitle, seconds: wantedSeconds), Timed((OtherId, knownTitle, knownSeconds)), fileSeconds));
    }

    // Another release may title the same extended remix "(Remixer remix)": only the lengths tell it from another cut.
    [Theory]
    [InlineData("Lantern Song (Moonward extended remix)", 467, "Lantern Song (Moonward remix)", 468, 467, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song (Moonward remix)", 210, "Lantern Song (Moonward extended remix)", 211, 210, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song", 200, "Lantern Song (Extended)", 201, 200, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song (Extended Mix)", 400, "Lantern Song (Original Mix)", 402, 400, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song - Moonward Remix Extended", 254, "Lantern Song (Moonward remix)", 255, 255, FingerprintVerdict.Unverifiable)]
    [InlineData("Lantern Song (Moonward extended remix)", 467, "Lantern Song (Moonward remix)", 461, 467, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Moonward extended remix)", 467, "Lantern Song (Moonward remix)", 472, 472, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Moonward extended remix)", 467, "Lantern Song (Fern remix)", 467, 467, FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Moonward extended remix)", 467, "Lantern Song (Moonward club remix)", 467, 467, FingerprintVerdict.Mismatch)]
    public void An_extended_label_is_read_as_one_take_only_at_the_same_length(string wantedTitle, int wantedSeconds, string knownTitle, int knownSeconds, int fileSeconds, FingerprintVerdict expected)
    {
        Assert.Equal(expected,
            Resolve(new[] { OtherId }, Wanted(wantedTitle, seconds: wantedSeconds), Timed((OtherId, knownTitle, knownSeconds)), fileSeconds));
    }

    // A subtitle beside the same cut is one recording filed twice when the named recording and the file both sit at the wanted length.
    [Theory]
    [InlineData("L.N.T. (radio mix)", 257, 257, FingerprintVerdict.Unverifiable)]
    [InlineData("Ember (radio mix)", 257, 257, FingerprintVerdict.Mismatch)]
    [InlineData("L.N.T. (club mix)", 257, 257, FingerprintVerdict.Mismatch)]
    [InlineData("L.N.T. (Embers Over Fernhill) - Radio Mix", 257, 257, FingerprintVerdict.Mismatch)]
    [InlineData("L.N.T. (radio mix)", 261, 257, FingerprintVerdict.Mismatch)]
    [InlineData("L.N.T. (radio mix)", 257, 270, FingerprintVerdict.Mismatch)]
    public void A_subtitle_beside_the_same_cut_defers_at_the_wanted_length(string knownTitle, int knownSeconds, int fileSeconds, FingerprintVerdict expected)
    {
        Assert.Equal(expected,
            Resolve(new[] { OtherId }, Wanted("L.N.T. (Lanterns Near Tidewater) - Radio Mix", seconds: 257), Timed((OtherId, knownTitle, knownSeconds)), fileSeconds));
    }

    [Theory]
    [InlineData("L.N.T. - Radio Mix (Lanterns Near Tidewater)")]
    [InlineData("L.N.T. - Radio Mix (Lanterns - Near Tidewater)")]
    public void A_subtitle_after_the_dash_is_set_aside_too(string wantedTitle)
    {
        Assert.Equal(FingerprintVerdict.Unverifiable,
            Resolve(new[] { OtherId }, Wanted(wantedTitle, seconds: 257), Timed((OtherId, "L.N.T. (radio mix)", 257)), 257));
    }

    [Fact]
    public void A_subtitle_in_full_width_brackets_is_set_aside_too()
    {
        Assert.Equal(FingerprintVerdict.Unverifiable,
            Resolve(new[] { OtherId }, Wanted("L.N.T.（Lanterns Near Tidewater） - Radio Mix", seconds: 257), Timed((OtherId, "L.N.T. (radio mix)", 257)), 257));
    }

    // Two different subtitles are two songs, even when one side's cut repeats its own subtitle's words.
    [Fact]
    public void Two_different_subtitles_are_two_songs_even_when_a_cut_repeats_one()
    {
        Assert.Equal(FingerprintVerdict.Mismatch,
            Resolve(new[] { OtherId }, Wanted("L.N.T. (Lanterns Near Tidewater) - Northern Lights Remix", seconds: 257),
                Timed((OtherId, "L.N.T. (Northern Lights) - Northern Lights Remix", 257)), 257));
    }

    [Fact]
    public void A_subtitled_cut_named_with_a_descriptor_word_defers()
    {
        Assert.Equal(FingerprintVerdict.Unverifiable,
            Resolve(new[] { OtherId }, Wanted("L.N.T. (Lanterns Near Tidewater) - Acoustic", seconds: 257), Timed((OtherId, "L.N.T. (Acoustic Version)", 257)), 257));
    }

    // A reissue's title on a file of the wanted length is the wanted take.
    [Theory]
    [InlineData("Lantern Song", "Lantern Song - 2011 Remaster")]
    [InlineData("Lantern Song", "Lantern Song (Remastered 2011)")]
    [InlineData("Lantern Song", "Lantern Song（Remastered 2011）")]
    [InlineData("Lantern Song", "Lantern Song (Remastered [2011])")]
    [InlineData("Lantern Song", "Lantern Song (Album Version)")]
    [InlineData("Lantern Song", "Lantern Song (Single Version)")]
    [InlineData("Lantern Song", "Lantern Song (Original Mix)")]
    [InlineData("Lantern Song", "Lantern Song (Mono)")]
    [InlineData("Lantern Song (Remastered)", "Lantern Song (Remastered 2011)")]
    public void A_reissue_title_of_the_wanted_length_defers(string wantedTitle, string knownTitle)
    {
        Assert.Equal(FingerprintVerdict.Unverifiable,
            Resolve(new[] { OtherId }, Wanted(wantedTitle, seconds: 200), Timed((OtherId, knownTitle, 201)), fileSeconds: 200));
    }

    // Titles one letter, one number or one place apart that are other tracks: never read as the wanted song.
    [Theory]
    [InlineData("Moonward, Part 1", "Moonward, Part 2", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song No. 1", "Lantern Song No. 2", FingerprintVerdict.Mismatch)]
    [InlineData("Burning Lanterns", "Turning Lanterns", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song", "Lantern Song (Part 2)", FingerprintVerdict.Mismatch)]
    [InlineData("Moonward Suite: Overture", "Ember Suite: Overture", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Live in Moonward 1990)", "Lantern Song (Live in Fern 2005)", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song", "Lantern Song (Live from Moonward)", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song", "Lantern Song (Recorded Live from Moonward)", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Live from Fern)", "Lantern Song (Live from Moonward)", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song (Moonward Remix)", "Lantern Song (Remix)", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song", "Lantern Song (Movement 2)", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song", "Lantern Song (Part Two)", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song", "Moonward: Lantern Song", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song", "Lantern Song (Fern Remix [2011])", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song", "Lantern Song（Fern Remix［2011］）", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song", "Lantern Song (Live [2011])", FingerprintVerdict.Mismatch)]
    [InlineData("Lantern Song", "Lantern Song (Instrumental [2011])", FingerprintVerdict.Mismatch)]
    public void Another_track_with_a_near_title_does_not_defer(string wantedTitle, string knownTitle, FingerprintVerdict expected)
    {
        Assert.Equal(expected,
            Resolve(new[] { OtherId }, Wanted(wantedTitle, seconds: 200), Timed((OtherId, knownTitle, 201)), fileSeconds: 200));
    }
}
