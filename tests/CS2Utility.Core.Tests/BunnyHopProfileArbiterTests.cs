using CS2Utility.Core.Models;
using CS2Utility.Core.Services.BunnyHop;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class BunnyHopProfileArbiterTests
{
    [Fact]
    public void Observe_LatestRisingEdgeWinsAndReleaseFallsBackToOlderHeldKey()
    {
        var profiles = new[]
        {
            Profile(BunnyHopActivationKey.Mouse4),
            Profile(BunnyHopActivationKey.Mouse5),
        };
        var arbiter = new BunnyHopProfileArbiter(profiles);
        var down = new HashSet<BunnyHopActivationKey>();

        Assert.Null(Observe().ProfileIndex);

        down.Add(BunnyHopActivationKey.Mouse4);
        Assert.Equal(0, Observe().ProfileIndex);
        Assert.Equal(0, Observe().ProfileIndex); // giữ phím không tự tăng ưu tiên

        down.Add(BunnyHopActivationKey.Mouse5);
        Assert.Equal(1, Observe().ProfileIndex);

        down.Remove(BunnyHopActivationKey.Mouse5);
        Assert.Equal(0, Observe().ProfileIndex);

        BunnyHopProfileArbitrationResult Observe() =>
            arbiter.Observe(true, down.Contains);
    }

    [Fact]
    public void Observe_SamePollRisingEdgesUseFirstProfileAsDeterministicTieBreak()
    {
        var profiles = new[]
        {
            Profile(BunnyHopActivationKey.Mouse4),
            Profile(BunnyHopActivationKey.Mouse5),
            Profile(BunnyHopActivationKey.C),
        };
        var arbiter = new BunnyHopProfileArbiter(profiles);
        var down = new HashSet<BunnyHopActivationKey>
        {
            BunnyHopActivationKey.Mouse4,
            BunnyHopActivationKey.Mouse5,
            BunnyHopActivationKey.C,
        };

        var result = arbiter.Observe(true, down.Contains);

        Assert.Equal(0, result.ProfileIndex);
        down.Remove(BunnyHopActivationKey.Mouse4);
        Assert.Equal(1, arbiter.Observe(true, down.Contains).ProfileIndex);
    }

    [Fact]
    public void Observe_FocusLossRequiresReleaseAndFreshPressForEachHeldKey()
    {
        var profiles = new[]
        {
            Profile(BunnyHopActivationKey.Mouse4),
            Profile(BunnyHopActivationKey.Mouse5),
        };
        var arbiter = new BunnyHopProfileArbiter(profiles);
        var down = new HashSet<BunnyHopActivationKey> { BunnyHopActivationKey.Mouse4 };

        Assert.Equal(0, arbiter.Observe(true, down.Contains).ProfileIndex);

        var outside = arbiter.Observe(false, down.Contains);
        Assert.Null(outside.ProfileIndex);
        Assert.True(outside.RequiresRearm);

        // Mouse5 được nhấn mới trong game vẫn chạy dù Mouse4 còn latch riêng.
        down.Add(BunnyHopActivationKey.Mouse5);
        var foreground = arbiter.Observe(true, down.Contains);
        Assert.Equal(1, foreground.ProfileIndex);
        Assert.True(foreground.RequiresRearm);

        down.Remove(BunnyHopActivationKey.Mouse4);
        Assert.Equal(1, arbiter.Observe(true, down.Contains).ProfileIndex);
        down.Add(BunnyHopActivationKey.Mouse4);
        Assert.Equal(0, arbiter.Observe(true, down.Contains).ProfileIndex);
    }

    private static BunnyHopComboProfile Profile(BunnyHopActivationKey key) => new()
    {
        Id = Guid.NewGuid(),
        Name = key.ToString(),
        ActivationKey = key,
    };
}
