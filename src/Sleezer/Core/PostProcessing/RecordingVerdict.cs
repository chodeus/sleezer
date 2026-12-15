using System.Text.RegularExpressions;
using NzbDrone.Core.Music;
using NzbDrone.Plugin.Sleezer.Core.Utilities;

namespace NzbDrone.Plugin.Sleezer.Core.PostProcessing;

/// <summary>
/// Unverifiable (no fpcalc / AcoustID down / not indexed / ambiguous) is distinct
/// from Mismatch: callers fall back on Unverifiable and reject only on Mismatch, so
/// a blip can never block every import.
/// </summary>
public enum FingerprintVerdict
{
    Verified,
    Mismatch,
    Unverifiable
}

/// <summary>A title and length Lidarr files a recording under; one recording sits on many releases.</summary>
public sealed record KnownTrack(string Title, int DurationMs);

/// <summary>The track a file should be: its recording, title, length and the artists a "(with X)" in its title may name.</summary>
public sealed record WantedRecording(string? Id, IReadOnlyList<string>? OldIds, string? Title, int DurationMs, IEnumerable<string?> CreditedArtists);

/// <summary>
/// Decides whether a file's AcoustID answer says it really is the wanted track.
/// Pure policy — the I/O (fpcalc, AcoustID, DB) lives in PreImportTagger.
/// </summary>
public static partial class RecordingVerdict
{
    private const int FitsWantedMs = 3000;
    private const int SameAudioMs = 10000;

    // An original of the wanted remix or cut this far off the file on every release is no copy of it: live mislinks sat 5-6 s off.
    private const int OriginalOffMs = 4000;

    // Sleezer's grab check pairs a file with a track within 8 s; further off is another cut.
    private const int OtherVersionMs = 8000;

