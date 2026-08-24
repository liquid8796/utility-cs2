using System.Diagnostics;
using CS2Utility.Core.Models;
using CS2Utility.Core.Services.BunnyHop;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class MapObstacleObservationFilterTests
{
    private static readonly long Timestamp = Stopwatch.Frequency;

    [Fact]
    public void Observe_FirstCoherentSampleIsReadyAndExact()
    {
        var filter = CreateFilter();
        var raw = Observation(
            Timestamp,
            left: 120d,
            right: 140d,
            forward: 180d,
            forwardLeft: 90d,
            forwardRight: 160d);

        var result = filter.Observe(raw, Timestamp + Milliseconds(4));

        Assert.True(result.IsReady);
        Assert.True(result.IsNewSample);
        Assert.Equal(MapObstacleFilterStatus.Ready, result.Status);
        Assert.Equal(120d, result.LeftClearance);
        Assert.Equal(140d, result.RightClearance);
        Assert.Equal(180d, result.ForwardClearance);
        Assert.Equal(90d, result.ForwardLeftClearance);
        Assert.Equal(160d, result.ForwardRightClearance);
    }

    [Fact]
    public void Observe_UnsupportedInvalidAndStaleSamplesFailOpen()
    {
        var filter = CreateFilter(maximumAgeMilliseconds: 40);
        var unsupported = MapObstacleObservation.Unknown(
            Timestamp,
            isSupported: false,
            diagnosticCode: "geometry-unsupported");
        var invalid = MapObstacleObservation.Unknown(
            Timestamp,
            isSupported: true,
            diagnosticCode: "geometry-invalid");
        var stale = Observation(Timestamp);

        Assert.Equal(
            MapObstacleFilterStatus.Unsupported,
            filter.Observe(unsupported, Timestamp).Status);
        Assert.Equal(
            MapObstacleFilterStatus.Invalid,
            filter.Observe(invalid, Timestamp).Status);
        var staleResult = filter.Observe(stale, Timestamp + Milliseconds(41));
        Assert.False(staleResult.IsReady);
        Assert.Equal(MapObstacleFilterStatus.Stale, staleResult.Status);
    }

    [Fact]
    public void Observe_ExactDuplicateDoesNotBecomeAnotherDebounceSample()
    {
        var filter = CreateFilter();
        var raw = Observation(Timestamp);
        Assert.True(filter.Observe(raw, Timestamp).IsNewSample);

        var duplicate = filter.Observe(raw, Timestamp + Milliseconds(8));

        Assert.True(duplicate.IsReady);
        Assert.False(duplicate.IsNewSample);
        Assert.Equal(MapObstacleFilterStatus.Ready, duplicate.Status);
    }

    [Fact]
    public void Observe_SameTimestampWithDifferentGeometryIsRejected()
    {
        var filter = CreateFilter();
        Assert.True(filter.Observe(Observation(Timestamp, left: 80d), Timestamp).IsReady);

        var incoherent = filter.Observe(
            Observation(Timestamp, left: 81d),
            Timestamp + Milliseconds(1));

        Assert.False(incoherent.IsReady);
        Assert.Equal(MapObstacleFilterStatus.IncoherentDuplicate, incoherent.Status);
    }

    [Fact]
    public void Observe_ClearanceFallsImmediatelyButRisesConservatively()
    {
        var filter = CreateFilter(risePerSecond: 2_400d);
        var first = filter.Observe(
            Observation(Timestamp, left: 100d, right: 100d, forward: 100d),
            Timestamp);
        var tenMillisecondsLater = Timestamp + Milliseconds(10);

        var falling = filter.Observe(
            Observation(tenMillisecondsLater, left: 20d, right: 20d, forward: 20d),
            tenMillisecondsLater);
        var risingTimestamp = tenMillisecondsLater + Milliseconds(10);
        var rising = filter.Observe(
            Observation(risingTimestamp, left: 500d, right: 500d, forward: 500d),
            risingTimestamp);

        Assert.Equal(100d, first.LeftClearance);
        Assert.Equal(20d, falling.LeftClearance);
        Assert.InRange(rising.LeftClearance, 43.99d, 44.01d);
        Assert.InRange(rising.ForwardClearance, 43.99d, 44.01d);
    }

    [Fact]
    public void Observe_MapChangeDoesNotCarryOldDangerClearance()
    {
        var filter = CreateFilter(risePerSecond: 1d);
        Assert.True(filter.Observe(
            Observation(Timestamp, left: 5d),
            Timestamp).IsReady);
        var nextTimestamp = Timestamp + Milliseconds(10);
        var changedMap = Observation(nextTimestamp, left: 500d, mapName: "de_nuke");

        var result = filter.Observe(changedMap, nextTimestamp);

        Assert.Equal("de_nuke", result.CurrentMapName);
        Assert.Equal(500d, result.LeftClearance);
    }

    [Fact]
    public void Observe_SameTickAndSnapshotIsDuplicateButChangedPayloadIsIncoherent()
    {
        var filter = CreateFilter();
        var first = Observation(
            Timestamp,
            left: 80d,
            sourceCommandTick: 400,
            sourceSnapshotIdentity: 0xA1UL);
        Assert.True(filter.Observe(first, Timestamp).IsNewSample);

        var duplicateTimestamp = Timestamp + Milliseconds(4);
        var duplicate = filter.Observe(
            Observation(
                duplicateTimestamp,
                left: 80d,
                sourceCommandTick: 400,
                sourceSnapshotIdentity: 0xA1UL),
            duplicateTimestamp);
        var incoherentTimestamp = duplicateTimestamp + Milliseconds(4);
        var incoherent = filter.Observe(
            Observation(
                incoherentTimestamp,
                left: 79d,
                sourceCommandTick: 400,
                sourceSnapshotIdentity: 0xA1UL),
            incoherentTimestamp);

        Assert.True(duplicate.IsReady);
        Assert.False(duplicate.IsNewSample);
        Assert.False(incoherent.IsReady);
        Assert.Equal(MapObstacleFilterStatus.IncoherentDuplicate, incoherent.Status);
    }

    [Fact]
    public void Observe_SameTickChangedSnapshotRefreshesGeometryWithoutAdvancingDebounceSample()
    {
        var filter = CreateFilter();
        var first = filter.Observe(
            Observation(
                Timestamp,
                left: 100d,
                sourceCommandTick: 500,
                sourceSnapshotIdentity: 0xB1UL),
            Timestamp);
        var refreshedTimestamp = Timestamp + Milliseconds(10);

        var refreshed = filter.Observe(
            Observation(
                refreshedTimestamp,
                left: 20d,
                sourceCommandTick: 500,
                sourceSnapshotIdentity: 0xB2UL),
            refreshedTimestamp);

        Assert.True(first.IsNewSample);
        Assert.True(refreshed.IsReady);
        Assert.False(refreshed.IsNewSample);
        Assert.Equal(20d, refreshed.LeftClearance);
    }

    [Fact]
    public void Observe_NewCommandTickIsNewEvenWhenSnapshotIdentityIsUnchanged()
    {
        var filter = CreateFilter();
        Assert.True(filter.Observe(
            Observation(
                Timestamp,
                sourceCommandTick: 600,
                sourceSnapshotIdentity: 0xC1UL),
            Timestamp).IsNewSample);
        var nextTimestamp = Timestamp + Milliseconds(10);

        var next = filter.Observe(
            Observation(
                nextTimestamp,
                sourceCommandTick: 601,
                sourceSnapshotIdentity: 0xC1UL),
            nextTimestamp);

        Assert.True(next.IsReady);
        Assert.True(next.IsNewSample);
    }

    [Fact]
    public void Observe_WithoutTickUsesSnapshotIdentityForFreshness()
    {
        var filter = CreateFilter();
        Assert.True(filter.Observe(
            Observation(Timestamp, sourceSnapshotIdentity: 0xD1UL),
            Timestamp).IsNewSample);
        var duplicateTimestamp = Timestamp + Milliseconds(5);
        var duplicate = filter.Observe(
            Observation(duplicateTimestamp, sourceSnapshotIdentity: 0xD1UL),
            duplicateTimestamp);
        var newTimestamp = duplicateTimestamp + Milliseconds(5);
        var next = filter.Observe(
            Observation(newTimestamp, sourceSnapshotIdentity: 0xD2UL),
            newTimestamp);

        Assert.False(duplicate.IsNewSample);
        Assert.True(next.IsReady);
        Assert.True(next.IsNewSample);
    }

    [Fact]
    public void Observe_MapChangeWithCoincidentSourceIdentityIsFresh()
    {
        var filter = CreateFilter(risePerSecond: 1d);
        Assert.True(filter.Observe(
            Observation(
                Timestamp,
                left: 5d,
                mapName: "de_old",
                sourceCommandTick: 700,
                sourceSnapshotIdentity: 0xE1UL),
            Timestamp).IsReady);
        var nextTimestamp = Timestamp + Milliseconds(1);

        var changedMap = filter.Observe(
            Observation(
                nextTimestamp,
                left: 500d,
                mapName: "de_new",
                sourceCommandTick: 700,
                sourceSnapshotIdentity: 0xE1UL),
            nextTimestamp);

        Assert.True(changedMap.IsReady);
        Assert.True(changedMap.IsNewSample);
        Assert.Equal("de_new", changedMap.CurrentMapName);
        Assert.Equal(500d, changedMap.LeftClearance);
    }

    private static MapObstacleObservationFilter CreateFilter(
        int maximumAgeMilliseconds = 50,
        double risePerSecond = 2_400d) =>
        new(TimeSpan.FromMilliseconds(maximumAgeMilliseconds), risePerSecond);

    private static MapObstacleObservation Observation(
        long timestamp,
        double left = 300d,
        double right = 300d,
        double forward = 300d,
        double overhead = 300d,
        double leftOverhead = 300d,
        double rightOverhead = 300d,
        string mapName = "de_dust2",
        int? sourceCommandTick = null,
        ulong? sourceSnapshotIdentity = null,
        double? forwardLeft = null,
        double? forwardRight = null) =>
        new(
            mapName,
            isSupported: true,
            isValid: true,
            diagnosticCode: "ok",
            timestamp,
            left,
            right,
            forward,
            overhead,
            leftOverhead,
            rightOverhead,
            sourceCommandTick,
            sourceSnapshotIdentity,
            forwardLeft,
            forwardRight);

    private static long Milliseconds(double value) =>
        checked((long)Math.Round(Stopwatch.Frequency * value / 1_000d));
}

