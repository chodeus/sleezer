using System.Text.Json;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Plugin.Sleezer.Download.Clients.Soulseek;
using NzbDrone.Plugin.Sleezer.Download.Clients.Soulseek.Models;
using Xunit;

namespace Sleezer.Tests;

// Covers the v1.11.3 regression found in the 2026-07-31 live audit: the
// release-derived batch destination was in-memory only, so a Lidarr restart
// mid-download left the item resolving to the PEER's source-directory name
// ("FLAC (24bit-96kHz)") while slskd had written to the batch destination
// ("Pantera - Reinventing the Steel"). The vanished-files guard then failed a
// perfectly healthy download.
public class SlskdDestinationRecoveryTests
{
    private static SlskdDownloadItem NewItem(params string[] filenames)
    {
        string source = "[" + string.Join(",", filenames.Select(f =>
            $"{{\"Filename\":{JsonSerializer.Serialize(f)},\"Size\":1000}}")) + "]";
        return new SlskdDownloadItem(new ReleaseInfo { Source = source, Title = "t", DownloadUrl = "u" });
    }

    private const string TransferJson = """
    {
      "batchId": "509d1c1b-9ba0-4ce4-b3fd-dd4d7c361a34",
      "id": "2fb7faec-1f94-4f40-8155-ce8ad67713c0",
      "username": "statiic",
      "direction": "Download",
      "filename": "media\\Pantera\\FLAC (24bit-96kHz)\\CD 01\\01 - Hellbound.flac",
      "size": 65485844,
      "state": "Completed, Succeeded"
    }
    """;

    [Fact]
    public void Transfer_records_carry_the_batch_id()
    {
        SlskdDownloadFile? file = SlskdDownloadFile.ParseSingle(JsonDocument.Parse(TransferJson).RootElement);

        Assert.NotNull(file);
        Assert.Equal("509d1c1b-9ba0-4ce4-b3fd-dd4d7c361a34", file!.BatchId);
    }

    [Fact]
    public void Every_file_in_a_batch_reports_the_same_batch_id()
    {
        string json = $"[{TransferJson},{TransferJson}]";
        List<SlskdDownloadFile> files = SlskdDownloadFile.GetFiles(JsonDocument.Parse(json).RootElement).ToList();

        Assert.Equal(2, files.Count);
        Assert.Single(files.Select(f => f.BatchId).Distinct());
        Assert.Equal("509d1c1b-9ba0-4ce4-b3fd-dd4d7c361a34",
            files.Select(f => f.BatchId).FirstOrDefault(id => !string.IsNullOrEmpty(id)));
    }

    [Fact]
    public void A_transfer_without_a_batch_id_parses_as_null()
    {
        SlskdDownloadFile? file = SlskdDownloadFile.ParseSingle(
            JsonDocument.Parse("""{"id":"x","filename":"a\\b.flac","size":1}""").RootElement);

        Assert.NotNull(file);
        Assert.Null(file!.BatchId);
    }

    [Fact]
    public void Without_a_known_subdirectory_a_multi_disc_item_resolves_to_the_peer_source_directory()
    {
        SlskdDownloadItem item = NewItem(
            @"@@x\media\Pantera\FLAC (24bit-96kHz)\CD 01\01 - Hellbound.flac",
            @"@@x\media\Pantera\FLAC (24bit-96kHz)\CD 02\01 - Avoid the Light.flac");

        Assert.True(item.IsMultiDirectory);
        Assert.Equal(
            Path.Combine("/downloads", "FLAC (24bit-96kHz)"),
            item.GetFullFolderPath(new NzbDrone.Common.Disk.OsPath("/downloads")).FullPath);
    }

    // Not the album name: a folder of that name can belong to another grab.
    [Fact]
    public void Without_a_known_subdirectory_a_sibling_disc_item_resolves_to_its_own_id()
    {
        SlskdDownloadItem item = NewItem(
            @"@@x\media\Moonward\Glass Harbour (CD1)\01 - Lantern Song.flac",
            @"@@x\media\Moonward\Glass Harbour (CD2)\01 - Saltmarsh.flac");

        Assert.True(item.IsMultiDirectory);
        Assert.Equal(
            Path.Combine("/downloads", item.ID),
            item.GetFullFolderPath(new NzbDrone.Common.Disk.OsPath("/downloads")).FullPath);
    }