    /// <param name="musicBrainzOnly">Recordings AcoustID named that Lidarr holds nowhere, as MusicBrainz files them; they can only defer. Read once, up to the first match.</param>
    public static FingerprintVerdict Resolve(
        IReadOnlyList<string>? acoustIdRecordingIds,
        TimeSpan fileDuration,
        WantedRecording wanted,
        IReadOnlyDictionary<string, IReadOnlyList<KnownTrack>>? knownRecordings,
        IEnumerable<KnownTrack>? musicBrainzOnly = null)
    {
        if (acoustIdRecordingIds is not { Count: > 0 })
            return FingerprintVerdict.Unverifiable;

        if (!string.IsNullOrWhiteSpace(wanted.Id) &&
            acoustIdRecordingIds.Contains(wanted.Id, StringComparer.OrdinalIgnoreCase))
            return FingerprintVerdict.Verified;

        // AcoustID lags MB recording merges, so a correct file often resolves to the
        // old id — accept those too (as Lidarr's own scorer does).
        if (wanted.OldIds is { Count: > 0 } &&
            acoustIdRecordingIds.Intersect(wanted.OldIds, StringComparer.OrdinalIgnoreCase).Any())
            return FingerprintVerdict.Verified;

        // Id equality alone over-rejects: AcoustID often names a different MB
        // recording of the same song, and a wanted id can even 404 upstream. Judge by
        // title instead — different = wrong file, same = ambiguous so defer.
        if (knownRecordings is not { Count: > 0 })
            return FingerprintVerdict.Unverifiable;

        string wantedTitle = Comparable(wanted.Title, wanted.CreditedArtists);
        string wantedSong = Comparable(WithoutUnheardCut(wanted.Title), wanted.CreditedArtists);
        string wantedRemix = Comparable(WithoutRemixersEdit(wanted.Title), wanted.CreditedArtists);
        bool fitsWanted = fileDuration > TimeSpan.Zero && wanted.DurationMs > 0 &&
                          Math.Abs(fileDuration.TotalMilliseconds - wanted.DurationMs) <= FitsWantedMs;
        // A clean, explicit or dirty edit keeps the album cut's length; the file may still be a rip off its track length.
        bool cleanCut = NamesCleanCut(wanted.Title);
        bool sawDifferentTitle = false;
        bool differentTitleHeard = false;

        string Key(string? title) => Comparable(title, wanted.CreditedArtists);

        // AcoustID hears an instrumental, clean, explicit or dirty cut as the same audio as the others.
        bool NamesWanted(KnownTrack t) =>
            Key(t.Title) == wantedTitle ||
            (fitsWanted && Key(WithoutUnheardCut(t.Title)) == wantedSong) ||
            (SongTitles.Same(t.Title, wanted.Title, Key) && !OtherVersion(t)) ||
            (fitsWanted && Within(t.DurationMs, (int)fileDuration.TotalMilliseconds, FitsWantedMs) && SongTitles.Reissue(t.Title, wanted.Title, Key)) ||
            (fitsWanted && Within(t.DurationMs, wanted.DurationMs, FitsWantedMs) && SongTitles.SubtitledCut(t.Title, wanted.Title, Key)) ||
            (fitsWanted && SongTitles.PlainForRemix(t.Title, wanted.Title, Key) && Within(t.DurationMs, wanted.DurationMs, FitsWantedMs)) ||
            (fitsWanted && Key(WithoutRemixersEdit(t.Title)) == wantedRemix && Within(t.DurationMs, wanted.DurationMs, FitsWantedMs)) ||
            (cleanCut && Key(WithoutCleanCut(t.Title)) == wantedSong && Within(t.DurationMs, wanted.DurationMs, FitsWantedMs) &&
             Within((int)fileDuration.TotalMilliseconds, wanted.DurationMs, OtherVersionMs));

        // One song, two cuts: the named recording is the file's length, the wanted track is not.
        bool OtherVersion(KnownTrack t) =>
            Within(t.DurationMs, (int)fileDuration.TotalMilliseconds, FitsWantedMs) && wanted.DurationMs > 0 &&
            Math.Abs(fileDuration.TotalMilliseconds - wanted.DurationMs) > OtherVersionMs;

        // AcoustID files a song's remixes and cuts under its original, so the original is heard only nearer the file.
        int HeardWithinMs(KnownTrack t) => SongTitles.OriginalForRemix(t.Title, wanted.Title, Key) ? OriginalOffMs : SameAudioMs;

        foreach (string id in acoustIdRecordingIds)
        {
            if (!knownRecordings.TryGetValue(id, out IReadOnlyList<KnownTrack>? tracks) || tracks.Count == 0)
                continue;

            if (tracks.Any(NamesWanted))
                return FingerprintVerdict.Unverifiable;

            sawDifferentTitle = true;
            differentTitleHeard |= tracks.Any(t => t.DurationMs <= 0 || Math.Abs(t.DurationMs - fileDuration.TotalMilliseconds) <= HeardWithinMs(t));
        }

        // Only a mis-tagged submission links audio to a recording this far off its length: AcoustID files remixes under the original.
        if (sawDifferentTitle && fitsWanted && !differentTitleHeard)
            return FingerprintVerdict.Unverifiable;

        // MusicBrainz's titles only defer: measured on real imports, refusing by them refused right files.
        return sawDifferentTitle && musicBrainzOnly?.Any(NamesWanted) != true ? FingerprintVerdict.Mismatch : FingerprintVerdict.Unverifiable;
    }

