using System.Diagnostics;
using Xunit;

namespace Sleezer.Tests;

public class ToolTests
{
    [Fact]
    public void A_tool_still_running_at_its_deadline_is_killed_and_fails()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sleep is a Unix tool");
        Stopwatch sw = Stopwatch.StartNew();

        Assert.Throws<TimeoutException>(() => Tool.Run("sleep", ["30"], timeoutSeconds: 1));

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"took {sw.Elapsed}");
    }
}