    // Not the album name: that path can be another grab's directory, and events match on it.
    [Fact]
    public void A_sibling_disc_item_reports_a_directory_it_downloads_from()
    {
        const string Disc1 = @"@@x\media\Moonward\Glass Harbour (CD1)\01 - Lantern Song.flac";
        const string Disc2 = @"@@x\media\Moonward\Glass Harbour (CD2)\01 - Saltmarsh.flac";
        SlskdDownloadItem item = NewItem(Disc1, Disc2);

        item.SlskdDownloadDirectory = new SlskdDownloadDirectory(@"@@x\media\Moonward\Glass Harbour (CD1)", 1, [CompletedFile(Disc1, null)]);
        item.SlskdDownloadDirectory = new SlskdDownloadDirectory(@"@@x\media\Moonward\Glass Harbour (CD2)", 1, [CompletedFile(Disc2, null)]);

        Assert.Equal(@"@@x\media\Moonward\Glass Harbour (CD1)", item.SlskdDownloadDirectory!.Directory);
        Assert.Equal(2, item.SlskdDownloadDirectory.Files!.Count);
    }

    private static SlskdDownloadFile CompletedFile(string filename, string? batchId, string state = "Completed, Succeeded") => new(
        Id: "id", Username: "peer", Direction: "Download", Filename: filename, Size: 1000, StartOffset: 0,
        State: state, RequestedAt: DateTime.UtcNow, EnqueuedAt: DateTime.UtcNow, StartedAt: DateTime.UtcNow,
        BytesTransferred: 1000, AverageSpeed: 0, BytesRemaining: 0, ElapsedTime: TimeSpan.Zero, PercentComplete: 100,
        RemainingTime: TimeSpan.Zero, EndedAt: null, BatchId: batchId);

    private const string PeerTrack = @"@@x\media\Moonward\2016 - Glass Harbour [FLAC]\01 - Lantern Song.flac";

    [Fact]
    public void A_batch_recovered_after_a_restart_resolves_to_its_destination()
    {
        SlskdDownloadItem item = NewItem(PeerTrack);
        item.ResolvedAlbum = new NzbDrone.Core.Music.Album { Title = "Glass Harbour", Artist = new NzbDrone.Core.Datastore.LazyLoaded<NzbDrone.Core.Music.Artist>(new NzbDrone.Core.Music.Artist { Name = "Moonward" }) };

        item.SlskdDownloadDirectory = new SlskdDownloadDirectory(@"@@x\media\Moonward\2016 - Glass Harbour [FLAC]", 1, [CompletedFile(PeerTrack, "batch-id")]);

        Assert.Equal(
            Path.Combine("/downloads", "Moonward - Glass Harbour"),
            item.GetFullFolderPath(new NzbDrone.Common.Disk.OsPath("/downloads")).FullPath);
    }

    // Stands in for Lidarr's database-backed artist metadata, loaded on first read.
    private sealed class FlakyMetadata(int failures) : NzbDrone.Core.Datastore.LazyLoaded<NzbDrone.Core.Music.ArtistMetadata>
    {
        private int _failures = failures;

        public override void LazyLoad()
        {
            if (IsLoaded)
                return;
            if (_failures-- > 0)
                throw new InvalidOperationException("database is locked");
            _value = new NzbDrone.Core.Music.ArtistMetadata { Name = "Moonward" };
            IsLoaded = true;
        }
    }

    [Fact]
    public void A_failed_artist_read_during_recovery_is_retried_on_the_next_poll()
    {
        SlskdDownloadItem item = NewItem(PeerTrack);
        NzbDrone.Core.Music.Artist artist = new() { Metadata = new FlakyMetadata(1) };
        item.ResolvedAlbum = new NzbDrone.Core.Music.Album { Title = "Glass Harbour", Artist = new NzbDrone.Core.Datastore.LazyLoaded<NzbDrone.Core.Music.Artist>(artist) };

        item.SlskdDownloadDirectory = new SlskdDownloadDirectory(@"@@x\media\Moonward\2016 - Glass Harbour [FLAC]", 1, [CompletedFile(PeerTrack, "batch-id")]);
        Assert.Null(item.BatchId);
        // Not taken until recovery names the folder: a finished grab's folder check waits for it.
        Assert.Null(item.SlskdDownloadDirectory);

        item.SlskdDownloadDirectory = new SlskdDownloadDirectory(@"@@x\media\Moonward\2016 - Glass Harbour [FLAC]", 1, [CompletedFile(PeerTrack, "batch-id")]);

        Assert.Equal("batch-id", item.BatchId);
        Assert.Equal("Moonward - Glass Harbour", item.EnqueueDestination);
        Assert.Equal(
            Path.Combine("/downloads", "Moonward - Glass Harbour"),
            item.GetFullFolderPath(new NzbDrone.Common.Disk.OsPath("/downloads")).FullPath);
    }