public sealed class MapObstacleAvoidanceControllerTests
{
    [Fact]
    public void Decide_DefaultDisabledAndClearGeometryReturnExactPlannerStep()
    {
        var controller = new MapObstacleAvoidanceController();
        var planned = LeftStep(mouseDelta: -7, offset: -11);

        var disabled = controller.Decide(
            planned,
            Geometry(),
            horizontalSpeed: 300d,
            physicalOverride: false,
            useSideObstacleAvoidance: false,
            useLowHeadroomAvoidance: false);
        var clear = controller.Decide(
            planned,
            Geometry(),
            horizontalSpeed: 300d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: true);

        Assert.Equal(planned, disabled.AdjustedStep);
        Assert.Equal(SideObstacleAvoidanceState.Disabled, disabled.SideState);
        Assert.Equal(LowHeadroomAvoidanceState.Disabled, disabled.LowHeadroomState);
        Assert.False(disabled.ShouldFreezePlanner);
        Assert.Equal(planned, clear.AdjustedStep);
        Assert.Equal(SideObstacleAvoidanceState.Clear, clear.SideState);
        Assert.Equal(LowHeadroomAvoidanceState.Clear, clear.LowHeadroomState);
        Assert.False(clear.ShouldFreezePlanner);
    }

    [Fact]
    public void Decide_LeftLaneThreatBiasesRightWithPairedMouseAndConsistentOffset()
    {
        var controller = new MapObstacleAvoidanceController();
        var planned = LeftStep(mouseDelta: -6, offset: -14);

        var decision = controller.Decide(
            planned,
            Geometry(left: 20d, right: 320d, forward: 320d),
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);

        Assert.Equal(SideObstacleAvoidanceState.AvoidingRight, decision.SideState);
        Assert.Equal(MovementKeys.Right, decision.AdjustedStep.Movement);
        Assert.Equal(6, decision.AdjustedStep.MouseDeltaX);
        Assert.Equal(-2, decision.AdjustedStep.OffsetX);
        Assert.False(decision.AdjustedStep.CompletesCycle);
        Assert.True(decision.ShouldFreezePlanner);
    }

