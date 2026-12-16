using System.Text.RegularExpressions;
using NzbDrone.Plugin.Sleezer.Core.Utilities;

namespace NzbDrone.Plugin.Sleezer.Indexers.Soulseek
{
    /// <summary>Whether a peer folder is the searched release, the files to take from it, and why.</summary>
    internal sealed record SlskdFolderVerdict(
        bool Matched,
        bool ArtistMatch,
        bool AlbumMatch,
        double TrackEvidence,
        List<SlskdFileData> FilesToDownload,
        int CoherencePriorityDelta,
        IReadOnlyList<string> Reasons);

    public partial class SlskdItemsParser
    {
        /// <summary>Judges one folder against the search; CreateAlbumData builds the release from the verdict.</summary>
        internal SlskdFolderVerdict JudgeFolder(IGrouping<string, SlskdFileData> folder, SlskdSearchData searchData, SlskdSettings? settings, int expectedTrackCount)
        {
            // Wanted titles in the file names can prove the album when no path names the artist (server-blocked artists).
            // A folder that names the artist needs no artist from the file names, and its file choice stays as it was.
            int strictnessOffset = settings?.MatchStrictness ?? 0;
            string[] artistSpellings = ArtistSpellings(searchData.Artist);
            string[]? fileArtist = NamesArtist(folder.Key, NormalizeString(folder.Key), artistSpellings, strictnessOffset) ? null : artistSpellings;
            TrackTitleEvidence EvidenceIn(IEnumerable<SlskdFileData> files) =>
                MatchWantedTrackFiles(files, searchData.Tracks, searchData.TargetVariantTypes, fileArtist, strictnessOffset, searchData.Album);

            // A later step can reject the preferred codec (one title, Whole Albums Only): the next one is judged in its place.
            List<(FolderJudgement Judgement, TrackTitleEvidence Evidence)> judged = [];
            foreach (CodecChoice codec in CodecChoices(folder, expectedTrackCount, EvidenceIn))
            {
                judged.Add((JudgeChoice(codec, searchData, settings, expectedTrackCount), codec.Evidence));
                if (judged[^1].Judgement.Matched)
                    break;
            }

            // The first codec that matches, else the preferred codec's rejection.
            (FolderJudgement judgement, TrackTitleEvidence evidence) = judged[^1].Judgement.Matched ? judged[^1] : judged[0];
            _logger.Debug("Match results - Artist: {ArtistMatch}, Album: {AlbumMatch}, TrackEvidence: {Evidence:P0} — {Outcome}: {Reasons}",
                judgement.ArtistMatch, judgement.AlbumMatch, evidence.Share, judgement.Matched ? "matched" : "rejected", string.Join("; ", judgement.Reasons));

            return new SlskdFolderVerdict(judgement.Matched, judgement.ArtistMatch, judgement.AlbumMatch, evidence.Share, judgement.Files, judgement.CoherencePriorityDelta, judgement.Reasons);
        }

        // The group key is already the release key (the disc folders of one album share it), so every file belongs to this release.
        private FolderJudgement JudgeChoice(CodecChoice codec, SlskdSearchData searchData, SlskdSettings? settings, int expectedTrackCount)
        {
            IGrouping<string, SlskdFileData> directory = codec.Directory;
            FolderJudgement judgement = new(directory.ToList());
            JudgeNames(judgement, directory.Key, searchData, settings?.MatchStrictness ?? 0, codec.Evidence);
            ApplyCodecChoice(judgement, codec);
            ApplyRemixGuard(judgement, directory.Key, searchData);
            JudgeSmallTarget(judgement, directory, searchData, settings, expectedTrackCount, codec.Evidence);
            ApplyReleaseTracks(judgement, directory.Key, searchData, settings, expectedTrackCount, codec.Evidence);
            return judgement;
        }