    // A failed file raises a retry, and the retry is enqueued to EnqueueDestination.
    [Fact]
    public void A_failed_file_waits_for_the_recovered_destination()
    {
        SlskdDownloadItem item = NewItem(PeerTrack);
        NzbDrone.Core.Music.Artist artist = new() { Metadata = new FlakyMetadata(1) };
        item.ResolvedAlbum = new NzbDrone.Core.Music.Album { Title = "Glass Harbour", Artist = new NzbDrone.Core.Datastore.LazyLoaded<NzbDrone.Core.Music.Artist>(artist) };
        List<string?> retryDestinations = [];
        item.FileStateChanged += (_, _) => retryDestinations.Add(item.EnqueueDestination);

        item.SlskdDownloadDirectory = new SlskdDownloadDirectory(@"@@x\media\Moonward\2016 - Glass Harbour [FLAC]", 1, [CompletedFile(PeerTrack, "batch-id", "Completed, Errored")]);
        Assert.Empty(retryDestinations);

        item.SlskdDownloadDirectory = new SlskdDownloadDirectory(@"@@x\media\Moonward\2016 - Glass Harbour [FLAC]", 1, [CompletedFile(PeerTrack, "batch-id", "Completed, Errored")]);

        Assert.Equal(["Moonward - Glass Harbour"], retryDestinations);
    }

    // Inclusive mode: a batch sleezer didn't grab may have run without a destination, so slskd used the source folder.
    [Fact]
    public void A_batch_without_the_grabs_album_keeps_the_peer_directory()
    {
        const string disc = @"@@x\share\Quiet Hours\CD 1";
        const string file = disc + @"\01 - Opening.flac";
        SlskdDownloadItem item = NewItem(file);

        item.SlskdDownloadDirectory = new SlskdDownloadDirectory(disc, 1, [CompletedFile(file, "batch-id")]);

        Assert.Equal(
            Path.Combine("/downloads", "CD 1"),
            item.GetFullFolderPath(new NzbDrone.Common.Disk.OsPath("/downloads")).FullPath);
    }

    // That folder is a guess, so the folder check can't rule this grab out of any other folder until slskd reports where it wrote.
    [Fact]
    public void A_batch_without_the_grabs_album_has_an_unknown_folder_until_slskd_reports_it()
    {
        SlskdDownloadItem item = NewItem(PeerTrack);

        item.SlskdDownloadDirectory = new SlskdDownloadDirectory(@"@@x\media\Moonward\2016 - Glass Harbour [FLAC]", 1, [CompletedFile(PeerTrack, "batch-id")]);
        Assert.True(item.FolderUnknown);

        item.ConfirmedSubdirectory = "Moonward - Glass Harbour";
        Assert.False(item.FolderUnknown);
    }

    [Fact]
    public void A_batch_with_the_grabs_album_or_from_this_session_and_a_transfer_without_a_batch_have_known_folders()
    {
        SlskdDownloadItem named = NewItem(PeerTrack);
        named.ResolvedAlbum = new NzbDrone.Core.Music.Album { Title = "Glass Harbour", Artist = new NzbDrone.Core.Datastore.LazyLoaded<NzbDrone.Core.Music.Artist>(new NzbDrone.Core.Music.Artist { Name = "Moonward" }) };
        SlskdDownloadItem enqueued = NewItem(PeerTrack);
        enqueued.BatchId = "batch-id";
        SlskdDownloadItem legacy = NewItem(PeerTrack);

        named.SlskdDownloadDirectory = new SlskdDownloadDirectory(@"@@x\media\Moonward\2016 - Glass Harbour [FLAC]", 1, [CompletedFile(PeerTrack, "batch-id")]);
        enqueued.SlskdDownloadDirectory = new SlskdDownloadDirectory(@"@@x\media\Moonward\2016 - Glass Harbour [FLAC]", 1, [CompletedFile(PeerTrack, "batch-id")]);
        legacy.SlskdDownloadDirectory = new SlskdDownloadDirectory(@"@@x\media\Moonward\2016 - Glass Harbour [FLAC]", 1, [CompletedFile(PeerTrack, null)]);

        Assert.False(named.FolderUnknown);
        Assert.False(enqueued.FolderUnknown);
        Assert.False(legacy.FolderUnknown);
    }