    [Fact]
    public void Decide_RightLaneThreatIsExactMirrorOfLeftLaneThreat()
    {
        var controller = new MapObstacleAvoidanceController();
        var planned = RightStep(mouseDelta: 6, offset: 14);

        var decision = controller.Decide(
            planned,
            Geometry(left: 320d, right: 20d, forward: 320d),
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);

        Assert.Equal(SideObstacleAvoidanceState.AvoidingLeft, decision.SideState);
        Assert.Equal(MovementKeys.Left, decision.AdjustedStep.Movement);
        Assert.Equal(-6, decision.AdjustedStep.MouseDeltaX);
        Assert.Equal(2, decision.AdjustedStep.OffsetX);
        Assert.True(decision.ShouldFreezePlanner);
    }

    [Fact]
    public void Decide_ForwardSideBodyCorridorSelectsOppositeStrafeArc()
    {
        var leftBlocked = new MapObstacleAvoidanceController().Decide(
            LeftStep(mouseDelta: -6, offset: -10),
            Geometry(forwardLeft: 25d, forwardRight: 300d),
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);
        var rightBlocked = new MapObstacleAvoidanceController().Decide(
            RightStep(mouseDelta: 6, offset: 10),
            Geometry(forwardLeft: 300d, forwardRight: 25d),
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);

        Assert.Equal(MovementKeys.Right, leftBlocked.AdjustedStep.Movement);
        Assert.Equal(SideObstacleAvoidanceState.AvoidingRight, leftBlocked.SideState);
        Assert.Equal(MovementKeys.Left, rightBlocked.AdjustedStep.Movement);
        Assert.Equal(SideObstacleAvoidanceState.AvoidingLeft, rightBlocked.SideState);
    }

