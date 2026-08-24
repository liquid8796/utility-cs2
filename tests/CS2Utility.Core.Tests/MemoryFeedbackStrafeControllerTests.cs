using System.Diagnostics;
using CS2Utility.Core.Models;
using CS2Utility.Core.Services.BunnyHop;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class MemoryFeedbackStrafeControllerTests
{
    [Fact]
    public void Observe_RequiresTwoFreshDistinctSamples()
    {
        var controller = CreateController();
        var first = Stopwatch.GetTimestamp();

        Assert.False(controller.Observe(true, 300d, 0d, 0d, first, first));
        Assert.False(controller.Observe(true, 300d, 0d, 0d, first, first));

        var second = first + MillisecondsToTicks(4);
        Assert.True(controller.Observe(true, 300d, 0d, 0d, second, second));
    }

    [Fact]
    public void Correct_UsesVelocityHeadingButNeverBreaksAdPairingOrCaps()
    {
        var controller = CreateController();
        var left = new MomentumStrafeStep(
            MovementKeys.Left,
            MouseDeltaX: -1,
            StraightComboPhase.LeftArc,
            OffsetX: -1,
            CompletesCycle: false,
            PredictedSpeed: 250d,
            PredictedExtremumDegrees: 4d,
            GainScale: 1d);

        var lagging = controller.Correct(left, velocityX: 300d, velocityY: 30d, viewYawDegrees: 0d);
        var leading = controller.Correct(left, velocityX: 300d, velocityY: -30d, viewYawDegrees: 0d);

        Assert.InRange(lagging.MouseDeltaX, -8, -1);
        Assert.InRange(leading.MouseDeltaX, -8, 0);
        Assert.Equal(MovementKeys.Left, lagging.Movement);
        Assert.Equal(MovementKeys.Left, leading.Movement);
    }

    [Fact]
    public void Correct_RightArcUsesMirroredRawInputSign()
    {
        var controller = CreateController();
        var right = new MomentumStrafeStep(
            MovementKeys.Right,
            MouseDeltaX: 1,
            StraightComboPhase.RightArc,
            OffsetX: 1,
            CompletesCycle: false,
            PredictedSpeed: 250d,
            PredictedExtremumDegrees: 4d,
            GainScale: 1d);

        var corrected = controller.Correct(
            right,
            velocityX: 300d,
            velocityY: -30d,
            viewYawDegrees: 0d);

        Assert.InRange(corrected.MouseDeltaX, 1, 8);
        Assert.Equal(MovementKeys.Right, corrected.Movement);
    }

    [Fact]
    public void Correct_NormalizesYawAcrossOneEightyDegreeBoundary()
    {
        var controller = CreateController();
        var left = new MomentumStrafeStep(
            MovementKeys.Left,
            MouseDeltaX: -1,
            StraightComboPhase.LeftArc,
            OffsetX: -1,
            CompletesCycle: false,
            PredictedSpeed: 250d,
            PredictedExtremumDegrees: 4d,
            GainScale: 1d);
        var headingRadians = -179d * Math.PI / 180d;

        var corrected = controller.Correct(
            left,
            velocityX: 300d * Math.Cos(headingRadians),
            velocityY: 300d * Math.Sin(headingRadians),
            viewYawDegrees: 179d);

        Assert.InRange(corrected.MouseDeltaX, -8, -1);
    }

    [Fact]
    public void Observe_InvalidOrStaleSampleDisarmsAndRequiresWarmupAgain()
    {
        var controller = CreateController();
        var first = Stopwatch.GetTimestamp();
        var second = first + MillisecondsToTicks(4);

        Assert.False(controller.Observe(true, 300d, 0d, 0d, first, first));
        Assert.True(controller.Observe(true, 300d, 0d, 0d, second, second));
        Assert.False(controller.Observe(
            true,
            300d,
            0d,
            0d,
            second,
            second + MillisecondsToTicks(60)));

        var third = second + MillisecondsToTicks(64);
        Assert.False(controller.Observe(true, 300d, 0d, 0d, third, third));
    }

    [Theory]
    [InlineData(double.NaN, 0d, 0d)]
    [InlineData(10d, 0d, 0d)]
    [InlineData(300d, 0d, 100d)]
    public void Observe_RejectsUnusableTelemetry(double velocityX, double velocityY, double viewYaw)
    {
        var controller = CreateController();
        var timestamp = Stopwatch.GetTimestamp();

        Assert.False(controller.Observe(
            true,
            velocityX,
            velocityY,
            viewYaw,
            timestamp,
            timestamp));
    }

    private static MemoryFeedbackStrafeController CreateController() => new(
        sensitivity: 1d,
        stepInterval: TimeSpan.FromMilliseconds(4),
        maximumMouseStep: 64,
        maximumYawDegreesPerSecond: 48d,
        maximumSampleAge: TimeSpan.FromMilliseconds(50));

    private static long MillisecondsToTicks(double milliseconds) => checked((long)Math.Ceiling(
        milliseconds / 1_000d * Stopwatch.Frequency));
}
