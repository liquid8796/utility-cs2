using CS2Utility.Core.Models;
using CS2Utility.Core.Services.BunnyHop;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class MomentumStrafePlannerTests
{
    [Fact]
    public void Defaults_UseOneSlowClosedArcAndMeasuredYawRate()
    {
        var options = new BunnyHopOptions();

        Assert.Equal(TimeSpan.FromMilliseconds(384), options.StraightComboDirectionHold);
        Assert.Equal(48d, options.StraightComboMaximumYawDegreesPerSecond);
    }

    [Fact]
    public void PeekNextStep_DoesNotAdvanceUntilCommitted()
    {
        var planner = CreatePlanner(sensitivity: 1d);

        var firstPeek = planner.PeekNextStep();
        var repeatedPeek = planner.PeekNextStep();

        Assert.Equal(firstPeek, repeatedPeek);
        Assert.Equal(0, planner.OffsetX);
        Assert.Equal(0, planner.CompletedCycles);

        planner.CommitNextStep();
        Assert.Equal(firstPeek.OffsetX, planner.OffsetX);
        Assert.NotEqual(firstPeek, planner.PeekNextStep());
    }

    [Fact]
    public void DefaultCenteredCycle_StartsWithHalfArcThenUsesFullSteadyDirectionHolds()
    {
        var planner = CreatePlanner(sensitivity: 1d);

        var cycle = ReadCycle(planner);

        Assert.Equal(192, cycle.Count);
        Assert.Equal(96, cycle.Count(static step => step.Movement == MovementKeys.Left));
        Assert.Equal(96, cycle.Count(static step => step.Movement == MovementKeys.Right));
        Assert.All(cycle.Take(48), static step => Assert.Equal(MovementKeys.Left, step.Movement));
        Assert.All(cycle.Skip(48).Take(96), static step => Assert.Equal(MovementKeys.Right, step.Movement));
        Assert.All(cycle.Skip(144), static step => Assert.Equal(MovementKeys.Left, step.Movement));
        Assert.All(cycle, static step => Assert.InRange(Math.Abs(step.MouseDeltaX), 0, 64));
        Assert.All(cycle, static step => Assert.InRange(
            Math.Abs(step.MouseDeltaX) * 0.022d / 0.004d,
            0d,
            48d));
        Assert.All(cycle, static step => Assert.True(
            step.MouseDeltaX == 0 ||
            (step.Movement == MovementKeys.Left && step.MouseDeltaX < 0) ||
            (step.Movement == MovementKeys.Right && step.MouseDeltaX > 0),
            $"Mouse delta {step.MouseDeltaX} không khớp {step.Movement}."));
        Assert.Equal(0, cycle.Sum(static step => step.MouseDeltaX));
        Assert.Equal(0, cycle[^1].OffsetX);
        Assert.True(cycle[^1].CompletesCycle);
        Assert.Single(cycle, static step => step.CompletesCycle);
        Assert.True(planner.PredictedSpeed > 250d);
        Assert.True(planner.CurrentCyclePredictedForwardDistance >
                    planner.CurrentCycleUnassistedForwardDistance);
        Assert.True(double.IsFinite(planner.CurrentCyclePredictedLateralDistance));

        var nextCycle = ReadCycle(planner);
        Assert.All(
            cycle.Skip(144).Concat(nextCycle.Take(48)),
            static step => Assert.Equal(MovementKeys.Left, step.Movement));
    }

    [Fact]
    public void SixLongArcCycles_IncreaseSpeedWhileRemainingRateBounded()
    {
        var planner = CreatePlanner(sensitivity: 2d);
        var speeds = new List<double>();
        var extrema = new List<double>();

        for (var cycle = 0; cycle < 6; cycle++)
        {
            var steps = ReadCycle(planner);
            speeds.Add(planner.PredictedSpeed);
            extrema.Add(steps[0].PredictedExtremumDegrees);
            Assert.All(steps, static step => Assert.InRange(step.GainScale, 0d, 1d));
        }

        Assert.All(speeds.Zip(speeds.Skip(1)), pair => Assert.True(pair.Second > pair.First));
        Assert.True(speeds[^1] > speeds[0]);
        Assert.All(extrema, static value => Assert.True(double.IsFinite(value) && value > 0d));
    }

    [Fact]
    public void LowSensitivity_ReducesGainInsteadOfViolatingDeliveryCaps()
    {
        var planner = CreatePlanner(sensitivity: 0.5d);

        var cycle = ReadCycle(planner);

        Assert.InRange(cycle[0].GainScale, 0d, 0.999999d);
        Assert.All(cycle, static step => Assert.InRange(Math.Abs(step.MouseDeltaX), 0, 64));
        Assert.Equal(0, cycle.Sum(static step => step.MouseDeltaX));
        Assert.Equal(0, cycle[^1].OffsetX);
        Assert.True(planner.PredictedSpeed > 250d);
    }

    [Fact]
    public void AbsoluteCountCap_RemainsEffectiveBelowTheYawRateCap()
    {
        var planner = new MomentumStrafePlanner(
            sensitivity: 0.5d,
            directionHold: TimeSpan.FromMilliseconds(320),
            stepInterval: TimeSpan.FromMilliseconds(4),
            maximumMouseStep: 2,
            maximumYawDegreesPerSecond: 120d);

        var cycle = ReadCycle(planner);

        Assert.All(cycle, static step => Assert.InRange(Math.Abs(step.MouseDeltaX), 0, 2));
        Assert.Equal(0, cycle.Sum(static step => step.MouseDeltaX));
        Assert.True(planner.PredictedSpeed > 250d);
    }

    [Theory]
    [InlineData(0.5, 2)]
    [InlineData(0.5, 12)]
    [InlineData(4.0, 2)]
    [InlineData(4.0, 12)]
    public void YawRateCap_RemainsRepresentableAtSupportedSensitivityAndStepExtremes(
        double sensitivity,
        int stepMilliseconds)
    {
        var planner = new MomentumStrafePlanner(
            sensitivity,
            directionHold: TimeSpan.FromMilliseconds(384),
            stepInterval: TimeSpan.FromMilliseconds(stepMilliseconds),
            maximumMouseStep: 64,
            maximumYawDegreesPerSecond: 48d);

        var cycle = ReadCycle(planner);
        var deliveredRates = cycle.Select(step =>
            Math.Abs(step.MouseDeltaX) * 0.022d * sensitivity / (stepMilliseconds / 1000d));

        Assert.Contains(cycle, static step => step.MouseDeltaX != 0);
        Assert.All(deliveredRates, static rate => Assert.InRange(rate, 0d, 48d));
        Assert.Equal(0, cycle.Sum(static step => step.MouseDeltaX));
        Assert.True(planner.PredictedSpeed > 250d);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.0)]
    [InlineData(2.0)]
    [InlineData(4.0)]
    public void NonZeroMouseDelta_AlwaysMatchesTheHeldDirection(double sensitivity)
    {
        var planner = CreatePlanner(sensitivity);

        for (var cycleIndex = 0; cycleIndex < 12; cycleIndex++)
        {
            var cycle = ReadCycle(planner);
            Assert.All(cycle, static step => Assert.True(
                step.MouseDeltaX == 0 ||
                (step.Movement == MovementKeys.Left && step.MouseDeltaX < 0) ||
                (step.Movement == MovementKeys.Right && step.MouseDeltaX > 0),
                $"Mouse delta {step.MouseDeltaX} không khớp {step.Movement}."));
        }
    }

    [Theory]
    [InlineData(0.5, 256)]
    [InlineData(0.5, 320)]
    [InlineData(0.5, 384)]
    [InlineData(1.0, 256)]
    [InlineData(1.0, 320)]
    [InlineData(1.0, 384)]
    [InlineData(2.0, 256)]
    [InlineData(2.0, 320)]
    [InlineData(2.0, 384)]
    [InlineData(4.0, 256)]
    [InlineData(4.0, 320)]
    [InlineData(4.0, 384)]
    public void HundredCycleEndurance_RemainsClosedBoundedAndNonDecreasing(
        double sensitivity,
        int directionHoldMilliseconds)
    {
        var planner = CreatePlanner(sensitivity, directionHoldMilliseconds);
        var previousSpeed = planner.PredictedSpeed;

        for (var cycleIndex = 0; cycleIndex < 100; cycleIndex++)
        {
            var cycle = ReadCycle(planner);
            Assert.Equal(0, cycle.Sum(static step => step.MouseDeltaX));
            Assert.Equal(0, cycle[^1].OffsetX);
            Assert.All(cycle, static step => Assert.InRange(Math.Abs(step.MouseDeltaX), 0, 64));
            Assert.All(cycle, step => Assert.InRange(
                Math.Abs(step.MouseDeltaX) * 0.022d * sensitivity / 0.004d,
                0d,
                48d));
            Assert.All(cycle, static step => Assert.True(
                step.MouseDeltaX == 0 ||
                (step.Movement == MovementKeys.Left && step.MouseDeltaX < 0) ||
                (step.Movement == MovementKeys.Right && step.MouseDeltaX > 0)));
            Assert.True(planner.PredictedSpeed >= previousSpeed);
            if (cycleIndex < 6)
            {
                // Chỉ dùng cửa sổ đầu để kiểm quãng tiến: planner là open-loop và
                // predicted speed sau hàng chục cycle không còn là telemetry CS2 thực.
                Assert.True(planner.CurrentCyclePredictedForwardDistance >
                            planner.CurrentCycleUnassistedForwardDistance);
            }

            Assert.True(double.IsFinite(planner.CurrentCyclePredictedLateralDistance));
            previousSpeed = planner.PredictedSpeed;
        }
    }

    [Fact]
    public void SensitivityChangesCountsButPreservesRateLimitedDegreeTrajectory()
    {
        var sensitivityTwo = ReadCycle(CreatePlanner(sensitivity: 2d));
        var sensitivityFour = ReadCycle(CreatePlanner(sensitivity: 4d));

        Assert.True(sensitivityTwo.Sum(static step => Math.Abs(step.MouseDeltaX)) >
                    sensitivityFour.Sum(static step => Math.Abs(step.MouseDeltaX)));

        for (var index = 0; index < sensitivityTwo.Count; index++)
        {
            var degreesAtTwo = sensitivityTwo[index].OffsetX * 0.022d * 2d;
            var degreesAtFour = sensitivityFour[index].OffsetX * 0.022d * 4d;
            Assert.InRange(Math.Abs(degreesAtTwo - degreesAtFour), 0d, 0.09d);
        }
    }

    [Fact]
    public void Reset_RestoresInitialEstimatorAndClosedCycleOrigin()
    {
        var planner = CreatePlanner(sensitivity: 2d);
        _ = ReadCycle(planner);
        Assert.True(planner.PredictedSpeed > 250d);

        planner.Reset();

        Assert.Equal(0, planner.OffsetX);
        Assert.Equal(0, planner.CompletedCycles);
        Assert.Equal(250d, planner.PredictedSpeed);
        var restarted = ReadCycle(planner);
        Assert.Equal(0, restarted.Sum(static step => step.MouseDeltaX));
        Assert.Equal(0, restarted[^1].OffsetX);
    }

    [Fact]
    public void RebaseAtCurrentView_AbandonsPartialOffsetAndRestartsWithoutCompensationStep()
    {
        var planner = CreatePlanner(sensitivity: 1d);
        MomentumStrafeStep interrupted;
        do
        {
            interrupted = planner.NextStep();
        }
        while (planner.OffsetX == 0);

        Assert.NotEqual(0, interrupted.OffsetX);

        planner.RebaseAtCurrentView();

        Assert.Equal(0, planner.OffsetX);
        Assert.Equal(0, planner.CompletedCycles);
        Assert.Equal(250d, planner.PredictedSpeed);

        var rebased = ReadCycle(planner);
        var fresh = ReadCycle(CreatePlanner(sensitivity: 1d));
        Assert.Equal(
            fresh.Select(static step => (step.Movement, step.MouseDeltaX, step.Phase, step.CompletesCycle)),
            rebased.Select(static step => (step.Movement, step.MouseDeltaX, step.Phase, step.CompletesCycle)));
        Assert.Equal(0, rebased.Sum(static step => step.MouseDeltaX));
        Assert.Equal(0, rebased[^1].OffsetX);
    }

    [Theory]
    [InlineData(MovementKeys.Left, MovementKeys.Right)]
    [InlineData(MovementKeys.Right, MovementKeys.Left)]
    public void RebaseAfterPhysicalSteering_StartsOppositeAndEveryRecoveryCycleCloses(
        MovementKeys physicalDirection,
        MovementKeys expectedRecoveryDirection)
    {
        var planner = CreatePlanner(sensitivity: 1d);

        for (var recovery = 0; recovery < 8; recovery++)
        {
            _ = planner.NextStep();
            planner.RebaseAfterPhysicalSteering(physicalDirection);

            var cycle = ReadCycle(planner);

            Assert.Equal(expectedRecoveryDirection, cycle.First(static step => step.MouseDeltaX != 0).Movement);
            Assert.Equal(0, cycle.Sum(static step => step.MouseDeltaX));
            Assert.Equal(0, cycle[^1].OffsetX);
            Assert.True(cycle[^1].CompletesCycle);
            Assert.All(cycle, static step => Assert.True(
                step.MouseDeltaX == 0 ||
                (step.Movement == MovementKeys.Left && step.MouseDeltaX < 0) ||
                (step.Movement == MovementKeys.Right && step.MouseDeltaX > 0)));
        }
    }

    [Fact]
    public void RebaseAfterPhysicalSteering_MirrorsTheClosedDefaultTrajectory()
    {
        var defaultCycle = ReadCycle(CreatePlanner(sensitivity: 1d));
        var mirroredPlanner = CreatePlanner(sensitivity: 1d);
        mirroredPlanner.RebaseAfterPhysicalSteering(MovementKeys.Left);

        var mirroredCycle = ReadCycle(mirroredPlanner);

        Assert.Equal(
            defaultCycle.Select(static step => (Opposite(step.Movement), -step.MouseDeltaX)),
            mirroredCycle.Select(static step => (step.Movement, step.MouseDeltaX)));
        Assert.InRange(
            Math.Abs(defaultCycle[0].PredictedExtremumDegrees - mirroredCycle[0].PredictedExtremumDegrees),
            0d,
            0.000_001d);
    }

    [Theory]
    [InlineData(MovementKeys.Left)]
    [InlineData(MovementKeys.Right)]
    public void PhysicalRecovery_HundredCyclesKeepsPredictedLateralDriftBounded(
        MovementKeys physicalDirection)
    {
        var planner = CreatePlanner(sensitivity: 1d);
        planner.RebaseAfterPhysicalSteering(physicalDirection);
        var startingDirections = new HashSet<MovementKeys>();
        var maximumSingleCycleLateralDistance = 0d;

        for (var cycleIndex = 0; cycleIndex < 100; cycleIndex++)
        {
            var cycle = ReadCycle(planner);
            startingDirections.Add(cycle[0].Movement);
            maximumSingleCycleLateralDistance = Math.Max(
                maximumSingleCycleLateralDistance,
                Math.Abs(planner.CurrentCyclePredictedLateralDistance));

            Assert.Equal(0, cycle.Sum(static step => step.MouseDeltaX));
            Assert.Equal(0, cycle[^1].OffsetX);
            Assert.InRange(
                Math.Abs(planner.PredictedLateralOffset),
                0d,
                maximumSingleCycleLateralDistance + 0.000_001d);
        }

        Assert.Contains(MovementKeys.Left, startingDirections);
        Assert.Contains(MovementKeys.Right, startingDirections);
    }

    [Theory]
    [InlineData(0.49)]
    [InlineData(4.01)]
    [InlineData(double.NaN)]
    public void Constructor_RejectsUnsupportedSensitivity(double sensitivity)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CreatePlanner(sensitivity));
    }

    [Fact]
    public void Constructor_RejectsDirectionHoldThatCannotSplitIntoEqualHalves()
    {
        Assert.Throws<ArgumentException>(() => new MomentumStrafePlanner(
            sensitivity: 1d,
            directionHold: TimeSpan.FromMilliseconds(66),
            stepInterval: TimeSpan.FromMilliseconds(4),
            maximumMouseStep: 64));
    }

    [Theory]
    [InlineData(47.99)]
    [InlineData(120.01)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Constructor_RejectsUnsupportedYawRate(double maximumYawDegreesPerSecond)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MomentumStrafePlanner(
            sensitivity: 1d,
            directionHold: TimeSpan.FromMilliseconds(320),
            stepInterval: TimeSpan.FromMilliseconds(4),
            maximumMouseStep: 64,
            maximumYawDegreesPerSecond: maximumYawDegreesPerSecond));
    }

    private static MomentumStrafePlanner CreatePlanner(
        double sensitivity,
        int directionHoldMilliseconds = 384) => new(
        sensitivity,
        directionHold: TimeSpan.FromMilliseconds(directionHoldMilliseconds),
        stepInterval: TimeSpan.FromMilliseconds(4),
        maximumMouseStep: 64);

    private static List<MomentumStrafeStep> ReadCycle(MomentumStrafePlanner planner)
    {
        var result = new List<MomentumStrafeStep>();
        do
        {
            result.Add(planner.NextStep());
        }
        while (!result[^1].CompletesCycle);

        return result;
    }

    private static MovementKeys Opposite(MovementKeys movement) => movement switch
    {
        MovementKeys.Left => MovementKeys.Right,
        MovementKeys.Right => MovementKeys.Left,
        _ => movement,
    };
}