    [Fact]
    public void Decide_BothHorizontalCandidatesBlockedNeutralizesWithoutConsumingPlanner()
    {
        var controller = new MapObstacleAvoidanceController();
        var planned = LeftStep(mouseDelta: -5, offset: -9);

        var decision = controller.Decide(
            planned,
            Geometry(left: 10d, right: 12d, forward: 20d),
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);

        Assert.Equal(SideObstacleAvoidanceState.Blocked, decision.SideState);
        Assert.Equal(MovementKeys.None, decision.AdjustedStep.Movement);
        Assert.Equal(0, decision.AdjustedStep.MouseDeltaX);
        Assert.Equal(-4, decision.AdjustedStep.OffsetX);
        Assert.True(decision.ShouldFreezePlanner);
    }

    [Fact]
    public void Decide_LookaheadGrowsWithSpeedAndOnlyHighSpeedNeedsAvoidance()
    {
        var planned = LeftStep();
        var geometry = Geometry(left: 25d, right: 300d, forward: 100d);

        var slow = new MapObstacleAvoidanceController().Decide(
            planned,
            geometry,
            horizontalSpeed: 0d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);
        var fast = new MapObstacleAvoidanceController().Decide(
            planned,
            geometry,
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);

        Assert.Equal(72d, slow.LookaheadDistance);
        Assert.Equal(planned, slow.AdjustedStep);
        Assert.Equal(112.5d, fast.LookaheadDistance);
        Assert.Equal(MovementKeys.Right, fast.AdjustedStep.Movement);
    }

    [Fact]
    public void Decide_DirectionReversalNeedsTwoDistinctGeometrySamples()
    {
        var controller = new MapObstacleAvoidanceController(directionSwitchSamples: 2);
        var first = controller.Decide(
            LeftStep(),
            Geometry(left: 20d, right: 300d, forward: 300d, timestamp: 1),
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);
        var reversed = Geometry(left: 300d, right: 20d, forward: 40d, timestamp: 2);
        var pending = controller.Decide(
            RightStep(),
            reversed,
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);
        var duplicatePoll = controller.Decide(
            RightStep(),
            reversed with { IsNewSample = false },
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);
        var confirmed = controller.Decide(
            RightStep(),
            reversed with { SampleTimestamp = 3, IsNewSample = true },
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);

        Assert.Equal(MovementKeys.Right, first.AdjustedStep.Movement);
        Assert.Equal(MovementKeys.None, pending.AdjustedStep.Movement);
        Assert.Equal(MovementKeys.None, duplicatePoll.AdjustedStep.Movement);
        Assert.Equal(MovementKeys.Left, confirmed.AdjustedStep.Movement);
    }

    [Fact]
    public void Decide_ExitHysteresisCountsFreshSamplesNotDuplicatePolls()
    {
        var controller = new MapObstacleAvoidanceController(clearSamples: 3);
        var planned = LeftStep();
        _ = controller.Decide(
            planned,
            Geometry(left: 30d, right: 300d, forward: 300d, timestamp: 1),
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);

        var clear = Geometry(timestamp: 2);
        var firstClear = controller.Decide(
            planned,
            clear,
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);
        var duplicate = controller.Decide(
            planned,
            clear with { IsNewSample = false },
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);
        var secondClear = controller.Decide(
            planned,
            clear with { SampleTimestamp = 3 },
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);
        var thirdClear = controller.Decide(
            planned,
            clear with { SampleTimestamp = 4 },
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);
        var resumed = controller.Decide(
            planned,
            clear with { SampleTimestamp = 5 },
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);

        Assert.True(firstClear.ShouldFreezePlanner);
        Assert.True(duplicate.ShouldFreezePlanner);
        Assert.True(secondClear.ShouldFreezePlanner);
        Assert.Equal(MovementKeys.None, thirdClear.AdjustedStep.Movement);
        Assert.Equal(SideObstacleAvoidanceState.Clear, thirdClear.SideState);
        Assert.True(thirdClear.ShouldFreezePlanner);
        Assert.True(thirdClear.RequiresPlannerRebase);
        Assert.Equal(planned, resumed.AdjustedStep);
        Assert.Equal(SideObstacleAvoidanceState.Clear, resumed.SideState);
        Assert.False(resumed.ShouldFreezePlanner);
        Assert.False(resumed.RequiresPlannerRebase);
    }

