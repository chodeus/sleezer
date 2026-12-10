using System.Text;

namespace NzbDrone.Plugin.Sleezer.Indexers.Soulseek
{
    /// <summary>Compares a peer folder's audio files with the searched release's tracks.</summary>
    internal static class SlskdReleaseTracks
    {
        // The Match Release Tracks help text in SlskdSettings quotes this value.
        internal const int LengthToleranceSeconds = 8;

        // Where nothing names the artist and the titles only repeat the album's name, the length is the only evidence left.
        internal const int UnnamedArtistToleranceSeconds = 3;

        /// <summary>Why the files are not the release's tracks, or null when count, titles and lengths all agree.</summary>
        internal static string? Mismatch(IReadOnlyCollection<SlskdFileData> audioFiles, int trackCount, int coveredTitles, int wantedTitles, IReadOnlyList<int>? trackDurationsMs)
        {
            if (trackCount <= 0)
                return "the release's track count is unknown";

            if (audioFiles.Count != trackCount)
                return $"{audioFiles.Count} audio file(s) for {trackCount} track(s)";

            if (Duplicate(audioFiles) is { } twice)
                return $"{twice} is in the folder twice";

            if (coveredTitles < wantedTitles)
                return $"{coveredTitles} of {wantedTitles} track titles found in the file names";

            List<int> expected = ReleaseSeconds(trackDurationsMs ?? []);
            int paired = Paired(expected, FileSeconds(audioFiles));
            return paired < expected.Count
                ? $"{paired} of {expected.Count} track lengths within {LengthToleranceSeconds}s of a file"
                : null;
        }

        // A tagger's padding block: copies of one lossless file that differ only by their tags are this close in size.
        private const long SameAudioSizeBytes = 8192;

        // Compressed only: an uncompressed track's size follows from its length, so two WAVs of one length are near one size anyway.
        private static readonly HashSet<string> LosslessExtensions = new(StringComparer.OrdinalIgnoreCase) { ".flac", ".ape", ".wv" };

        /// <summary>A file that holds the same song as another in the folder, or null.</summary>
        // In two formats, or a compressed lossless copy under another title; lossy files of one length are near one size anyway.
        internal static string? Duplicate(IReadOnlyCollection<SlskdFileData> audioFiles)
        {
            List<SlskdFileData> files = [.. audioFiles];
            for (int i = 0; i < files.Count; i++)
            {
                SlskdFileData? twin = files.Skip(i + 1).FirstOrDefault(other => SameSong(files[i], other));
                if (twin != null)
                    return Path.GetFileName(Normalised(twin));
            }

            return null;
        }

        private static bool SameSong(SlskdFileData a, SlskdFileData b) =>
            string.Equals(Path.ChangeExtension(Normalised(a), null), Path.ChangeExtension(Normalised(b), null), StringComparison.OrdinalIgnoreCase) ||
            (SizeTwins(a, b) && !string.Equals(Title(a), Title(b), StringComparison.OrdinalIgnoreCase));

        private static bool SizeTwins(SlskdFileData a, SlskdFileData b) =>
            IsLossless(a) && IsLossless(b) && a.Length is > 0 && a.Length == b.Length && Math.Abs(a.Size - b.Size) <= SameAudioSizeBytes;

        // A release can repeat a track ("03 Silence", "04 Silence"); a copy under its own title leaves another title uncovered.
        private static string Title(SlskdFileData file) =>
            SlskdTitleMatch.TrackField(SlskdItemsParser.TrackNumberPrefixRegex().Replace(Path.GetFileNameWithoutExtension(Normalised(file)), string.Empty));

        private static bool IsLossless(SlskdFileData file) => LosslessExtensions.Contains(Path.GetExtension(Normalised(file)));

        // Peers send Windows paths, which Path won't split on Linux, and either Unicode form of a name.
        private static string Normalised(SlskdFileData file) => (file.Filename ?? string.Empty).Replace('\\', '/').Normalize(NormalizationForm.FormC);

        /// <summary>The release's known track lengths in whole seconds, ascending.</summary>
        internal static List<int> ReleaseSeconds(IEnumerable<int> trackDurationsMs) =>
            [.. trackDurationsMs.Where(ms => ms > 0).Select(ms => (int)Math.Round(ms / 1000.0)).Order()];

        /// <summary>The lengths the peer reports for the files, ascending.</summary>
        internal static List<int> FileSeconds(IEnumerable<SlskdFileData> files) =>
            [.. files.Select(f => f.Length).OfType<int>().Where(s => s > 0).Order()];

        /// <summary>Why the files' lengths can't back them, or null when each pairs with a release track within the tolerance, each track used once.</summary>
        internal static string? LengthsUnpaired(IReadOnlyCollection<SlskdFileData> files, IReadOnlyList<int>? trackDurationsMs, int toleranceSeconds)
        {
            List<int> actual = FileSeconds(files);
            List<int> expected = ReleaseSeconds(trackDurationsMs ?? []);
            if (actual.Count < files.Count || expected.Count < actual.Count)
                return "a file or track has no length";

            return Paired(expected, actual, toleranceSeconds) < actual.Count ? $"lengths not within {toleranceSeconds}s" : null;
        }

        /// <summary>How many lengths pair within the tolerance, each used once. Both lists must be ascending.</summary>
        internal static int Paired(List<int> expected, List<int> actual, int toleranceSeconds = LengthToleranceSeconds)
        {
            int matched = 0;
            for (int e = 0, a = 0; e < expected.Count && a < actual.Count;)
            {
                int diff = actual[a] - expected[e];
                if (Math.Abs(diff) <= toleranceSeconds)
                {
                    matched++;
                    e++;
                    a++;
                }
                else if (diff < 0)
                {
                    a++;
                }
                else
                {
                    e++;
                }
            }

            return matched;
        }
    }
}