        // Artist and album named in the folder, the track-title evidence, and whether together they meet the search.
        private void JudgeNames(FolderJudgement judgement, string directoryKey, SlskdSearchData searchData, int strictnessOffset, TrackTitleEvidence evidence)
        {
            string dirNameNorm = NormalizeString(directoryKey);
            string searchArtistNorm = NormalizeString(searchData.Artist ?? "");
            string searchAlbumNorm = NormalizeString(searchData.Album ?? "");

            _logger.Trace("Creating album data - Dir: {Dir}, Search artist: {Artist}, Search album: {Album}", dirNameNorm, searchArtistNorm, searchAlbumNorm);

            // The volume route needs a keyword ("Vol. 3", "Part II"); a title that is a number ("1989", "IV") takes the normal route.
            bool isVolumeSearch = !string.IsNullOrEmpty(searchData.Album) && VolumeKeywordRegex().Match(searchData.Album).Success;

            string[] artistSpellings = ArtistSpellings(searchData.Artist);
            (judgement.AlbumMatch, string albumSearched) = AlbumNamed(directoryKey, dirNameNorm, artistSpellings, searchAlbumNorm, searchData.Album, isVolumeSearch, strictnessOffset);
            judgement.ArtistMatch = NamesArtist(directoryKey, dirNameNorm, artistSpellings, strictnessOffset);

            AddNameReasons(judgement, albumSearched, isVolumeSearch);
            bool titlesCarryIt = ApplyTitleEvidence(judgement, evidence, searchArtistNorm, searchData, () => AliasNamed(directoryKey, evidence.Matches, searchData.Tracks, searchData.Album, searchData.Aliases));
            judgement.Matched = NamesMeetSearch(judgement, searchArtistNorm, albumSearched, titlesCarryIt);
            JudgeCombinedName(judgement, dirNameNorm, searchData, strictnessOffset);
        }

        // Whether the folder names the album, and the form it was searched by: an album made only of marks ("÷")
        // normalizes to nothing, so the folder must carry the marks themselves.
        private (bool Named, string Searched) AlbumNamed(string directoryKey, string dirNameNorm, string[] artistSpellings, string searchAlbumNorm, string? searchAlbum, bool isVolumeSearch, int strictnessOffset)
        {
            string marks = ComparableText.MarksOnly(searchAlbum);
            if (marks.Length > 0)
                return (FolderCarriesMarks(directoryKey, marks), marks);

            // Every folder naming the artist would name an album inside the artist's name (self-titled, "Road" by Salt Road).
            if (searchAlbumNorm.Length > 0 && artistSpellings.Any(spelling => ContainsWords(spelling, searchAlbumNorm)))
                return (AlbumFolderNamesAlbumBesideArtist(directoryKey, artistSpellings, searchAlbumNorm), searchAlbumNorm);

            bool named = isVolumeSearch
                ? CheckVolumeSeriesMatch(directoryKey, searchAlbum, strictnessOffset)
                : IsFuzzyAlbumNameMatch(dirNameNorm, searchAlbumNorm, strictnessOffset) || PathTailNamesAlbum(directoryKey, searchAlbumNorm, strictnessOffset);
            return (named, searchAlbumNorm);
        }

        private static void AddNameReasons(FolderJudgement judgement, string searchAlbumNorm, bool isVolumeSearch)
        {
            judgement.Reasons.Add(judgement.ArtistMatch ? "artist named" : "artist not named");
            if (!string.IsNullOrEmpty(searchAlbumNorm))
                judgement.Reasons.Add(AlbumReason(judgement.AlbumMatch, isVolumeSearch));
        }