    [Fact]
    public void Decide_LowCenterHeadroomChoosesOnlyHighLeftCorridorAndKeepsJumping()
    {
        var controller = new MapObstacleAvoidanceController();
        var decision = controller.Decide(
            RightStep(mouseDelta: 8, offset: 12),
            Geometry(
                left: 300d,
                right: 300d,
                forward: 300d,
                overhead: 20d,
                leftOverhead: 300d,
                rightOverhead: 20d),
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: false,
            useLowHeadroomAvoidance: true);

        Assert.Equal(LowHeadroomAvoidanceState.AvoidingLeft, decision.LowHeadroomState);
        Assert.Equal(MovementKeys.Left, decision.AdjustedStep.Movement);
        Assert.Equal(-8, decision.AdjustedStep.MouseDeltaX);
        Assert.False(decision.SuppressJump);
        Assert.True(decision.ShouldFreezePlanner);
    }

    [Fact]
    public void Decide_RaisedLaneWithBodyWallUsesOppositeBodySafeSetupWithoutHoldingJump()
    {
        var controller = new MapObstacleAvoidanceController();
        var planned = RightStep();

        var decision = controller.Decide(
            planned,
            Geometry(
                overhead: 30d,
                leftOverhead: 300d,
                rightOverhead: 12d,
                forwardLeft: 18d),
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: false,
            useLowHeadroomAvoidance: true);

        Assert.Equal(LowHeadroomAvoidanceState.AvoidingRight, decision.LowHeadroomState);
        Assert.False(decision.SuppressJump);
        Assert.Equal(MovementKeys.Right, decision.AdjustedStep.Movement);
        Assert.True(decision.ShouldFreezePlanner);
    }

    [Theory]
    [InlineData(MovementKeys.Left, -6)]
    [InlineData(MovementKeys.Right, 6)]
    public void Decide_SymmetricSafeDoorwayFollowsNominalPlannerDirection(
        MovementKeys nominalMovement,
        int nominalMouseDelta)
    {
        var controller = new MapObstacleAvoidanceController();
        var planned = nominalMovement == MovementKeys.Left
            ? LeftStep(nominalMouseDelta, nominalMouseDelta)
            : RightStep(nominalMouseDelta, nominalMouseDelta);

        var decision = controller.Decide(
            planned,
            Geometry(
                overhead: 12d,
                leftOverhead: 300d,
                rightOverhead: 300d),
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: false,
            useLowHeadroomAvoidance: true);

        Assert.Equal(nominalMovement, decision.AdjustedStep.Movement);
        Assert.Equal(nominalMouseDelta, decision.AdjustedStep.MouseDeltaX);
        Assert.False(decision.SuppressJump);
        Assert.True(decision.ShouldFreezePlanner);
    }

    [Fact]
    public void Decide_DoorwayManeuverReversesOnceOnlyOnFreshConfirmedSamples()
    {
        var controller = new MapObstacleAvoidanceController(clearSamples: 3);
        var planned = RightStep(mouseDelta: 7, offset: 7);
        var doorway = Geometry(
            overhead: 12d,
            leftOverhead: 300d,
            rightOverhead: 300d,
            timestamp: 1);
        var centerSafe = Geometry(timestamp: 2);

        var outbound = controller.Decide(
            planned,
            doorway,
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: false,
            useLowHeadroomAvoidance: true);
        var duplicateDoorway = controller.Decide(
            planned,
            doorway with { IsNewSample = false },
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: false,
            useLowHeadroomAvoidance: true);
        var firstSafe = controller.Decide(
            planned,
            centerSafe,
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: false,
            useLowHeadroomAvoidance: true);
        var duplicateSafe = controller.Decide(
            planned,
            centerSafe with { IsNewSample = false },
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: false,
            useLowHeadroomAvoidance: true);
        var returning = controller.Decide(
            planned,
            centerSafe with { SampleTimestamp = 3, IsNewSample = true },
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: false,
            useLowHeadroomAvoidance: true);
        var confirmedReturning = controller.Decide(
            planned,
            centerSafe with { SampleTimestamp = 4, IsNewSample = true },
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: false,
            useLowHeadroomAvoidance: true);
        var duplicateReturning = controller.Decide(
            planned,
            centerSafe with { SampleTimestamp = 4, IsNewSample = false },
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: false,
            useLowHeadroomAvoidance: true);

        Assert.All(
            new[] { outbound, duplicateDoorway, firstSafe, duplicateSafe },
            static decision => Assert.Equal(MovementKeys.Right, decision.AdjustedStep.Movement));
        Assert.Equal(MovementKeys.Right, returning.AdjustedStep.Movement);
        Assert.Equal(MovementKeys.Left, confirmedReturning.AdjustedStep.Movement);
        Assert.Equal(MovementKeys.Left, duplicateReturning.AdjustedStep.Movement);
        Assert.All(
            new[] { outbound, duplicateDoorway, firstSafe, duplicateSafe, returning, confirmedReturning, duplicateReturning },
            static decision => Assert.False(decision.SuppressJump));
    }

