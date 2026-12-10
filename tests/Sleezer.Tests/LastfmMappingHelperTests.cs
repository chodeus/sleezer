using System.Text.Json;
using NzbDrone.Core.Music;
using NzbDrone.Plugin.Sleezer.Metadata.Proxy.MetadataProvider.Lastfm;
using Xunit;

namespace Sleezer.Tests;

public class LastfmMappingHelperTests
{
    // Similar artists are other artists: as aliases, a folder of one would pass for this artist's.
    [Fact]
    public void similar_artists_are_not_taken_for_aliases()
    {
        const string json = """
            {"artist":{"name":"Moonward","mbid":"","url":"https://www.last.fm/music/Moonward","image":[],"streamable":"0","ontour":"0",
              "stats":{"listeners":"10","playcount":"20"},
              "similar":{"artist":[{"name":"Salt Road","url":"https://www.last.fm/music/Salt+Road","image":[]},{"name":"Tidewater","url":"https://www.last.fm/music/Tidewater","image":[]}]},
              "tags":{"tag":[]},"bio":{"summary":"","content":""}}}
            """;
        LastfmArtist lastfm = JsonSerializer.Deserialize<LastfmArtistInfoResponse>(json)!.Artist;

        Artist artist = LastfmMappingHelper.MapArtistFromLastfmArtist(lastfm);

        Assert.Equal(2, lastfm.Similar.Artists.Count);
        Assert.Empty(artist.Metadata.Value.Aliases);
    }
}