        // Enough wanted titles in the file names can make the folder the album, however it is named. One title in a folder naming neither artist
        // nor album is too weak ("Keep Dancing" in another artist's "Legs (Keep Dancing)"), unless a file name or an alias names the artist or no artist was searched.
        private static bool ApplyTitleEvidence(FolderJudgement judgement, TrackTitleEvidence evidence, string searchArtistNorm, SlskdSearchData searchData, Func<bool> aliasNamed)
        {
            if (evidence.Share < TrackEvidenceThreshold)
                return false;

            bool artistNamedNowhere = !judgement.ArtistMatch && !string.IsNullOrEmpty(searchArtistNorm) && !evidence.ArtistNamed && !aliasNamed();
            if (artistNamedNowhere && evidence.Covered < 2 && !judgement.AlbumMatch)
            {
                judgement.Reasons.Add("one track title, neither artist nor album named");
                return false;
            }

            // Another artist's song of the same name repeats the album's name too ("Tidewater - Glow" for Moonward's Glow): only the length can tell.
            if (artistNamedNowhere && evidence.CoveredBeyondAlbum == 0)
            {
                const int tolerance = SlskdReleaseTracks.UnnamedArtistToleranceSeconds;
                if (SlskdReleaseTracks.TrackLengthMiss(evidence.Matches, searchData.Tracks?.Count ?? 0, searchData.TrackDurations, tolerance) is { } why)
                {
                    judgement.Reasons.Add($"artist named nowhere and titles only repeat the album's name: {why}");
                    return false;
                }

                judgement.Reasons.Add($"lengths within {tolerance}s, artist named nowhere");
            }

            judgement.AlbumMatch = true;
            judgement.Reasons.Add($"track titles {(int)Math.Round(evidence.Share * 100, MidpointRounding.AwayFromZero)}%");
            return true;
        }

        // The artist under another of its names ("Salt Road" for Moonward), as whole words of the folder or a file name without the album's or the tracks' titles:
        // not "Water" in "Tidewater", "Harbour" in "Glass Harbour" nor "Lantern" in "Lantern Song", where one in brackets ("(Salt Road Remix)") credits the artist.
        private static bool AliasNamed(string directoryKey, List<(SlskdFileData File, int Track)> matches, List<string>? tracks, string? album, IEnumerable<string>? aliases)
        {
            string?[] titles = [album, .. tracks ?? []];
            string[] heads = [.. titles.Select(HeadWords)];
            List<(string Raw, string Norm)> names = [.. new[] { directoryKey }.Concat(matches.Select(m => NameWithoutNumber(m.File))).Select(raw => (raw, WithoutTitle(raw, heads)))];
            return aliases?.SelectMany(ArtistSpellings).Any(alias => names.Any(name =>
                ContainsWords(name.Norm, alias) || ContainsJoined(name.Norm, alias) || SlskdTitleMatch.StopWordNameStandsAlone(name.Raw, alias, titles))) == true;
        }

        private static string HeadWords(string? title) => string.Join(' ', SlskdTitleMatch.TitleWords(title ?? "").Head);

        private static bool NamesMeetSearch(FolderJudgement judgement, string searchArtistNorm, string searchAlbumNorm, bool titlesCarryIt) =>
            string.IsNullOrEmpty(searchAlbumNorm)
                ? judgement.ArtistMatch
                : judgement.AlbumMatch && (judgement.ArtistMatch || string.IsNullOrEmpty(searchArtistNorm) || titlesCarryIt);

        private static string AlbumReason(bool albumMatch, bool isVolumeSearch) => isVolumeSearch
            ? albumMatch ? "volume series matches" : "volume series differs"
            : albumMatch ? "album named" : "album not named";

        // The album's own folder only ("A+Band\Driftwood" names no "+" album), the marks between spaces or folder punctuation ("A+B" and "++" name none).
        private static bool FolderCarriesMarks(string directoryKey, string marks)
        {
            string[] components = SplitPathIntoComponents(directoryKey);
            string spaced = string.Join(@"\s*", marks.EnumerateRunes().Select(r => Regex.Escape(r.ToString())));
            return components.Length > 0 && Regex.IsMatch(components[^1], @"(?<=^|[\s\-_.()\[\]{}])" + spaced + @"(?=$|[\s\-_.()\[\]{}])");
        }