    [Fact]
    public void Decide_DoorwayAnchorRejectsVelocityFrameClearUntilOutboundDisplacementExists()
    {
        var controller = new MapObstacleAvoidanceController();
        var planned = RightStep(mouseDelta: 7, offset: 7);
        var doorway = Geometry(
            overhead: 12d,
            leftOverhead: 300d,
            rightOverhead: 300d,
            originX: 0d,
            originY: 0d,
            forwardX: 1d,
            forwardY: 0d,
            timestamp: 1);

        var outbound = controller.Decide(
            planned,
            doorway,
            250d,
            physicalOverride: false,
            useSideObstacleAvoidance: false,
            useLowHeadroomAvoidance: true);
        var rotatedClear1 = controller.Decide(
            planned,
            Geometry(
                originX: 3d,
                originY: 0d,
                forwardX: 0d,
                forwardY: 1d,
                timestamp: 2),
            250d,
            physicalOverride: false,
            useSideObstacleAvoidance: false,
            useLowHeadroomAvoidance: true);
        var rotatedClear2 = controller.Decide(
            planned,
            Geometry(
                originX: 6d,
                originY: 0d,
                forwardX: 0d,
                forwardY: 1d,
                timestamp: 3),
            250d,
            physicalOverride: false,
            useSideObstacleAvoidance: false,
            useLowHeadroomAvoidance: true);
        var displaced1 = controller.Decide(
            planned,
            Geometry(
                originX: 10d,
                originY: -14d,
                forwardX: 0d,
                forwardY: 1d,
                timestamp: 4),
            250d,
            physicalOverride: false,
            useSideObstacleAvoidance: false,
            useLowHeadroomAvoidance: true);
        var displaced2 = controller.Decide(
            planned,
            Geometry(
                originX: 12d,
                originY: -16d,
                forwardX: 0d,
                forwardY: 1d,
                timestamp: 5),
            250d,
            physicalOverride: false,
            useSideObstacleAvoidance: false,
            useLowHeadroomAvoidance: true);

        Assert.All(
            new[] { outbound, rotatedClear1, rotatedClear2, displaced1 },
            static decision => Assert.Equal(MovementKeys.Right, decision.AdjustedStep.Movement));
        Assert.Equal(MovementKeys.Left, displaced2.AdjustedStep.Movement);
    }

    [Fact]
    public void Decide_BodySafeButRaisedBlockedSetupIsBoundedThenHoldsJump()
    {
        var controller = new MapObstacleAvoidanceController();
        var planned = LeftStep();
        MapObstacleAvoidanceDecision decision = default;

        for (var sample = 1; sample <= 12; sample++)
        {
            decision = controller.Decide(
                planned,
                Geometry(
                    overhead: 30d,
                    leftOverhead: 10d,
                    rightOverhead: 10d,
                    timestamp: sample),
                250d,
                physicalOverride: false,
                useSideObstacleAvoidance: false,
                useLowHeadroomAvoidance: true);
        }

        Assert.Equal(LowHeadroomAvoidanceState.HoldingJump, decision.LowHeadroomState);
        Assert.True(decision.SuppressJump);
        Assert.Equal(MovementKeys.None, decision.AdjustedStep.Movement);
        Assert.True(decision.ShouldFreezePlanner);
    }

    [Fact]
    public void Decide_NoBodySafeSetupHoldsJumpImmediately()
    {
        var decision = new MapObstacleAvoidanceController().Decide(
            LeftStep(),
            Geometry(
                left: 8d,
                right: 8d,
                overhead: 10d,
                leftOverhead: 10d,
                rightOverhead: 10d,
                forwardLeft: 8d,
                forwardRight: 8d),
            250d,
            physicalOverride: false,
            useSideObstacleAvoidance: false,
            useLowHeadroomAvoidance: true);

        Assert.True(decision.SuppressJump);
        Assert.Equal(LowHeadroomAvoidanceState.HoldingJump, decision.LowHeadroomState);
    }

