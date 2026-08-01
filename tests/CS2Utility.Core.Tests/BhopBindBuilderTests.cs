using CS2Utility.Core.Models;
using CS2Utility.Core.Services;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class BhopBindBuilderTests
{
    [Fact]
    public void Build_Default_BindsWheelAndSpace()
    {
        var lines = BhopBindBuilder.Build(new BhopConfig());

        Assert.Contains("bind \"mwheeldown\" \"+jump\"", lines);
        Assert.Contains("bind \"mwheelup\" \"+jump\"", lines);
        Assert.Contains("bind \"space\" \"+jump\"", lines);
    }

    [Fact]
    public void Build_ExtraKey_IsLowercased()
    {
        var lines = BhopBindBuilder.Build(new BhopConfig { ExtraJumpKey = "MOUSE4" });

        Assert.Contains("bind \"mouse4\" \"+jump\"", lines);
    }

    [Fact]
    public void Build_AllDisabled_OnlyComment()
    {
        var config = new BhopConfig
        {
            BindMouseWheelUp = false,
            BindMouseWheelDown = false,
            KeepSpaceJump = false,
        };

        var lines = BhopBindBuilder.Build(config);

        Assert.Single(lines);
        Assert.StartsWith("//", lines[0]);
    }

    [Fact]
    public void TrainingStages_UseServerSideCvarsOnly()
    {
        var stages = new BhopTrainingProvider().GetStages();

        Assert.Equal(3, stages.Count);
        Assert.Contains(stages[0].Lines, l => l == "sv_autobunnyhopping 1");
        // Không giai đoạn nào được phép sinh lệnh automation phía client.
        Assert.DoesNotContain(stages.SelectMany(s => s.Lines), l => l.Contains("+jump"));
    }

    [Fact]
    public void TrainingStages_ExecCommand_DropsCfgExtension()
    {
        var stages = new BhopTrainingProvider().GetStages();

        Assert.All(stages, s => Assert.StartsWith("exec ", s.ExecCommand));
        Assert.All(stages, s => Assert.DoesNotContain(".cfg", s.ExecCommand));
    }
}