    // Lidarr removing a finished grab deletes its file names from the folder slskd reports later, which a guess can't rule out.
    [Fact]
    public void A_guessed_folder_is_unknown_and_puts_any_folder_its_client_reaches_in_use()
    {
        NzbDrone.Common.Disk.OsPath root = new("/downloads");
        SlskdDownloadItem guessed = NewItem(PeerTrack);
        guessed.SlskdDownloadDirectory = new SlskdDownloadDirectory(@"@@x\media\Moonward\2016 - Glass Harbour [FLAC]", 1, [CompletedFile(PeerTrack, "batch-id")]);
        SlskdDownloadItem placed = NewItem(PeerTrack);
        placed.DerivedSubdirectory = "Moonward - Glass Harbour";
        string folder = Path.Combine("/downloads", "Moonward - Glass Harbour");

        Assert.Null(SlskdLeftoverFolder.KnownFolder(guessed, root));
        Assert.Equal(folder, SlskdLeftoverFolder.KnownFolder(placed, root));
        Assert.True(SlskdLeftoverFolder.InUse(folder, [(1, root, [guessed])], _ => true));
        Assert.False(SlskdLeftoverFolder.InUse(folder, [(1, root, [])], _ => true));
        Assert.False(SlskdLeftoverFolder.InUse(folder, [(2, new NzbDrone.Common.Disk.OsPath("/elsewhere"), [guessed])], _ => true));
    }