    [Fact]
    public void Decide_LowHeadroomWithSufficientLeadStartsBoundedNominalSetup()
    {
        var controller = new MapObstacleAvoidanceController();
        var planned = LeftStep();

        var decision = controller.Decide(
            planned,
            Geometry(overhead: 30d, leftOverhead: 20d, rightOverhead: 20d),
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: false,
            useLowHeadroomAvoidance: true);

        Assert.Equal(LowHeadroomAvoidanceState.AvoidingLeft, decision.LowHeadroomState);
        Assert.False(decision.SuppressJump);
        Assert.Equal(planned.Movement, decision.AdjustedStep.Movement);
        Assert.Equal(planned.MouseDeltaX, decision.AdjustedStep.MouseDeltaX);
        Assert.False(decision.AdjustedStep.CompletesCycle);
        Assert.True(decision.ShouldFreezePlanner);
    }

    [Fact]
    public void Decide_ImmediateLintelWithBodyClearHoldsJumpAndNeutralizesArc()
    {
        var decision = new MapObstacleAvoidanceController().Decide(
            LeftStep(),
            Geometry(overhead: 5d, leftOverhead: 5d, rightOverhead: 5d),
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: false,
            useLowHeadroomAvoidance: true);

        Assert.Equal(LowHeadroomAvoidanceState.HoldingJump, decision.LowHeadroomState);
        Assert.True(decision.SuppressJump);
        Assert.Equal(MovementKeys.None, decision.AdjustedStep.Movement);
        Assert.Equal(0, decision.AdjustedStep.MouseDeltaX);
        Assert.True(decision.ShouldFreezePlanner);
    }

    [Fact]
    public void Decide_PhysicalOverrideNeverChangesADOrMouseButKeepsHeadProtection()
    {
        var controller = new MapObstacleAvoidanceController();
        var planned = RightStep(mouseDelta: 9, offset: 21);

        var decision = controller.Decide(
            planned,
            Geometry(
                left: 20d,
                right: 20d,
                forward: 20d,
                overhead: 10d,
                leftOverhead: 10d,
                rightOverhead: 10d),
            horizontalSpeed: 300d,
            physicalOverride: true,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: true);

        Assert.True(decision.IsPhysicalOverride);
        Assert.Equal(planned, decision.AdjustedStep);
        Assert.False(decision.ShouldFreezePlanner);
        Assert.True(decision.SuppressJump);
        Assert.Equal(LowHeadroomAvoidanceState.HoldingJump, decision.LowHeadroomState);
    }

    [Fact]
    public void Decide_PhysicalOverrideWithSafeDoorwayLeavesInputAndJumpUntouched()
    {
        var controller = new MapObstacleAvoidanceController();
        var planned = RightStep(mouseDelta: 9, offset: 21);

        var decision = controller.Decide(
            planned,
            Geometry(
                overhead: 10d,
                leftOverhead: 300d,
                rightOverhead: 10d),
            horizontalSpeed: 300d,
            physicalOverride: true,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: true);

        Assert.True(decision.IsPhysicalOverride);
        Assert.Equal(planned, decision.AdjustedStep);
        Assert.False(decision.SuppressJump);
        Assert.False(decision.ShouldFreezePlanner);
    }

    [Fact]
    public void Decide_SubThresholdPhysicalPacketDoesNotDiscardActiveGeometryRoute()
    {
        var controller = new MapObstacleAvoidanceController();
        var planned = LeftStep();
        var threat = Geometry(left: 8d, right: 300d, forward: 100d);

        var beforePacket = controller.Decide(
            planned,
            threat,
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);
        var packetTick = controller.Decide(
            planned,
            threat with { IsNewSample = false },
            horizontalSpeed: 250d,
            physicalOverride: true,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);
        var afterPacket = controller.Decide(
            planned,
            threat with { SampleTimestamp = 2, IsNewSample = true },
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);

        Assert.Equal(MovementKeys.Right, beforePacket.AdjustedStep.Movement);
        Assert.Equal(planned, packetTick.AdjustedStep);
        Assert.True(packetTick.IsPhysicalOverride);
        Assert.Equal(MovementKeys.Right, afterPacket.AdjustedStep.Movement);
        Assert.False(afterPacket.RequiresPlannerRebase);
    }

