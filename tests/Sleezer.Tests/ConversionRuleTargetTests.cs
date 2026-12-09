using FluentValidation;
using FluentValidation.Results;
using NzbDrone.Plugin.Sleezer.Core.Utilities;
using NzbDrone.Plugin.Sleezer.Metadata.FFmpeg;
using Xunit;

namespace Sleezer.Tests;

// A rule's Value, parsed and validated as the settings save it.
public class ConversionRuleTargetTests
{
    [Theory]
    [InlineData("flac:16", true)]
    [InlineData("flac:32", false)]
    [InlineData("wav:24", true)]
    [InlineData("aiff:32", true)]
    [InlineData("alac:16", true)]
    [InlineData("alac:24", true)]
    [InlineData("alac:32", false)]
    [InlineData("flac:20", false)]
    public void A_bit_depth_value_saves_only_where_the_conversion_writes_it(string value, bool saves)
    {
        Assert.Equal(saves, RuleParser.TryParseRule("flac", value, out _));
    }

    [Theory]
    [InlineData("ogg:192", AudioFormat.OGG, false)]
    [InlineData("vorbis:192", AudioFormat.Vorbis, false)]
    [InlineData("ogg:192:cbr", AudioFormat.OGG, true)]
    public void A_vorbis_target_takes_a_bitrate_and_cbr(string value, AudioFormat format, bool cbr)
    {
        Assert.True(RuleParser.TryParseRule("flac", value, out ConversionRule rule));
        Assert.Equal(format, rule.TargetFormat);
        Assert.Equal(192, rule.TargetBitrate);
        Assert.Equal(cbr, rule.UseCBR);
    }

    [Theory]
    [InlineData("mp3", "ogg", true)]
    [InlineData("mp3", "ogg:192", true)]
    [InlineData("aac", "vorbis:128:cbr", true)]
    [InlineData("mp3", "flac", false)]
    [InlineData("lossy", "flac", false)]
    public void A_lossy_file_can_become_ogg_but_not_lossless(string key, string value, bool saves)
    {
        Assert.Equal(saves, Errors(key, value).Count == 0);
    }

    [Theory]
    [InlineData("flac", "flac:32")]
    [InlineData("flac", "alac:32")]
    [InlineData("flac", "mp3:500")]
    [InlineData("flac", "flac:16:cbr")]
    [InlineData("mp3", "flac")]
    [InlineData("lossy", "flac")]
    public void A_refused_rule_is_named_in_the_only_message_shown(string key, string value)
    {
        ValidationFailure error = Assert.Single(Errors(key, value));
        Assert.StartsWith($"The rule '{key} -> {value}' can't be saved", error.ErrorMessage);
    }

    [Fact]
    public void A_refused_rule_after_a_good_one_is_the_one_named()
    {
        FFmpegSettings settings = new() { CustomConversion = [new("flac", "mp3:320"), new("aac", "flac")] };
        ValidationFailure error = Assert.Single(new FFmpegSettingsValidator().Validate(settings, o => o.IncludeProperties(x => x.CustomConversion)).Errors);
        Assert.StartsWith("The rule 'aac -> flac' can't be saved", error.ErrorMessage);
    }

    // Only the rules: the FFmpeg Path check installs ffmpeg when it is missing.
    private static IList<ValidationFailure> Errors(string key, string value) =>
        new FFmpegSettingsValidator().Validate(new FFmpegSettings { CustomConversion = [new(key, value)] }, o => o.IncludeProperties(x => x.CustomConversion)).Errors;
}
