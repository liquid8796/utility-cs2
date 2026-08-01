using CS2Utility.Core.Models;
using CS2Utility.Core.Services;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class BhopScriptTests
{
    [Fact]
    public void BuildBindLines_Default_BindsWheelAndSpace()
    {
        var lines = BhopScript.BuildBindLines(new BhopConfig());

        Assert.Contains("bind \"mwheeldown\" \"+jump\"", lines);
        Assert.Contains("bind \"mwheelup\" \"+jump\"", lines);
        Assert.Contains("bind \"space\" \"+jump\"", lines);
    }

    [Fact]
    public void BuildBindLines_ExtraKey_IsLowercased()
    {
        var lines = BhopScript.BuildBindLines(new BhopConfig { ExtraJumpKey = "MOUSE4" });

        Assert.Contains("bind \"mouse4\" \"+jump\"", lines);
    }

    [Fact]
    public void BuildBindLines_AllDisabled_OnlyComment()
    {
        var config = new BhopConfig
        {
            BindMouseWheelUp = false,
            BindMouseWheelDown = false,
            KeepSpaceJump = false,
        };

        var lines = BhopScript.BuildBindLines(config);

        Assert.Single(lines);
        Assert.StartsWith("//", lines[0]);
    }

    [Fact]
    public void BuildPracticeConfig_ContainsServerSideCvarsOnly()
    {
        var lines = BhopScript.BuildPracticeConfig();

        Assert.Contains("sv_autobunnyhopping true", lines);
        Assert.Contains("sv_cheats true", lines);
        // Không được sinh bất kỳ lệnh automation phía client nào
        Assert.DoesNotContain(lines, l => l.Contains("+jump"));
    }
}