        // Path-tail retry: the album name often spans the parent+leaf components ("Artist - Album/CD extras" layouts).
        private static bool PathTailNamesAlbum(string directoryKey, string searchAlbumNorm, int strictnessOffset)
        {
            if (string.IsNullOrEmpty(searchAlbumNorm))
                return false;

            string[] components = SplitPathIntoComponents(directoryKey);
            return components.Length >= 2 && IsFuzzyAlbumNameMatch(NormalizeString($"{components[^2]} {components[^1]}"), searchAlbumNorm, strictnessOffset);
        }

        // The album's own folder, its years and the artist's name taken out (bracket text stays): "Salt Road - Road (2016)" names "Road",
        // "Salt Road (Greatest Hits)" names neither, and a self-titled album's folder may be the name alone ("Salt Road - Salt Road (2001)").
        private static bool AlbumFolderNamesAlbumBesideArtist(string directoryKey, string[] artistSpellings, string searchAlbumNorm)
        {
            string[] components = SplitPathIntoComponents(directoryKey);
            if (components.Length == 0)
                return false;

            // Years go before NormalizeString, which keeps stop words only when nothing else is left ("The The - The The (1983)");
            // a number that is a word of the searched names stays ("The 1987").
            HashSet<string> searchedWords = [.. artistSpellings.Append(searchAlbumNorm).SelectMany(name => name.Split(' ', StringSplitOptions.RemoveEmptyEntries))];
            static bool IsYear(string word) => word.Length == 4 && YearExtractionRegex().IsMatch(word);
            string withoutYears = string.Join(' ', NormalizeWords(components[^1]).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(word => !IsYear(word) || searchedWords.Contains(word)));
            string[] words = NormalizeString(withoutYears).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            List<string> rest = [.. words];
            // Each spelling NamesArtist reads, and its joined form as ContainsJoined reads it ("SaltRoad").
            foreach (string spelling in artistSpellings)
            {
                rest = WithoutName([.. rest], spelling);
                string joined = spelling.Replace(" ", string.Empty);
                if (joined.Length >= 3)
                    rest = WithoutName([.. rest], joined);
            }

            if (string.Join(' ', rest) == searchAlbumNorm)
                return true;

            return artistSpellings.Contains(searchAlbumNorm) && rest.Count == 0 && words.Length > 0;
        }

        // Neither named alone: the artist and album read as one phrase.
        private static void JudgeCombinedName(FolderJudgement judgement, string dirNameNorm, SlskdSearchData searchData, int strictnessOffset)
        {
            if (judgement.ArtistMatch || judgement.AlbumMatch || string.IsNullOrEmpty(searchData.Artist) || string.IsNullOrEmpty(searchData.Album))
                return;

            string combinedSearch = NormalizeString($"{searchData.Artist} {searchData.Album}");
            (int combinedPartial, _) = GetCachedFuzzyScores(dirNameNorm, combinedSearch);
            judgement.AlbumMatch = combinedPartial > FuzzyCombinedThreshold + strictnessOffset;
            judgement.Matched = judgement.AlbumMatch;
            judgement.Reasons.Add(judgement.AlbumMatch ? "artist and album named together" : "artist and album not named together");
        }

        // After track evidence, which a remix's file names would otherwise satisfy; leaf and parent are one candidate
        // because "Album (Live)\FLAC" carries the qualifier a level up.
        private void ApplyRemixGuard(FolderJudgement judgement, string directoryKey, SlskdSearchData searchData)
        {
            if (!judgement.AlbumMatch || string.IsNullOrEmpty(searchData.Album))
                return;

            string[] pathComponents = SplitPathIntoComponents(directoryKey);
            string candidateLeaf = pathComponents.Length > 0 ? pathComponents[^1] : directoryKey;
            // The artist's own folder names no version, even for an artist called "Live".
            string? candidateParent = pathComponents.Length >= 2 && !ArtistSpellings(searchData.Artist).Contains(NormalizeString(pathComponents[^2])) ? pathComponents[^2] : null;
            string searchAlbum = searchData.VariantAlbum ?? searchData.Album;
            if (!VariantQualifiers.RemixSignaturesConflict(searchAlbum, [candidateLeaf, candidateParent], searchData.TargetVariantTypes))
                return;

            _logger.Trace("Remix qualifier mismatch: search {Album} vs folder {Folder}", searchAlbum, candidateLeaf);
            judgement.AlbumMatch = false;
            judgement.Reject("remix or version qualifier differs");
        }

