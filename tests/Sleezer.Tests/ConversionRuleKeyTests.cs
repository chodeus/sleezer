using System.Text.RegularExpressions;
using NzbDrone.Plugin.Sleezer.Core.Utilities;
using NzbDrone.Plugin.Sleezer.Metadata.FFmpeg;
using Xunit;

namespace Sleezer.Tests;

// A rule's Key, parsed as the settings save it and matched as the converter matches it; and the README's example rules.
public partial class ConversionRuleKeyTests
{
    private static ConversionRule Saved(string key, string value = "flac:16")
    {
        Assert.True(RuleParser.TryParseRule(key, value, out ConversionRule rule), $"'{key}' -> '{value}' was refused");
        return rule;
    }

    [Theory]
    [InlineData("flac:24", 24, true)]
    [InlineData("flac:24", 16, false)]
    [InlineData("flac:24", null, false)]
    [InlineData("FLAC:24", 24, true)]
    [InlineData("flac>16", 24, true)]
    [InlineData("flac>16", 16, false)]
    [InlineData("flac!=16", 24, true)]
    [InlineData("wav<=16", 16, true)]
    [InlineData("wav<=16", 24, false)]
    [InlineData("flac", null, true)]
    public void A_lossless_key_filters_on_bit_depth(string key, int? bitDepth, bool matches)
    {
        AudioFormat format = key.StartsWith("wav") ? AudioFormat.WAV : AudioFormat.FLAC;
        Assert.Equal(matches, Saved(key).Matches(format, 1411, bitDepth));
    }

    // Filters after the format match when any one does; from 8000 up a value is a sample rate, for lossy files too.
    [Theory]
    [InlineData("flac:24:>48000", AudioFormat.FLAC, 24, 44100, true)]
    [InlineData("flac:24:>48000", AudioFormat.FLAC, 16, 96000, true)]
    [InlineData("flac:24:>48000", AudioFormat.FLAC, 16, 48000, false)]
    [InlineData("flac:>48000", AudioFormat.FLAC, 24, 44100, false)]
    [InlineData("flac:>48000", AudioFormat.FLAC, 24, null, false)]
    [InlineData("flac>=88200", AudioFormat.FLAC, 16, 88200, true)]
    [InlineData("flac:=24", AudioFormat.FLAC, 24, 44100, true)]
    [InlineData("mp3:>44100", AudioFormat.MP3, null, 48000, true)]
    [InlineData("mp3:>44100", AudioFormat.MP3, null, 44100, false)]
    public void A_key_filters_on_any_of_its_bit_depth_bitrate_and_sample_rate_filters(string key, AudioFormat format, int? bitDepth, int? sampleRate, bool matches)
    {
        Assert.Equal(matches, Saved(key).Matches(format, 320, bitDepth, sampleRate));
    }

    // Lidarr keeps a tag's label lowercased: a whole rule fits, and a format tag or no-conversion covers every file.
    [Theory]
    [InlineData("flac:24:>48000->flac:16:44100", AudioFormat.FLAC, 24, true)]
    [InlineData("flac:24:>48000->flac:16:44100", AudioFormat.FLAC, 16, false)]
    [InlineData("mp3-320", AudioFormat.WAV, 16, true)]
    [InlineData("no-conversion", AudioFormat.MP3, null, true)]
    public void An_artist_tag_is_a_rule_whose_key_fits_its_files(string label, AudioFormat format, int? bitDepth, bool matches)
    {
        Assert.True(RuleParser.TryParseArtistTag(label, out ConversionRule rule));
        Assert.True(rule.IsArtistRule);
        Assert.Equal(matches, rule.Matches(format, 320, bitDepth, 44100));
    }

    [Theory]
    [InlineData("flac:24->")]
    [InlineData("->flac:16")]
    [InlineData("flac:24->flac:16:44000")]
    public void An_artist_tag_holding_a_malformed_rule_is_no_rule(string label)
    {
        Assert.False(RuleParser.TryParseArtistTag(label, out _));
    }

    [Fact]
    public void A_lossless_filter_ignores_the_bitrate()
    {
        Assert.False(Saved("flac>16").Matches(AudioFormat.FLAC, 900, 16));
    }

    [Theory]
    [InlineData("mp3:320", 320, true)]
    [InlineData("mp3:320", 256, false)]
    [InlineData("mp3>=256", 256, true)]
    [InlineData("mp3>=256", 192, false)]
    [InlineData("mp3>=256", null, false)]
    public void A_lossy_key_filters_on_bitrate_and_ignores_bit_depth(string key, int? bitrate, bool matches)
    {
        Assert.Equal(matches, Saved(key, "opus:128").Matches(AudioFormat.MP3, bitrate, 24));
    }

    [Theory]
    [InlineData("ogg", AudioFormat.Vorbis)]
    [InlineData("mp4", AudioFormat.AAC)]
    [InlineData("m4a", AudioFormat.AAC)]
    [InlineData("aif", AudioFormat.AIFF)]
    public void A_container_key_matches_the_format_the_converter_detects(string key, AudioFormat detected)
    {
        Assert.True(Saved(key, "mp3:128").Matches(detected, 256, null));
    }

    [Fact]
    public void An_ogg_key_filters_on_bitrate()
    {
        ConversionRule rule = Saved("ogg>=192", "mp3:192");
        Assert.True(rule.Matches(AudioFormat.Vorbis, 192, null));
        Assert.False(rule.Matches(AudioFormat.Vorbis, 160, null));
    }

    [Fact]
    public void A_key_names_one_format()
    {
        Assert.False(Saved("flac:24").Matches(AudioFormat.WAV, null, 24));
    }

    [Theory]
    [InlineData("lossless:24")]
    [InlineData("all>16")]
    [InlineData("lossy>=256")]
    [InlineData("flac::24")]
    [InlineData("flac:")]
    [InlineData("flac:24:")]
    [InlineData("lossless:>48000")]
    [InlineData("flac24")]
    [InlineData("unknown")]
    [InlineData("5")]
    public void A_filter_on_a_group_or_a_malformed_or_unknown_key_is_refused(string key)
    {
        Assert.False(RuleParser.TryParseRule(key, "flac:16", out _));
    }

    [Fact]
    public void A_lossless_key_filtering_past_any_bit_depth_is_refused()
    {
        Assert.False(RuleParser.TryParseRule("flac>=900", "mp3:320", out _));
        Assert.False(RuleParser.TryParseRule("flac:24:>=900", "mp3:320", out _));
    }

    [Fact]
    public void Every_example_rule_in_the_readme_can_be_saved()
    {
        string readme = File.ReadAllText(Path.Combine(RepoPaths.Root(), "README.md"));
        string section = readme[readme.IndexOf("#### Custom Conversion Rules", StringComparison.Ordinal)..];
        section = section[..section.IndexOf("**What you can put in the Key:**", StringComparison.Ordinal)];
        List<Match> rows = ExampleRowRegex().Matches(section).ToList();

        Assert.NotEmpty(rows);
        Assert.All(rows, row => Saved(row.Groups["key"].Value, row.Groups["value"].Value));
    }

    [GeneratedRegex(@"^\| `(?<key>[^`]+)` \| `(?<value>[^`]+)` \|", RegexOptions.Multiline)]
    private static partial Regex ExampleRowRegex();
}