    /// <summary>Every title and length Lidarr holds for the named recordings, across all the releases they sit on.</summary>
    public static Dictionary<string, IReadOnlyList<KnownTrack>> KnownTracks(IEnumerable<string> recordingIds, IEnumerable<Track> tracks)
    {
        HashSet<string> named = new(recordingIds, StringComparer.OrdinalIgnoreCase);
        return tracks
            .Where(t => !string.IsNullOrWhiteSpace(t.Title) && t.ForeignRecordingId != null && named.Contains(t.ForeignRecordingId))
            .GroupBy(t => t.ForeignRecordingId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<KnownTrack>)[.. g.Select(t => new KnownTrack(t.Title, t.Duration))], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Each recording AcoustID named, with the titles and lengths the verdict judged it by, for the mismatch log.</summary>
    public static string DescribeMatches(IReadOnlyList<string>? acoustIdRecordingIds, IReadOnlyDictionary<string, IReadOnlyList<KnownTrack>>? knownRecordings) =>
        acoustIdRecordingIds is not { Count: > 0 }
            ? "no recordings"
            : string.Join("; ", acoustIdRecordingIds.Select(id =>
                knownRecordings != null && knownRecordings.TryGetValue(id, out IReadOnlyList<KnownTrack>? tracks) && tracks.Count > 0
                    ? $"{id} {string.Join(" / ", tracks.Select(t => $"\"{t.Title}\"").Distinct())} ({string.Join("/", tracks.Select(t => $"{t.DurationMs / 1000}s").Distinct())})"
                    : $"{id} (not in Lidarr)"));

    public static string NormalizeTitle(string? title) =>
        ComparableText.Of(FeaturedArtistStripper.Strip(title ?? string.Empty));

    // Not NormalizeTitle: title matching shares that one, and must keep "(Remixer Remix)" apart from "(Remixer)".
    private static string Comparable(string? title, IEnumerable<string?> creditedArtists)
    {
        string stripped = FeaturedArtistStripper.StripCredits(title, creditedArtists);
        string comparable = ComparableText.Of(WithoutRemixWord(ComparableText.MapPunctuation(stripped)));
        return comparable.Length > 0 ? comparable : ComparableText.MarksOnly(stripped);
    }

    // "(Moonward)" names the remix "(Moonward Remix)" does; "(Remix)", "(Extended Remix)" and "(Remix Edit)" still name a cut.
    private static string WithoutRemixWord(string title) => EachQualifier(title, q => WithoutTrailing(TrailingRemixWordRegex(), q));

    // A remixer's "(Moonward Edit)" read as their "(Moonward Remix)"; only at the remix's length.
    private static string WithoutRemixersEdit(string? title) =>
        EachQualifier(ComparableText.MapPunctuation(title ?? string.Empty), q => WithoutTrailing(TrailingEditWordRegex(), q));

    private static string EachQualifier(string title, Func<string, string> qualifier)
    {
        string bracketed = QualifierBracketRegex().Replace(title, m => m.Value[0] + qualifier(m.Value[1..^1]) + m.Value[^1]);
        int dash = bracketed.LastIndexOf(" - ", StringComparison.Ordinal);
        return dash < 0 ? bracketed : bracketed[..(dash + 3)] + qualifier(bracketed[(dash + 3)..]);
    }

    private static string WithoutTrailing(Regex word, string qualifier) =>
        word.Match(qualifier) is { Success: true } match && IsRemixerName(match.Groups["name"].Value)
            ? match.Groups["name"].Value
            : qualifier;

    private static bool IsRemixerName(string name) =>
        !MixDescriptionRegex().IsMatch(name) && !VariantQualifiers.HasVariantQualifier($"({name})");

    private static string WithoutUnheardCut(string? title) => UnheardCutRegex().Replace(ComparableText.MapPunctuation(title ?? string.Empty), " ");

    // An instrumental mark anywhere keeps the title out: an instrumental is no album cut.
    private static bool NamesCleanCut(string? title)
    {
        string[] cuts = [.. UnheardCutRegex().Matches(ComparableText.MapPunctuation(title ?? string.Empty)).Select(m => m.Value)];
        return cuts.Length > 0 && !cuts.Any(IsInstrumental);
    }

    private static string WithoutCleanCut(string? title) =>
        UnheardCutRegex().Replace(ComparableText.MapPunctuation(title ?? string.Empty), m => IsInstrumental(m.Value) ? m.Value : " ");

    private static bool IsInstrumental(string cut) => cut.Contains("instrumental", StringComparison.OrdinalIgnoreCase);

    private static bool Within(int aMs, int bMs, int toleranceMs) => aMs > 0 && bMs > 0 && Math.Abs(aMs - bMs) <= toleranceMs;

    [GeneratedRegex(@"[\(\[\{（［｛][^\(\)\[\]\{\}（）［］｛｝]*[\)\]\}）］｝]")]
    internal static partial Regex QualifierBracketRegex();

    [GeneratedRegex(@"^\s*(?<name>.*\S)\s+(?:re)?mix\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingRemixWordRegex();

    [GeneratedRegex(@"^\s*(?<name>.*\S)\s+edit\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingEditWordRegex();

    // Words that describe a mix where VariantQualifiers sees no variant: "(Radio Mix)" is no remixer's.
    [GeneratedRegex(@"\b(?:radio|club|original|vocal|version|album|single|main|short|long|full|dance|video|alternate|alternative|bonus|the)\b", RegexOptions.IgnoreCase)]
    private static partial Regex MixDescriptionRegex();

    // "PO" is the Promo Only pool's prefix: "(PO Clean Edit)".
    [GeneratedRegex(@"\s*(?:[\(\[\{（［｛]\s*(?:po\s+)?(?:instrumental|clean|explicit|dirty)(?:\s+(?:version|edit))?\s*[\)\]\}）］｝]|\s-\s(?:po\s+)?(?:instrumental|clean|explicit|dirty)(?:\s+(?:version|edit))?\s*$)", RegexOptions.IgnoreCase)]
    private static partial Regex UnheardCutRegex();
}
