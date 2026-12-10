using NzbDrone.Core.Indexers;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Plugin.Sleezer.Core.Utilities;

namespace NzbDrone.Plugin.Sleezer.Indexers.Soulseek.Search.Core;

[Flags]
public enum QueryType
{
    Normal = 0,
    SelfTitled = 1 << 0,
    ShortName = 1 << 1,
    VariousArtists = 1 << 2,
    HasVolume = 1 << 3,
    HasRomanNumeral = 1 << 4,
    NeedsNormalization = 1 << 5
}

public sealed record SearchContext
{
    public string? Artist { get; init; }
    public string? Album { get; init; }
    public string? Year { get; init; }
    public bool Interactive { get; init; }
    public int TrackCount { get; init; }
    public IReadOnlyList<string> Aliases { get; init; }
    public IReadOnlyList<string> Tracks { get; init; }

    // Milliseconds, one per track of the release the titles came from.
    public IReadOnlyList<int> TrackDurations { get; init; } = [];
    public SlskdSettings Settings { get; init; }
    public HashSet<string> ProcessedSearches { get; init; }
    public SearchCriteriaBase? SearchCriteria { get; init; }
    public IReadOnlyList<string> TargetVariantTypes { get; init; } = [];

    // The title plus a disambiguation naming a variant (VariantQualifiers.VariantTitleOf), for the variant check only.
    public string? VariantAlbum { get; init; }

    // MusicBrainz primary type ("Single"/"EP"/"Album"). Lets the parser gate
    // single/EP handling on the real type instead of guessing from TrackCount.
    public string? AlbumType { get; init; }

    public QueryType QueryType { get; init; } = QueryType.Normal;
    public string? NormalizedArtist { get; init; }
    public string? NormalizedAlbum { get; init; }

    public string? SearchArtist => IsVariousArtists ? null : (NormalizedArtist ?? Artist);

    public string? SearchAlbum => NormalizedAlbum ?? Album;

    // An alias this short ("DJ") names too much on its own: searches and the folder check skip it.
    private const int MinAliasLength = 4;

    public IEnumerable<string> UsableAliases => Aliases.Where(a => !string.IsNullOrWhiteSpace(a) && a.Length >= MinAliasLength);

    public bool IsVariousArtists => QueryType.HasFlag(QueryType.VariousArtists);
    public bool IsSelfTitled => QueryType.HasFlag(QueryType.SelfTitled);
    public bool IsShortName => QueryType.HasFlag(QueryType.ShortName);
    public bool HasValidYear => int.TryParse(Year, out int year) && AlbumDates.IsKnownYear(year);

    public SearchContext(
        string? Artist,
        string? Album,
        string? Year,
        bool Interactive,
        int TrackCount,
        IReadOnlyList<string> Aliases,
        IReadOnlyList<string> Tracks,
        SlskdSettings Settings,
        HashSet<string> ProcessedSearches,
        SearchCriteriaBase? SearchCriteria = null)
    {
        this.Artist = Artist;
        this.Album = Album;
        this.Year = Year;
        this.Interactive = Interactive;
        this.TrackCount = TrackCount;
        this.Aliases = Aliases;
        this.Tracks = Tracks;
        this.Settings = Settings;
        this.ProcessedSearches = ProcessedSearches;
        this.SearchCriteria = SearchCriteria;
    }
}

public sealed record SearchQuery
{
    public string? Artist { get; init; }
    public string? Album { get; init; }
    public bool Interactive { get; init; }
    public bool ExpandDirectory { get; init; }
    public int TrackCount { get; init; }
    public IReadOnlyList<string> Tracks { get; init; } = [];
    public IReadOnlyList<int> TrackDurations { get; init; } = [];
    public IReadOnlyList<string> TargetVariantTypes { get; init; } = [];
    public string? VariantAlbum { get; init; }
    public string? AlbumType { get; init; }
    public IReadOnlyList<string> Aliases { get; init; } = [];
    public string? SearchText { get; init; }

    public static SearchQuery FromContext(SearchContext context) => new()
    {
        Artist = context.SearchArtist,
        Album = context.SearchAlbum,
        Interactive = context.Interactive,
        ExpandDirectory = false,
        TrackCount = context.TrackCount,
        Tracks = context.Tracks,
        TrackDurations = context.TrackDurations,
        TargetVariantTypes = context.TargetVariantTypes,
        VariantAlbum = context.VariantAlbum,
        AlbumType = context.AlbumType,
        Aliases = [.. context.UsableAliases],
        SearchText = null
    };

    /// <summary>What the parser learns about the search; it travels in the request as JSON.</summary>
    public SlskdSearchData ToSearchData(int minimumFiles, int? maximumFiles) => new(
        Artist: Artist,
        Album: Album ?? "",
        Interactive: Interactive,
        ExpandDirectory: ExpandDirectory,
        MinimumFiles: minimumFiles,
        MaximumFiles: maximumFiles,
        TrackCount: TrackCount,
        Tracks: Tracks.Take(50).ToList(),
        TargetVariantTypes: TargetVariantTypes.Count > 0 ? TargetVariantTypes.ToList() : null,
        AlbumType: AlbumType,
        TrackDurations: TrackDurations.Count > 0 ? TrackDurations.Take(200).ToList() : null,
        VariantAlbum: VariantAlbum,
        Aliases: Aliases.Count > 0 ? [.. Aliases] : null);
}

public delegate IEnumerable<IndexerRequest> SearchExecutor(SearchQuery query);

public enum SearchTier
{
    Special = 0,
    Base = 1,
    Variation = 2,
    Fallback = 3
}
