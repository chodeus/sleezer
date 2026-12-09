using System.Text.RegularExpressions;
using NzbDrone.Plugin.Sleezer.Core.Utilities;
using NzbDrone.Plugin.Sleezer.Indexers.Soulseek.Search.Transformers;

namespace NzbDrone.Plugin.Sleezer.Indexers.Soulseek
{
    /// <summary>
    /// Handles text processing, normalization, and variations for search queries
    /// </summary>
    public static partial class SlskdTextProcessor
    {
        private static readonly Dictionary<string, int> RomanNumerals = new(StringComparer.OrdinalIgnoreCase)
        {
            { "I", 1 }, { "II", 2 }, { "III", 3 }, { "IV", 4 }, { "V", 5 },
            { "VI", 6 }, { "VII", 7 }, { "VIII", 8 }, { "IX", 9 }, { "X", 10 },
            { "XI", 11 }, { "XII", 12 }, { "XIII", 13 }, { "XIV", 14 }, { "XV", 15 },
            { "XVI", 16 }, { "XVII", 17 }, { "XVIII", 18 }, { "XIX", 19 }, { "XX", 20 }
        };

        private static readonly string[] VolumeFormats = { "Volume", "Vol.", "Vol", "v", "V" };
        private static readonly Regex VolumePattern = new(@"(Vol(?:ume)?\.?)\s*([0-9]+|[IVXLCDM]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RomanNumeralPattern = new(@"\b([IVXLCDM]+)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Terms the Soulseek SERVER silently filters — any search containing one
        // returns zero results network-wide, regardless of client. Discovered
        // empirically upstream (TypNull/Tubifarry ae3ce28); mostly DMCA-listed
        // artists plus a few collateral words. Case-insensitive whole-word match.
        private static readonly HashSet<string> BlockedSearchTerms = new(StringComparer.OrdinalIgnoreCase)
        {
            "beyonce",
            "Beyoncé",
            "beyoncè",
            "gorillaz",
            "depeche mode",
            "village people",
            "chicane",
            "bryan",
            "cat power",
            "lady gaga",
            "michael jackson",
            "beatles",
            "adele",
            "ymca",
            "lemonade",
            "macho man",
            "rihanna",
            "weeknd",
            "kanye west",
            "kendrick lamar",
            "frank ocean",
            "minaj",
            "linkin park",
            "jay-z",
            "purple rain",
            "in the navy",
            "paper kingdom",
            "from zero",
            "deftones",
            "housezzz"
        };

        private static readonly string[][] BlockedTermWords = [.. BlockedSearchTerms
            .OrderByDescending(t => t.Length)
            .Select(t => t.Split(' ', StringSplitOptions.RemoveEmptyEntries))];

        public static string BuildSearchText(string? artist, string? album)
            => string.Join(" ", new[] { album, artist }.Where(term => !string.IsNullOrWhiteSpace(term)).Select(term => term?.Trim()));

        public static bool ContainsVolumeReference(string album)
            => album.Contains("Volume", StringComparison.OrdinalIgnoreCase) || album.Contains("Vol", StringComparison.OrdinalIgnoreCase);

        public static bool ShouldGenerateRomanVariations(string album)
        {
            Match romanMatch = RomanNumeralPattern.Match(album);
            if (!romanMatch.Success) return false;

            Match volumeMatch = VolumePattern.Match(album);
            return !(volumeMatch.Success && volumeMatch.Groups[2].Value.Equals(romanMatch.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
        }

        public static string NormalizeSpecialCharacters(string? input) =>
            string.IsNullOrEmpty(input) ? string.Empty : ComparableText.FoldAccents(input);

        public static IEnumerable<string> GenerateVolumeVariations(string album)
        {
            if (string.IsNullOrEmpty(album)) yield break;

            Match volumeMatch = VolumePattern.Match(album);
            if (!volumeMatch.Success) yield break;

            string volumeFormat = volumeMatch.Groups[1].Value;
            string volumeNumber = volumeMatch.Groups[2].Value;

            if (RomanNumerals.TryGetValue(volumeNumber, out int arabicNumber))
            {
                yield return album.Replace(volumeMatch.Value, $"{volumeFormat} {arabicNumber}");
            }
            else if (int.TryParse(volumeNumber, out arabicNumber) && arabicNumber > 0 && arabicNumber <= 20)
            {
                KeyValuePair<string, int> romanPair = RomanNumerals.FirstOrDefault(x => x.Value == arabicNumber);
                if (!string.IsNullOrEmpty(romanPair.Key))
                    yield return album.Replace(volumeMatch.Value, $"{volumeFormat} {romanPair.Key}");
            }
            foreach (string format in VolumeFormats)
            {
                if (!format.Equals(volumeFormat, StringComparison.OrdinalIgnoreCase))
                    yield return album.Replace(volumeMatch.Value, $"{format} {volumeNumber}");
            }
            if (album.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 3)
            {
                string withoutVolume = album.Replace(volumeMatch.Value, "").Trim();
                if (withoutVolume.Length > 10)
                    yield return withoutVolume;
            }
        }

        public static IEnumerable<string> GenerateRomanNumeralVariations(string album)
        {
            if (string.IsNullOrEmpty(album)) yield break;

            Match romanMatch = RomanNumeralPattern.Match(album);
            if (!romanMatch.Success) yield break;
            Match volumeMatch = VolumePattern.Match(album);
            if (volumeMatch.Success && volumeMatch.Groups[2].Value.Equals(romanMatch.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
                yield break;

            string romanNumeral = romanMatch.Groups[1].Value;
            if (RomanNumerals.TryGetValue(romanNumeral, out int arabicNumber))
                yield return album.Replace(romanMatch.Value, arabicNumber.ToString());
        }

        /// <summary>
        /// Removes any blocked term (whole-word, case-insensitive) from a query.
        /// </summary>
        public static string RemoveBlockedTerms(string searchText)
        {
            if (string.IsNullOrWhiteSpace(searchText))
                return string.Empty;

            string[] words = PeerWords(searchText);
            bool[] removed = new bool[words.Length];

            foreach (string[] termWords in BlockedTermWords)
            {
                for (int i = 0; i + termWords.Length <= words.Length; i++)
                {
                    bool match = !removed[i];
                    for (int j = 0; match && j < termWords.Length; j++)
                        match = !removed[i + j] && string.Equals(words[i + j], termWords[j], StringComparison.OrdinalIgnoreCase);
                    if (match)
                        for (int j = 0; j < termWords.Length; j++)
                            removed[i + j] = true;
                }
            }

            return string.Join(' ', words.Where((_, i) => !removed[i]));
        }

        public static bool ContainsBlockedTerms(string searchText)
        {
            if (string.IsNullOrWhiteSpace(searchText))
                return false;

            return RemoveBlockedTerms(searchText).Split(' ', StringSplitOptions.RemoveEmptyEntries).Length != PeerWords(searchText).Length;
        }

        // The server filters the words a search reaches peers with: "Beatles'" goes out as "Beatles".
        private static string[] PeerWords(string searchText) =>
            QueryNormalizer.ForPeers(searchText).Split(' ', StringSplitOptions.RemoveEmptyEntries);

        private static readonly Dictionary<char, string> AccentInjectionMap = new()
        {
            { 'a', "àáâä" }, { 'A', "ÀÁÂÄ" },
            { 'e', "èéêë" }, { 'E', "ÈÉÊË" },
            { 'i', "ìíîï" }, { 'I', "ÌÍÎÏ" },
            { 'o', "òóôö" }, { 'O', "ÒÓÔÖ" },
            { 'u', "ùúûü" }, { 'U', "ÙÚÛÜ" },
            { 'y', "ýÿ" }, { 'Y', "ÝŸ" },
            { 'c', "çć" }, { 'C', "ÇĆ" },
            { 'n', "ñń" }, { 'N', "ÑŃ" },
            { 's', "śş" }, { 'S', "ŚŞ" },
        };

        /// <summary>
        /// Rewrites blocked terms by injecting an accented character so the
        /// query slips past the Soulseek server filter while still matching
        /// share paths that use accented spellings. When no accent can be
        /// injected the blocked term is dropped entirely.
        /// </summary>
        public static string RewriteRestrictedTerms(string searchText, int variant = 0)
        {
            if (string.IsNullOrWhiteSpace(searchText))
                return string.Empty;

            string[] words = PeerWords(searchText);
            string[] normalized = [.. words.Select(NormalizeSpecialCharacters)];
            bool[] keep = [.. words.Select(_ => true)];

            foreach (string[] termWords in BlockedTermWords)
                for (int i = 0; i + termWords.Length <= words.Length; i++)
                {
                    bool match = true;
                    for (int j = 0; match && j < termWords.Length; j++)
                        match = string.Equals(normalized[i + j], termWords[j], StringComparison.OrdinalIgnoreCase);
                    if (!match)
                        continue;

                    bool injected = false;
                    for (int j = 0; j < termWords.Length && !injected; j++)
                        injected = TryInjectAccent(ref words[i + j], variant);

                    if (!injected)
                        for (int j = 0; j < termWords.Length; j++)
                            keep[i + j] = false;
                }

            return string.Join(' ', words.Where((_, i) => keep[i]));
        }

        private static bool TryInjectAccent(ref string word, int variant)
        {
            for (int c = 0; c < word.Length; c++)
            {
                if (AccentInjectionMap.TryGetValue(word[c], out string? variants))
                {
                    word = word[..c] + variants[variant % variants.Length] + word[(c + 1)..];
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Distinctive track titles usable as search evidence when the artist
        /// name itself is server-blocked: cleaned, non-blocked, distinct from
        /// the album title, longest first.
        /// </summary>
        public static IEnumerable<string> GetBlockedTermEvidenceTracks(IEnumerable<string> tracks, string? album)
        {
            return tracks
                .Select(CleanEvidenceTitle)
                .Where(t => t.Length >= 3
                            && !ContainsBlockedTerms(t)
                            && !string.Equals(t, album?.Trim(), StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(t => t.Length);

            static string CleanEvidenceTitle(string title)
            {
                return QueryNormalizer.NormalizeText(VariantQualifiers.StripBrackets(title));
            }
        }

        private static readonly char[] PathSeparators = ['\\', '/'];

        // Soulseek paths are canonically backslash-separated, but some clients
        // (Nicotine+ on POSIX) leak forward slashes into shared paths.
        public static string GetDirectoryFromFilename(string? filename)
        {
            if (string.IsNullOrEmpty(filename))
                return "";
            int lastSeparatorIndex = filename.LastIndexOfAny(PathSeparators);
            return lastSeparatorIndex >= 0 ? filename[..lastSeparatorIndex] : "";
        }

        // Path.GetFileName splits only on '/' on Linux, so a peer's backslash path comes back whole.
        public static string GetFileNameFromFilename(string? filename) =>
            string.IsNullOrEmpty(filename) ? "" : filename[(filename.LastIndexOfAny(PathSeparators) + 1)..];

        /// <summary>Download-side key: folds only a bare disc leaf (Album\CD1); search results group by <see cref="GroupByRelease"/>.</summary>
        public static string GetMergedDirectoryKey(string? filename)
        {
            string directory = GetDirectoryFromFilename(filename);
            return ParseDiscFolder(directory) is { Bare: true } disc ? disc.Key : directory;
        }

        /// <summary>Groups one peer's files into releases: bare disc leaves always fold (as downloads do), marked and named discs only past the checks below.</summary>
        public static IEnumerable<IGrouping<string, SlskdFileData>> GroupByRelease(IEnumerable<SlskdFileData> files)
        {
            List<SlskdFileData> list = [.. files];
            HashSet<string> audioDirectories = [.. list.Where(f => AudioFormatHelper.IsAudioFilename(f.Filename)).Select(f => GetDirectoryFromFilename(f.Filename))];
            Dictionary<string, string> keys = new(StringComparer.Ordinal);
            List<DiscFolder> discs = [];
            foreach (string directory in list.Select(f => GetDirectoryFromFilename(f.Filename)).Distinct(StringComparer.Ordinal))
            {
                DiscFolder? disc = ParseDiscFolder(directory);
                keys[directory] = disc is { Bare: true } ? disc.Key : directory;
                if (disc != null && audioDirectories.Contains(directory))
                    discs.Add(disc);
            }

            // A folder of audio that is no disc is an edition of its own: "Album" beside "Album (CD1)" + "Album (CD2)".
            HashSet<string> discDirectories = [.. discs.Select(d => d.Directory)];
            HashSet<string> editions = new(audioDirectories.Where(d => !discDirectories.Contains(d)), StringComparer.OrdinalIgnoreCase);

            foreach (IGrouping<string, DiscFolder> album in discs.GroupBy(d => d.Key, StringComparer.OrdinalIgnoreCase))
            {
                // Discs 1 to N, each once, and N = any "of N": "CD 12 - Summer" + "CD 13 - Winter" under one folder are two releases.
                int[] numbers = [.. album.Select(d => d.Number).Order()];
                if (numbers.Length < 2 || !numbers.SequenceEqual(Enumerable.Range(1, numbers.Length)) || album.Any(d => d.Total is int total && total != numbers.Length) ||
                    editions.Contains(album.Key))
                    continue;
                foreach (DiscFolder disc in album)
                    keys[disc.Directory] = album.First().Key;
            }

            return list.GroupBy(f => keys[GetDirectoryFromFilename(f.Filename)]);
        }

        private sealed record DiscFolder(string Directory, string Key, int Number, int? Total, bool Bare);

        // Bare ("CD1") and named ("CD2 - Saturday") discs: keyed by their album folder. Else the leaf without its marker, beside it.
        private static DiscFolder? ParseDiscFolder(string directory)
        {
            int separator = directory.LastIndexOfAny(PathSeparators);
            if (separator < 0)
                return null;
            string parent = directory[..separator];
            string leaf = directory[(separator + 1)..].Trim();

            Match bare = DiscFolderRegex().Match(leaf);
            if (bare.Success)
                return new DiscFolder(directory, parent, DiscNumber(bare.Groups["disc"]), null, Bare: true);

            // A named disc's qualifier ("CD1 - Instrumentals") would vanish from its album's key: judge the whole leaf, as the remix guard did.
            Match leading = LeadingDiscMarkerRegex().Match(leaf);
            if (leading.Success)
                return VariantQualifiers.HasVariantQualifier(leaf)
                    ? null
                    : new DiscFolder(directory, parent, DiscNumber(leading.Groups["disc"]), DiscTotal(leading), Bare: false);

            Match marker = DiscMarkerRegex().Match(leaf);
            if (!marker.Success)
                return null;

            string album = leaf.Remove(marker.Index, marker.Length).Trim();
            return album.Any(char.IsLetterOrDigit)
                ? new DiscFolder(directory, directory[..(separator + 1)] + album, DiscNumber(marker.Groups["disc"]), DiscTotal(marker), Bare: false)
                : null;
        }

        // \d takes any Unicode decimal digit ("CD١"), which int.Parse refuses.
        private static int DiscNumber(Group digits) => digits.Value.Aggregate(0, (number, digit) => (number * 10) + (int)char.GetNumericValue(digit));

        private static int? DiscTotal(Match marker) => marker.Groups["total"].Success ? DiscNumber(marker.Groups["total"]) : null;

        public static HashSet<string> ParseListContent(string content)
        {
            if (string.IsNullOrWhiteSpace(content))
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            return content
                .Split(['\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Where(username => !string.IsNullOrWhiteSpace(username))
                .Select(username => username.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        [GeneratedRegex(@"^(?:cd|disc|disk|dvd)\s*[-_. ]?\s*(?<disc>\d{1,2})$", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture | RegexOptions.Compiled)]
        private static partial Regex DiscFolderRegex();

        // Atomic, so "CD1 of 3" never backtracks to "CD1" named "of 3" and loses its total.
        private const string DiscMarker = @"(?>(?:cd|disc|disk)\s*[-_.#]?\s*(?<disc>\d{1,2})(?:\s*of\s*(?<total>\d{1,2}))?)";

        // A disc marker opening the leaf, named ("CD2 - Saturday") or not ("CD1 of 2", "(Disc 3)").
        [GeneratedRegex(@"^(?:[(\[{]\s*" + DiscMarker + @"\s*[)\]}]|" + DiscMarker + @"(?=[\s\-_.:\u2013\u2014]|$))",
            RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture | RegexOptions.Compiled)]
        private static partial Regex LeadingDiscMarkerRegex();

        // Alone in brackets anywhere ("[Disc 2] 2011"), or bare at the end before bracketed tags only ("- CD1 (Live)"). "3CD", "(incl. CD3)" are not discs.
        [GeneratedRegex(@"[\s\-_.,\u2013\u2014]*(?:[(\[{]\s*" + DiscMarker + @"\s*[)\]}]|(?<=[\s\-_.,\u2013\u2014])" + DiscMarker + @"(?=(?:\s*[(\[{][^)\]}]*[)\]}])*\s*$))",
            RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture | RegexOptions.Compiled)]
        private static partial Regex DiscMarkerRegex();
    }
}