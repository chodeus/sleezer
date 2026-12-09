using FluentValidation;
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
    public void A_lossy_file_can_become_ogg_but_not_lossless(string key, string value, bool saves)
    {
        FFmpegSettings settings = new() { CustomConversion = [new(key, value)] };

        // Only the rules: the FFmpeg Path check installs ffmpeg when it is missing.
        Assert.Equal(saves, new FFmpegSettingsValidator().Validate(settings, o => o.IncludeProperties(x => x.CustomConversion)).IsValid);
    }
}