    [Fact]
    public void Decide_StaleAfterAvoidanceFailsOpenButRequestsOneShotPlannerRebase()
    {
        var controller = new MapObstacleAvoidanceController();
        var planned = LeftStep();
        var active = controller.Decide(
            planned,
            Geometry(left: 10d, right: 100d, forward: 100d),
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);
        var staleGeometry = new FilteredMapObstacleObservation
        {
            IsReady = false,
            IsSupported = true,
            Status = MapObstacleFilterStatus.Stale,
        };

        var firstStale = controller.Decide(
            planned,
            staleGeometry,
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);
        var repeatedStale = controller.Decide(
            planned,
            staleGeometry,
            horizontalSpeed: 250d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: false);

        Assert.True(active.ShouldFreezePlanner);
        Assert.Equal(MovementKeys.None, firstStale.AdjustedStep.Movement);
        Assert.Equal(SideObstacleAvoidanceState.Stale, firstStale.SideState);
        Assert.True(firstStale.ShouldFreezePlanner);
        Assert.True(firstStale.RequiresPlannerRebase);
        Assert.False(repeatedStale.RequiresPlannerRebase);
    }

    [Theory]
    [InlineData((int)MapObstacleFilterStatus.None, SideObstacleAvoidanceState.WaitingForGeometry, LowHeadroomAvoidanceState.WaitingForGeometry)]
    [InlineData((int)MapObstacleFilterStatus.Stale, SideObstacleAvoidanceState.Stale, LowHeadroomAvoidanceState.Stale)]
    [InlineData((int)MapObstacleFilterStatus.Invalid, SideObstacleAvoidanceState.WaitingForGeometry, LowHeadroomAvoidanceState.WaitingForGeometry)]
    public void Decide_UnreadyGeometryFailsOpenWithHealthState(
        int filterStatusValue,
        SideObstacleAvoidanceState expectedSide,
        LowHeadroomAvoidanceState expectedHead)
    {
        var controller = new MapObstacleAvoidanceController();
        var planned = LeftStep();
        var geometry = new FilteredMapObstacleObservation
        {
            IsReady = false,
            IsSupported = true,
            Status = (MapObstacleFilterStatus)filterStatusValue,
        };

        var decision = controller.Decide(
            planned,
            geometry,
            horizontalSpeed: 300d,
            physicalOverride: false,
            useSideObstacleAvoidance: true,
            useLowHeadroomAvoidance: true);

        Assert.Equal(planned, decision.AdjustedStep);
        Assert.Equal(expectedSide, decision.SideState);
        Assert.Equal(expectedHead, decision.LowHeadroomState);
        Assert.False(decision.SuppressJump);
        Assert.False(decision.ShouldFreezePlanner);
    }

    private static FilteredMapObstacleObservation Geometry(
        double left = 400d,
        double right = 400d,
        double forward = 400d,
        double overhead = 400d,
        double leftOverhead = 400d,
        double rightOverhead = 400d,
        double? forwardLeft = null,
        double? forwardRight = null,
        double? originX = null,
        double? originY = null,
        double? forwardX = null,
        double? forwardY = null,
        long timestamp = 1) =>
        new()
        {
            IsReady = true,
            IsNewSample = true,
            IsSupported = true,
            Status = MapObstacleFilterStatus.Ready,
            CurrentMapName = "de_dust2",
            SampleTimestamp = timestamp,
            LeftClearance = left,
            RightClearance = right,
            ForwardClearance = forward,
            ForwardLeftClearance = forwardLeft ?? 400d,
            ForwardRightClearance = forwardRight ?? 400d,
            OverheadClearance = overhead,
            LeftOverheadClearance = leftOverhead,
            RightOverheadClearance = rightOverhead,
            HasProbeFrame = originX.HasValue && originY.HasValue &&
                            forwardX.HasValue && forwardY.HasValue,
            SourceOriginX = originX ?? 0d,
            SourceOriginY = originY ?? 0d,
            ProbeForwardX = forwardX ?? 0d,
            ProbeForwardY = forwardY ?? 0d,
        };

    private static MomentumStrafeStep LeftStep(
        int mouseDelta = -4,
        int offset = -4) =>
        new(
            MovementKeys.Left,
            mouseDelta,
            StraightComboPhase.LeftArc,
            offset,
            CompletesCycle: true,
            PredictedSpeed: 300d,
            PredictedExtremumDegrees: 4d,
            GainScale: 1d);

    private static MomentumStrafeStep RightStep(
        int mouseDelta = 4,
        int offset = 4) =>
        new(
            MovementKeys.Right,
            mouseDelta,
            StraightComboPhase.RightArc,
            offset,
            CompletesCycle: true,
            PredictedSpeed: 300d,
            PredictedExtremumDegrees: 4d,
            GainScale: 1d);
}