        // Single/EP: pluck, reject or rank by coverage of evidence.Wanted, not expectedTrackCount, so a two-letter
        // title ("Up") that the floor drops doesn't make a complete source look partial.
        private void JudgeSmallTarget(FolderJudgement judgement, IGrouping<string, SlskdFileData> directory, SlskdSearchData searchData, SlskdSettings? settings, int expectedTrackCount, TrackTitleEvidence evidence)
        {
            if (!judgement.Matched || evidence.Wanted == 0 || !IsSingleOrEpTarget(searchData.AlbumType, expectedTrackCount))
                return;

            if (evidence.Covered == 0)
            {
                judgement.Reject("holds none of the wanted tracks");
                _logger.Debug("Single/EP target {Album}: source {Dir} holds none of the wanted tracks — rejecting", searchData.Album, directory.Key);
                return;
            }

            int audioFileCount = directory.Count(IsAudioFile);
            PluckFromBiggerSource(judgement, directory.Key, searchData, expectedTrackCount, evidence, audioFileCount);
            if (expectedTrackCount > 1)
                RankSourceCoherence(judgement, directory.Key, searchData, settings, evidence);

            // Prefer a source that IS the single over a full album we pluck from.
            if (audioFileCount > expectedTrackCount * 2)
                judgement.CoherencePriorityDelta -= AlbumExtractionPenalty;
        }

        // Only from a larger source, and only when every target track is matchable and matched, or a short title is lost.
        private void PluckFromBiggerSource(FolderJudgement judgement, string directoryKey, SlskdSearchData searchData, int expectedTrackCount, TrackTitleEvidence evidence, int audioFileCount)
        {
            if (audioFileCount <= expectedTrackCount || evidence.Wanted != expectedTrackCount || !evidence.CoversEveryTitle || evidence.Files.Count >= audioFileCount)
                return;

            _logger.Debug("Single/EP target {Album}: plucking {Matched} track(s) from a {Total}-file source {Dir}", searchData.Album, evidence.Files.Count, audioFileCount, directoryKey);
            judgement.Files = evidence.Files;
            judgement.Reasons.Add($"took {evidence.Files.Count} of {audioFileCount} audio files");
        }

        // Source coherence for multi-track singles/EPs.
        private void RankSourceCoherence(FolderJudgement judgement, string directoryKey, SlskdSearchData searchData, SlskdSettings? settings, TrackTitleEvidence evidence)
        {
            if (evidence.CoversEveryTitle)
            {
                judgement.CoherencePriorityDelta += CoherentSourceBoost;
            }
            else if (settings?.RequireCoherentSingleSource == true)
            {
                judgement.Reject($"holds {evidence.Covered} of {evidence.Wanted} matchable tracks and Whole Albums Only is on");
                _logger.Debug("Single/EP target {Album}: source {Dir} covers {Covered}/{Wanted} matchable tracks and Whole Albums Only is on — rejecting partial source", searchData.Album, directoryKey, evidence.Covered, evidence.Wanted);
            }
            else
            {
                judgement.CoherencePriorityDelta -= PartialSourcePenalty;
            }
        }

        private void ApplyReleaseTracks(FolderJudgement judgement, string directoryKey, SlskdSearchData searchData, SlskdSettings? settings, int expectedTrackCount, TrackTitleEvidence evidence)
        {
            if (settings?.MatchReleaseTracks != true || !judgement.Matched || string.IsNullOrEmpty(searchData.Album))
                return;

            if (SlskdReleaseTracks.Mismatch([.. judgement.Files.Where(IsAudioFile)], expectedTrackCount, evidence.Covered, evidence.Wanted, searchData.TrackDurations) is not { } mismatch)
                return;

            judgement.Reject($"Match Release Tracks: {mismatch}");
            _logger.Debug("Match Release Tracks: {Dir} is not the release of {Album} — {Reason}", directoryKey, searchData.Album, mismatch);
        }

