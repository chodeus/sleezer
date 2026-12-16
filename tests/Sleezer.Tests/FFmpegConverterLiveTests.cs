using NLog;
using NLog.Targets;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.Extras.Metadata;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Music;
using NzbDrone.Core.Tags;
using NzbDrone.Plugin.Sleezer.Metadata.FFmpeg;
using Sleezer.Tests.Fakes;
using Xunit;

namespace Sleezer.Tests;

// The converter as Lidarr calls it on an import, probing and converting with real ffmpeg; skips without it, except in CI.
public sealed class FFmpegConverterLiveTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sleezer-convert-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData("flac:16", ".flac", 16)]
    [InlineData("alac:16", ".m4a", 16)]
    [InlineData("alac:24", ".m4a", 24)]
    [InlineData("wav", ".wav", 24)]
    [InlineData("aiff", ".aiff", 24)]
    public void A_bit_depth_key_converts_a_24_bit_flac_with_convert_flac_off(string value, string extension, int bits)
    {
        CorruptionScannerContractTests.RequireFfmpeg();
        TrackFile file = new() { Path = Tone("24.flac", "flac", "s32") };
        Assert.Equal(24, Stream(file.Path, "bits_per_raw_sample"));

        Converter("flac:24", value).TrackMetadata(new Artist(), file);

        Assert.Equal(extension, Path.GetExtension(file.Path));
        Assert.Equal(bits, Stream(file.Path, "bits_per_raw_sample"));
        Assert.Equal(48000, Stream(file.Path, "sample_rate"));
    }

    [Fact]
    public void A_wav_or_aiff_target_leaves_a_file_whose_bit_depth_it_cant_write()
    {
        CorruptionScannerContractTests.RequireFfmpeg();
        string path = Tone("64.wav", "pcm_f64le");
        byte[] before = File.ReadAllBytes(path);
        TrackFile file = new() { Path = path };

        Converter("wav", "aiff").TrackMetadata(new Artist(), file);

        Assert.Equal(path, file.Path);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void A_cbr_ogg_target_holds_its_bitrate()
    {
        CorruptionScannerContractTests.RequireFfmpeg();
        string path = Path.Combine(_dir, "noise.flac");
        CorruptionScannerContractTests.Ffmpeg("-f", "lavfi", "-i", "anoisesrc=d=5:a=0.3:c=pink", "-ar", "48000", "-ac", "2", "-c:a", "flac", path);
        TrackFile file = new() { Path = path };

        Converter("flac", "ogg:192:cbr").TrackMetadata(new Artist(), file);

        // Pink noise at Vorbis VBR q6 comes out near 150k; pinned to 192k it lands just above, with the container's overhead.
        Assert.Equal(".ogg", Path.GetExtension(file.Path));
        Assert.InRange(Format(file.Path, "bit_rate"), 185_000, 210_000);
    }

    // OGG's default is 224k. CBR lands just above the bitrate it is held at.
    [Theory]
    [InlineData("ogg:cbr", 120_000, 145_000)]
    [InlineData("ogg:64:cbr", 55_000, 75_000)]
    public void A_lossy_target_takes_its_own_bitrate_or_a_lower_lossy_source_one(string value, int low, int high)
    {
        CorruptionScannerContractTests.RequireFfmpeg();
        TrackFile file = new() { Path = Noise("128.mp3", "libmp3lame", "128k") };

        Converter("mp3", value).TrackMetadata(new Artist(), file);

        Assert.Equal(".ogg", Path.GetExtension(file.Path));
        Assert.InRange(Format(file.Path, "bit_rate"), low, high);
    }

    [Fact]
    public void A_lossless_source_converts_at_the_target_default_whatever_its_bitrate()
    {
        CorruptionScannerContractTests.RequireFfmpeg();
        string path = Path.Combine(_dir, "tone.flac");
        CorruptionScannerContractTests.Ffmpeg("-f", "lavfi", "-i", "sine=frequency=440:duration=5", "-ar", "48000", "-c:a", "flac", "-sample_fmt", "s16", path);
        TrackFile file = new() { Path = path };
        Assert.True(Format(path, "bit_rate") < 224_000, "the tone should compress below OGG's default");

        Converter("flac", "ogg:cbr").TrackMetadata(new Artist(), file);

        Assert.Equal(".ogg", Path.GetExtension(file.Path));
        Assert.InRange(Format(file.Path, "bit_rate"), 200_000, 250_000);
    }

    // 56k rounds to the 64k step, which OGG's lowest bitrate would let through.
    [Fact]
    public void A_lossy_target_leaves_a_file_below_its_lowest_bitrate()
    {
        CorruptionScannerContractTests.RequireFfmpeg();
        string path = Noise("56.mp3", "libmp3lame", "56k");
        byte[] before = File.ReadAllBytes(path);
        TrackFile file = new() { Path = path };

        Converter("mp3", "ogg").TrackMetadata(new Artist(), file);

        Assert.Equal(path, file.Path);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    // ffprobe gives an Opus stream no bitrate. This one carries about 88k; MP3's default would land near 150k.
    [Theory]
    [InlineData("opus", "mp3")]
    [InlineData("opus>=64", "mp3:64")]
    public void An_opus_file_converts_by_the_bitrate_its_packets_carry(string key, string value)
    {
        CorruptionScannerContractTests.RequireFfmpeg();
        TrackFile file = new() { Path = Noise("128.opus", "libopus", "128k") };

        Converter(key, value).TrackMetadata(new Artist(), file);

        Assert.Equal(".mp3", Path.GetExtension(file.Path));
        Assert.InRange(Format(file.Path, "bit_rate"), 20_000, 120_000);
    }

    // The Key matches the codec inside the container, not its extension: FLAC in Ogg is flac, ALAC in MP4 is alac.
    [Theory]
    [InlineData("flac.ogg", "flac", "ogg", "mp3", ".ogg")]
    [InlineData("flac.ogg", "flac", "flac", "mp3", ".mp3")]
    [InlineData("alac.mp4", "alac", "mp4", "mp3", ".mp4")]
    [InlineData("alac.mp4", "alac", "alac", "mp3", ".mp3")]
    public void A_container_is_matched_by_the_codec_inside_it(string name, string codec, string key, string value, string extension)
    {
        CorruptionScannerContractTests.RequireFfmpeg();
        TrackFile file = new() { Path = Tone(name, codec) };

        Converter(key, value).TrackMetadata(new Artist(), file);

        Assert.Equal(extension, Path.GetExtension(file.Path));
    }

    // Speex in Ogg has a bitrate (44k) and converts, but is no codec the converter knows: it must not fall back to Vorbis.
    [Fact]
    public void A_container_whose_codec_cant_be_identified_is_left_as_it_is()
    {
        CorruptionScannerContractTests.RequireFfmpeg();
        bool speex = Tool.Run("ffmpeg", ["-hide_banner", "-encoders"]).Output.Contains(" libspeex ", StringComparison.Ordinal);
        Assert.True(speex || Environment.GetEnvironmentVariable("CI") is not "true", "ci.yml's ffmpeg encodes Speex");
        Assert.SkipUnless(speex, "this ffmpeg has no Speex encoder");
        string path = Path.Combine(_dir, "speex.ogg");
        CorruptionScannerContractTests.Ffmpeg("-f", "lavfi", "-i", "anoisesrc=d=5:a=0.3:c=pink", "-ar", "32000", "-ac", "1", "-c:a", "libspeex", "-cbr_quality", "10", path);
        byte[] before = File.ReadAllBytes(path);
        TrackFile file = new() { Path = path };

        Converter("ogg", "opus").TrackMetadata(new Artist(), file);

        Assert.Equal(path, file.Path);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    // ffprobe waits on a FIFO with no writer, as on a hung mount. An .ogg stalls on its codec, an .opus on its bitrate.
    [Theory]
    [InlineData("stall.ogg")]
    [InlineData("stall.opus")]
    public async Task A_file_whose_probe_stalls_is_left_at_the_deadline(string name)
    {
        CorruptionScannerContractTests.RequireFfmpeg();
        Assert.SkipWhen(OperatingSystem.IsWindows(), "mkfifo is a Unix tool");
        string path = Path.Combine(_dir, name);
        Assert.Equal(0, Tool.Run("mkfifo", [path]).ExitCode);
        TrackFile file = new() { Path = path };
        (Logger logger, MemoryTarget logs) = TestLogs.Capturing("converter");
        FFmpegConverter converter = Converter("opus", "mp3", logger);
        converter.ProbeTimeout = TimeSpan.FromSeconds(2);
        CancellationToken cancel = TestContext.Current.CancellationToken;

        // Without the deadline this times out: the import would wait on ffprobe for good.
        await Task.Run(() => converter.TrackMetadata(new Artist(), file), cancel).WaitAsync(TimeSpan.FromSeconds(60), cancel);

        Assert.Equal(path, file.Path);
        Assert.Contains(logs.Logs, line => line.StartsWith("Warn|Not converting ", StringComparison.Ordinal) && line.EndsWith(": probing it took over 2s", StringComparison.Ordinal));
    }

    // Six hours of silence is a small file that takes ffmpeg about a minute to encode: the 20 s wait fails unless the encode is stopped.
    [Fact]
    public async Task A_conversion_past_its_deadline_is_stopped_and_the_file_left_as_it_is()
    {
        CorruptionScannerContractTests.RequireFfmpeg();
        string path = Path.Combine(_dir, "long.flac");
        CorruptionScannerContractTests.Ffmpeg("-f", "lavfi", "-i", "anullsrc=r=48000:cl=mono", "-t", "21600", "-c:a", "flac", path);
        byte[] before = File.ReadAllBytes(path);
        TrackFile file = new() { Path = path };
        (Logger logger, MemoryTarget logs) = TestLogs.Capturing("converter");
        FFmpegConverter converter = Converter("flac", "mp3", logger);
        converter.ConversionTimeout = _ => TimeSpan.FromSeconds(2);
        CancellationToken cancel = TestContext.Current.CancellationToken;

        await Task.Run(() => converter.TrackMetadata(new Artist(), file), cancel).WaitAsync(TimeSpan.FromSeconds(20), cancel);

        Assert.Equal(path, file.Path);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal([path], Directory.GetFiles(_dir));
        Assert.Contains(logs.Logs, line => line.StartsWith("Warn|Not converting ", StringComparison.Ordinal) && line.Contains(path, StringComparison.Ordinal)
            && line.EndsWith(": converting it took over 00:00:02, so it was stopped", StringComparison.Ordinal));
    }

    // A lossless file's length comes from its own probe, a lossy one's from the media info.
    [Theory]
    [InlineData("flac", "wav")]
    [InlineData("mp3", "ogg:cbr")]
    public void The_deadline_is_taken_from_the_files_length(string key, string value)
    {
        CorruptionScannerContractTests.RequireFfmpeg();
        string path = Path.Combine(_dir, "five." + key);
        CorruptionScannerContractTests.Ffmpeg("-f", "lavfi", "-i", "sine=frequency=440:duration=5", "-ar", "48000", "-b:a", "128k", path);
        TrackFile file = new() { Path = path };
        FFmpegConverter converter = Converter(key, value);
        List<TimeSpan?> lengths = [];
        converter.ConversionTimeout = length =>
        {
            lengths.Add(length);
            return FFmpegConverter.ConversionDeadline(length);
        };

        converter.TrackMetadata(new Artist(), file);

        Assert.NotEqual(path, file.Path);
        TimeSpan probed = Assert.Single(lengths) ?? throw new InvalidOperationException("no length was probed");
        Assert.InRange(probed.TotalSeconds, 4.9, 5.2);
    }

    [Theory]
    [InlineData(180.0, 16.0)]
    [InlineData(3600.0, 130.0)]
    [InlineData(0.0, 130.0)]
    [InlineData(null, 130.0)]
    [InlineData(1e9, 1450.0)]
    public void A_conversion_gets_ten_minutes_and_twice_the_files_length(double? seconds, double minutes)
    {
        TimeSpan? length = seconds is double s ? TimeSpan.FromSeconds(s) : null;

        Assert.Equal(TimeSpan.FromMinutes(minutes), FFmpegConverter.ConversionDeadline(length));
    }

    [Theory]
    [InlineData("5.000000", 5.0)]
    [InlineData("1e300", 43200.0)]
    [InlineData("N/A", null)]
    [InlineData("0.000000", null)]
    [InlineData(null, null)]
    public void A_probed_length_is_read_in_seconds_and_one_over_12_hours_counts_as_12(string? output, double? seconds)
    {
        Assert.Equal(seconds is double s ? TimeSpan.FromSeconds(s) : null, FFmpegConverter.LengthOf(output));
    }

    [Fact]
    public void A_bit_depth_key_leaves_a_16_bit_flac_as_it_is()
    {
        CorruptionScannerContractTests.RequireFfmpeg();
        string path = Tone("16.flac", "flac", "s16");
        byte[] before = File.ReadAllBytes(path);
        TrackFile file = new() { Path = path };

        Converter("flac:24", "flac:16").TrackMetadata(new Artist(), file);

        Assert.Equal(path, file.Path);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("flac:24:>48000", "flac:16:44100", 16, 44100)]
    [InlineData("flac:>48000", "flac:44100", 24, 44100)]
    [InlineData("flac", "flac:48000", 24, 48000)]
    public void A_sample_rate_value_resamples_a_96_khz_flac_and_keeps_an_unnamed_bit_depth(string key, string value, int bits, int rate)
    {
        CorruptionScannerContractTests.RequireFfmpeg();
        TrackFile file = new() { Path = Tone("96.flac", "flac", "s32", 96000) };

        Converter(key, value).TrackMetadata(new Artist(), file);

        Assert.Equal(".flac", Path.GetExtension(file.Path));
        Assert.Equal(bits, Stream(file.Path, "bits_per_raw_sample"));
        Assert.Equal(rate, Stream(file.Path, "sample_rate"));
    }

    // 48 kHz caps at the file's 44.1, which it already is: nothing to convert, so the file isn't rewritten.
    [Fact]
    public void A_sample_rate_above_the_files_own_leaves_it_as_it_is()
    {
        CorruptionScannerContractTests.RequireFfmpeg();
        string path = Tone("44.flac", "flac", "s16", 44100);
        byte[] before = File.ReadAllBytes(path);
        File.SetLastWriteTimeUtc(path, Pinned);
        TrackFile file = new() { Path = path };

        Converter("flac", "flac:48000").TrackMetadata(new Artist(), file);

        Assert.Equal(path, file.Path);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(Pinned, File.GetLastWriteTimeUtc(path));
    }

    // A format tag beats the custom rule; no-conversion beats both from any place among the tags; other tags leave it to the rule.
    [Theory]
    [InlineData(new[] { "favourite", "wav" }, ".wav", 96000)]
    [InlineData(new[] { "wav", "no-conversion" }, ".flac", 96000)]
    [InlineData(new[] { "favourite" }, ".flac", 44100)]
    public void An_artist_tag_beats_the_custom_rules_and_no_conversion_beats_every_tag(string[] tags, string extension, int rate)
    {
        CorruptionScannerContractTests.RequireFfmpeg();
        FakeTagService tagService = new(tags);
        Artist artist = new() { Tags = tagService.Ids };
        TrackFile file = new() { Path = Tone("96.flac", "flac", "s32", 96000), Artist = new LazyLoaded<Artist>(artist) };

        Converter("flac", "flac:16:44100", tags: tagService).TrackMetadata(artist, file);

        Assert.Equal(extension, Path.GetExtension(file.Path));
        Assert.Equal(rate, Stream(file.Path, "sample_rate"));
    }

    // Nothing to change: the file isn't rewritten, whether or not the rule names a sample rate.
    [Theory]
    [InlineData("flac:16")]
    [InlineData("flac:16:44100")]
    public void A_lossless_rule_that_changes_nothing_leaves_the_file_as_it_is(string value)
    {
        CorruptionScannerContractTests.RequireFfmpeg();
        string path = Tone("44.flac", "flac", "s16", 44100);
        byte[] before = File.ReadAllBytes(path);
        File.SetLastWriteTimeUtc(path, Pinned);
        TrackFile file = new() { Path = path };

        Converter("flac", value).TrackMetadata(new Artist(), file);

        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(Pinned, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void A_rule_at_the_files_own_sample_rate_still_lowers_its_bit_depth()
    {
        CorruptionScannerContractTests.RequireFfmpeg();
        TrackFile file = new() { Path = Tone("24-44.flac", "flac", "s32", 44100) };

        Converter("flac:24", "flac:16:44100").TrackMetadata(new Artist(), file);

        Assert.Equal(16, Stream(file.Path, "bits_per_raw_sample"));
        Assert.Equal(44100, Stream(file.Path, "sample_rate"));
    }

    [Fact]
    public void A_rule_at_the_files_own_sample_rate_still_changes_its_format()
    {
        CorruptionScannerContractTests.RequireFfmpeg();
        TrackFile file = new() { Path = Tone("16-44.flac", "flac", "s16", 44100) };

        Converter("flac", "wav:44100").TrackMetadata(new Artist(), file);

        Assert.Equal(".wav", Path.GetExtension(file.Path));
        Assert.Equal(44100, Stream(file.Path, "sample_rate"));
    }

    // A re-encode at the same settings can be byte-identical: a rewrite still moves the time.
    private static readonly DateTime Pinned = new(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    // Only a custom rule: the Convert toggles stay off, so the rule alone decides.
    private static FFmpegConverter Converter(string key, string value, Logger? logger = null, ITagService? tags = null) => new(
        logger ?? LogManager.GetLogger(nameof(FFmpegConverterLiveTests)),
        new Lazy<ITagService>(() => tags ?? throw new InvalidOperationException("the artist has no tags")),
        new Lazy<IMediaFileService>(() => throw new InvalidOperationException("an import's file is not saved yet")))
    {
        Definition = new MetadataDefinition { Settings = new FFmpegSettings { CustomConversion = [new(key, value)] } }
    };

    // 48 kHz by default, so a conversion that resamples to 44.1 kHz shows.
    private string Tone(string name, string codec, string? sampleFormat = null, int rate = 48000)
    {
        string path = Path.Combine(_dir, name);
        string[] format = sampleFormat == null ? [] : ["-sample_fmt", sampleFormat];
        CorruptionScannerContractTests.Ffmpeg(["-f", "lavfi", "-i", "sine=frequency=440:duration=0.5", "-ar", rate.ToString(System.Globalization.CultureInfo.InvariantCulture), "-c:a", codec, .. format, path]);
        return path;
    }

    // 48 kHz, the rate Opus encodes at.
    private string Noise(string name, string codec, string bitrate)
    {
        string path = Path.Combine(_dir, name);
        CorruptionScannerContractTests.Ffmpeg("-f", "lavfi", "-i", "anoisesrc=d=5:a=0.3:c=pink", "-ar", "48000", "-ac", "2", "-c:a", codec, "-b:a", bitrate, path);
        return path;
    }

    private static int Stream(string path, string entry) => Probe(path, "stream=" + entry);

    private static int Format(string path, string entry) => Probe(path, "format=" + entry);

    private static int Probe(string path, string entry)
    {
        string output = Tool.Run("ffprobe", ["-v", "error", "-select_streams", "a:0", "-show_entries", entry, "-of", "default=nw=1:nk=1", path]).Output.Trim();
        return int.TryParse(output, out int value) ? value : throw new InvalidOperationException($"ffprobe read no {entry} from {path}: '{output}'");
    }
}