    // Two clients can poll one slskd: client 1 re-attaches its own grab, or one whose client is gone or unrecorded, never client 2's.
    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(0, true)]
    public void A_client_re_attaches_only_its_own_grab_or_one_whose_client_is_gone(int grabClientId, bool expected)
    {
        Assert.Equal(expected, SlskdDownloadItem.IsGrabOf(grabClientId, 1, [1, 2]));
    }

    [Fact]
    public void A_client_list_missing_this_client_re_attaches_only_its_own_grabs()
    {
        Assert.True(SlskdDownloadItem.IsGrabOf(1, 1, [2]));
        Assert.False(SlskdDownloadItem.IsGrabOf(3, 1, [2]));
        Assert.False(SlskdDownloadItem.IsGrabOf(3, 1, []));
    }

    [Fact]
    public void Without_a_batch_a_single_folder_item_resolves_to_the_peer_directory()
    {
        SlskdDownloadItem item = NewItem(PeerTrack);
        item.ResolvedAlbum = new NzbDrone.Core.Music.Album { Title = "Glass Harbour", Artist = new NzbDrone.Core.Datastore.LazyLoaded<NzbDrone.Core.Music.Artist>(new NzbDrone.Core.Music.Artist { Name = "Moonward" }) };

        item.SlskdDownloadDirectory = new SlskdDownloadDirectory(@"@@x\media\Moonward\2016 - Glass Harbour [FLAC]", 1, [CompletedFile(PeerTrack, null)]);

        Assert.Equal(
            Path.Combine("/downloads", "2016 - Glass Harbour [FLAC]"),
            item.GetFullFolderPath(new NzbDrone.Common.Disk.OsPath("/downloads")).FullPath);
    }

    [Fact]
    public void A_confirmed_subdirectory_overrides_the_peer_source_directory()
    {
        SlskdDownloadItem item = NewItem(
            @"@@x\media\Pantera\FLAC (24bit-96kHz)\CD 01\01 - Hellbound.flac",
            @"@@x\media\Pantera\FLAC (24bit-96kHz)\CD 02\01 - Avoid the Light.flac");

        item.ConfirmedSubdirectory = "Pantera - Reinventing the Steel";

        Assert.Equal(
            Path.Combine("/downloads", "Pantera - Reinventing the Steel"),
            item.GetFullFolderPath(new NzbDrone.Common.Disk.OsPath("/downloads")).FullPath);
    }

    [Fact]
    public void A_lone_coincidental_match_never_wins_the_relocation()
    {
        (string, int)[] candidates = [("/downloads/Someone Elses Album", 1), ("/downloads/Unrelated", 0)];

        Assert.Null(SlskdPathResolver.SelectOwningFolder(candidates, 12));
    }

    [Fact]
    public void The_folder_holding_most_of_the_batch_wins()
    {
        (string, int)[] candidates =
        [
            ("/downloads/FLAC (24bit-96kHz)", 2),
            ("/downloads/Pantera - Reinventing the Steel", 10),
            ("/downloads/Unrelated", 0)
        ];

        Assert.Equal("/downloads/Pantera - Reinventing the Steel",
            SlskdPathResolver.SelectOwningFolder(candidates, 12));
    }

    [Theory]
    [InlineData(7, 12, "/downloads/Album")]   // a strict majority relocates
    [InlineData(6, 12, null)]                 // a 50/50 split has no unique owner
    [InlineData(5, 12, null)]
    [InlineData(1, 1, "/downloads/Album")]    // single-track release
    [InlineData(0, 0, null)]                  // nothing owned: never relocate
    public void Relocation_requires_most_of_the_batch(int matches, int owned, string? expected)
    {
        Assert.Equal(expected, SlskdPathResolver.SelectOwningFolder([("/downloads/Album", matches)], owned));
    }

    // Covers the AwaitingDiscMerge property only — the manager guard that reads
    // it lives behind IDiskProvider, which this project has no mocking for.
    [Fact]
    public void A_multi_disc_item_reports_awaiting_disc_merge_until_merged()
    {
        SlskdDownloadItem item = NewItem(
            @"@@x\media\Pantera\Album\CD 01\01 - Hellbound.flac",
            @"@@x\media\Pantera\Album\CD 02\01 - Avoid the Light.flac");

        Assert.True(item.IsMultiDirectory);
        Assert.True(item.AwaitingDiscMerge);

        // slskd pre-merged it via a batch destination, or the merge has run.
        item.DiscFoldersMerged = true;
        Assert.False(item.AwaitingDiscMerge);
    }

    [Fact]
    public void A_single_directory_item_never_awaits_a_disc_merge()
    {
        SlskdDownloadItem item = NewItem(@"@@x\media\Artist\Album\01 - One.flac");

        Assert.False(item.AwaitingDiscMerge);
    }

    [Theory]
    [InlineData("/data/downloads", "/data/downloads/Pantera - Reinventing the Steel", "Pantera - Reinventing the Steel")]
    [InlineData("/data/downloads/", "/data/downloads/Album/CD 1", "Album/CD 1")]
    [InlineData("/data/downloads", "/data/other/Album", null)]
    [InlineData("/data/downloads", "/data/downloads/../escape", null)]
    public void Relocation_relativizes_a_local_folder_against_the_local_root(string root, string folder, string? expected)
    {
        Assert.Equal(expected, SlskdPathResolver.MakeRelativeToDownloads(root, folder));
    }

    // Import destination for cue/log extras: the album folder Lidarr just wrote
    // the tracks into, derived from the imported track paths alone.
    private static string P(params string[] segments) => string.Join(Path.DirectorySeparatorChar, segments);

    [Fact]
    public void CommonParentDirectory_is_the_folder_the_tracks_share()
    {
        Assert.Equal(P("", "music", "Artist", "Album"), SlskdPathResolver.CommonParentDirectory(
            [P("", "music", "Artist", "Album", "01.flac"), P("", "music", "Artist", "Album", "02.flac")]));
    }

    [Fact]
    public void CommonParentDirectory_folds_disc_subfolders_into_the_album_folder()
    {
        Assert.Equal(P("", "music", "Album"), SlskdPathResolver.CommonParentDirectory(
            [P("", "music", "Album", "CD1", "01.flac"), P("", "music", "Album", "CD2", "01.flac")]));
    }

    [Fact]
    public void CommonParentDirectory_of_one_path_is_its_own_directory()
    {
        Assert.Equal(P("", "music", "Album"), SlskdPathResolver.CommonParentDirectory([P("", "music", "Album", "01.flac")]));
    }

    [Fact]
    public void CommonParentDirectory_is_null_without_paths()
    {
        Assert.Null(SlskdPathResolver.CommonParentDirectory([]));
    }

    [Fact]
    public void CommonParentDirectory_is_null_when_nothing_past_the_root_is_shared()
    {
        Assert.Null(SlskdPathResolver.CommonParentDirectory(
            [P("", "music", "A", "01.flac"), P("", "other", "B", "01.flac")]));
    }

    [Fact]
    public void CommonParentDirectory_is_null_for_bare_filenames()
    {
        Assert.Null(SlskdPathResolver.CommonParentDirectory(["01.flac", "02.flac"]));
    }

    [Fact]
    public void CommonParentDirectory_is_null_when_one_path_has_no_parent()
    {
        Assert.Null(SlskdPathResolver.CommonParentDirectory(
            [P("", "music", "Album", "01.flac"), "02.flac"]));
    }
}