        // Before the titles are matched, so the kept files prove the match (#274). Never empty: a one-codec folder as it is, else each
        // codec that alone covers the release (most wanted titles first, then lossless), else one rejection (none covers, or no track count).
        private static List<CodecChoice> CodecChoices(IGrouping<string, SlskdFileData> folder, int expectedTrackCount, Func<IEnumerable<SlskdFileData>, TrackTitleEvidence> evidenceIn)
        {
            List<IGrouping<AudioFormat, SlskdFileData>> codecs = [.. folder.Where(IsAudioFile).GroupBy(CodecOf)];
            if (codecs.Count < 2)
                return [new(folder, evidenceIn(folder))];

            List<CodecChoice> covering = [.. codecs
                .Where(g => expectedTrackCount > 0 && g.Count() >= expectedTrackCount)
                .Select(g => (Files: g, Evidence: evidenceIn(g)))
                .OrderByDescending(c => c.Evidence.Covered)
                .ThenBy(c => AudioFormatHelper.IsLossyFormat(c.Files.Key))
                .Select(c => KeepOneCodec(folder, codecs, c.Files.Key, c.Evidence))];
            return covering.Count > 0
                ? covering
                : [new(folder, evidenceIn(folder), Rejection: $"mixed codecs ({string.Join(", ", codecs.Select(g => g.Key))})")];
        }

        private static CodecChoice KeepOneCodec(IGrouping<string, SlskdFileData> folder, List<IGrouping<AudioFormat, SlskdFileData>> codecs, AudioFormat kept, TrackTitleEvidence evidence)
        {
            IGrouping<string, SlskdFileData> narrowed = folder.Where(f => !IsAudioFile(f) || CodecOf(f) == kept).GroupBy(_ => folder.Key).Single();
            string leftOut = string.Join(", ", codecs.Where(g => g.Key != kept).Select(g => $"{g.Count()} {g.Key}"));
            return new(narrowed, evidence, Note: $"kept {narrowed.Count(IsAudioFile)} {kept}, left out {leftOut}");
        }

        private static void ApplyCodecChoice(FolderJudgement judgement, CodecChoice codec)
        {
            if (codec.Note is not null)
                judgement.Reasons.Add(codec.Note);
            if (codec.Rejection is not null)
                judgement.Reject(codec.Rejection);
        }

        // The files JudgeFolder judges: the folder, or its one kept codec with the extras beside it.
        private sealed record CodecChoice(IGrouping<string, SlskdFileData> Directory, TrackTitleEvidence Evidence, string? Note = null, string? Rejection = null);

        // The verdict while JudgeFolder builds it; each step narrows it.
        private sealed class FolderJudgement(List<SlskdFileData> files)
        {
            public bool Matched { get; set; }

            public bool ArtistMatch { get; set; }

            public bool AlbumMatch { get; set; }

            public List<SlskdFileData> Files { get; set; } = files;

            public int CoherencePriorityDelta { get; set; }

            public List<string> Reasons { get; } = [];

            public void Reject(string reason)
            {
                Matched = false;
                Reasons.Add(reason);
            }
        }

        // The wanted tracks found in the folder's file names (MatchWantedTrackFiles).
        private readonly record struct TrackTitleEvidence(List<(SlskdFileData File, int Track)> Matches, int Covered, int Wanted, bool ArtistNamed, int CoveredBeyondAlbum)
        {
            public List<SlskdFileData> Files { get; } = [.. Matches.Select(m => m.File)];

            public double Share => Wanted > 0 ? Covered / (double)Wanted : 0;

            public bool CoversEveryTitle => Wanted > 0 && Covered >= Wanted;
        }
    }
}
