using System.Diagnostics;
using CS2Utility.Core.Models;
using CS2Utility.Core.Services.BunnyHop;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class GameMovementTelemetryFilterTests
{
    private static readonly long Epoch = Stopwatch.Frequency * 10L;

    [Fact]
    public void SteadyTelemetry_WarmsUpAndConvergesWithoutInventingMotion()
    {
        var filter = CreateFilter();
        FilteredGameMovementTelemetry result = default;

        for (var index = 0; index < 6; index++)
        {
            var timestamp = Epoch + MillisecondsToTicks(index * 4d);
            result = filter.Observe(
                new GameMovementTelemetry(300d, 0d, 12d),
                timestamp,
                timestamp,
                GameMovementTelemetryPhase.Airborne);
        }

        Assert.True(result.IsReady);
        Assert.Equal(GameMovementTelemetryFilterStatus.Ready, result.Status);
        Assert.InRange(result.Confidence, 0.8d, 1d);
        Assert.InRange(result.HorizontalSpeed, 299.999d, 300.001d);
        Assert.InRange(Math.Abs(result.AccelerationMagnitude), 0d, 0.001d);
        Assert.InRange(Math.Abs(result.ViewYawRateDegreesPerSecond), 0d, 0.001d);
        Assert.InRange(result.PredictionHorizon, TimeSpan.Zero, TimeSpan.FromMilliseconds(20));
    }

    [Fact]
    public void CoherentOldOrigin_IsExposedForSpatialRouteFeedback()
    {
        var filter = CreateFilter();
        var environment = new GameMovementEnvironmentTelemetry(
            fallVelocity: 0d,
            groundNormalX: 0d,
            groundNormalY: 0d,
            groundNormalZ: 1d,
            surfaceFriction: 1d,
            stamina: 0d,
            oldOriginZ: 12d,
            commandTick: 100,
            lastLandedTick: 90,
            lastLandedFraction: 0.25d,
            lastJumpTick: 95,
            lastJumpFraction: 0.5d,
            maxJumpHeightLastJump: 57d,
            velocityMultiplierAtJumpStart: 1d,
            wasSurfing: false,
            hasOldOrigin: true,
            oldOriginX: 123.5d,
            oldOriginY: -456.25d);
        var telemetry = new GameMovementTelemetry(
            300d,
            0d,
            100d,
            viewYawDegrees: 0d,
            isOnGround: false,
            environment);

        var first = filter.Observe(
            telemetry,
            Epoch,
            Epoch,
            GameMovementTelemetryPhase.Airborne);
        var duplicate = filter.Observe(
            telemetry,
            Epoch + MillisecondsToTicks(4d),
            Epoch + MillisecondsToTicks(4d),
            GameMovementTelemetryPhase.Airborne);

        Assert.True(first.HasOriginTelemetry);
        Assert.Equal(123.5d, first.OriginX);
        Assert.Equal(-456.25d, first.OriginY);
        Assert.True(duplicate.HasOriginTelemetry);
        Assert.Equal(123.5d, duplicate.OriginX);
        Assert.Equal(-456.25d, duplicate.OriginY);
    }

    [Fact]
    public void CircularYaw_UnwrapsAcrossBoundaryWithoutFalseAngularSpike()
    {
        var filter = CreateFilter();
        var yawSamples = new[] { 178d, 179d, -179d, -178d, -177d, -176d, -175d };
        FilteredGameMovementTelemetry result = default;

        for (var index = 0; index < yawSamples.Length; index++)
        {
            var timestamp = Epoch + MillisecondsToTicks(index * 8d);
            result = filter.Observe(300d, 0d, yawSamples[index], timestamp, timestamp);
            Assert.NotEqual(GameMovementTelemetryFilterStatus.AngularOutlier, result.Status);
        }

        Assert.True(result.IsReady);
        Assert.True(result.UnwrappedViewYawDegrees > 180d);
        Assert.InRange(result.ViewYawDegrees, -180d, -170d);
        Assert.InRange(result.ViewYawRateDegreesPerSecond, 0d, 300d);
    }

    [Fact]
    public void HampelGate_RejectsSingleVelocitySpikeAndResetsWarmup()
    {
        var filter = CreateFilter();
        WarmSteady(filter);
        var spikeTimestamp = Epoch + MillisecondsToTicks(28d);

        var rejected = filter.Observe(1_200d, 0d, 0d, spikeTimestamp, spikeTimestamp);

        Assert.False(rejected.IsReady);
        Assert.False(rejected.SampleAccepted);
        Assert.Equal(GameMovementTelemetryFilterStatus.VelocityOutlier, rejected.Status);

        var recoveryTimestamp = spikeTimestamp + MillisecondsToTicks(4d);
        var recovery = filter.Observe(300d, 0d, 0d, recoveryTimestamp, recoveryTimestamp);
        Assert.Equal(GameMovementTelemetryFilterStatus.WarmingUp, recovery.Status);
        Assert.Equal(1, recovery.AcceptedSampleCount);
    }

    [Fact]
    public void KinematicGates_RejectAccelerationAndYawJump()
    {
        var accelerationFilter = CreateFilter();
        accelerationFilter.Observe(300d, 0d, 0d, Epoch, Epoch);
        var second = Epoch + MillisecondsToTicks(8d);
        var acceleration = accelerationFilter.Observe(500d, 0d, 0d, second, second);

        Assert.Equal(GameMovementTelemetryFilterStatus.AccelerationOutlier, acceleration.Status);
        Assert.False(acceleration.IsReady);

        var yawFilter = CreateFilter();
        yawFilter.Observe(300d, 0d, 0d, Epoch, Epoch);
        var yaw = yawFilter.Observe(300d, 0d, 100d, second, second);

        Assert.Equal(GameMovementTelemetryFilterStatus.AngularOutlier, yaw.Status);
        Assert.False(yaw.IsReady);
    }

    [Fact]
    public void NonFiniteAndExcessiveJerk_ResetBeforeContaminatingState()
    {
        var nonFiniteFilter = CreateFilter();
        var nonFinite = nonFiniteFilter.Observe(double.NaN, 0d, 0d, Epoch, Epoch);
        Assert.Equal(GameMovementTelemetryFilterStatus.NonFinite, nonFinite.Status);
        Assert.False(nonFinite.SampleAccepted);

        var jerkFilter = new GameMovementTelemetryFilter(
            maximumSampleAge: TimeSpan.FromMilliseconds(50),
            maximumPredictionHorizon: TimeSpan.FromMilliseconds(20),
            maximumJerk: 1_000d);
        WarmSteady(jerkFilter);
        var firstChange = Epoch + MillisecondsToTicks(32d);
        Assert.True(jerkFilter.Observe(320d, 0d, 0d, firstChange, firstChange).SampleAccepted);
        var secondChange = firstChange + MillisecondsToTicks(8d);
        var jerk = jerkFilter.Observe(340d, 0d, 0d, secondChange, secondChange);

        Assert.Equal(GameMovementTelemetryFilterStatus.JerkOutlier, jerk.Status);
        Assert.False(jerk.IsReady);
        Assert.False(jerk.SampleAccepted);
    }

    [Fact]
    public void DuplicateTimestamp_DoesNotAdvanceWarmupButCanReuseFreshFilteredState()
    {
        var filter = CreateFilter();
        var telemetry = new GameMovementTelemetry(300d, 0d, 0d);
        var first = filter.Observe(telemetry, Epoch, Epoch);
        var duplicate = filter.Observe(telemetry, Epoch, Epoch + MillisecondsToTicks(2d));

        Assert.Equal(1, first.AcceptedSampleCount);
        Assert.Equal(1, duplicate.AcceptedSampleCount);
        Assert.False(duplicate.SampleAccepted);
        Assert.Equal(GameMovementTelemetryFilterStatus.Duplicate, duplicate.Status);

        WarmSteady(filter, firstIndex: 1);
        var latest = Epoch + MillisecondsToTicks(24d);
        var freshDuplicate = filter.Observe(telemetry, latest, latest + MillisecondsToTicks(2d));
        Assert.True(freshDuplicate.IsReady);
        Assert.Equal(GameMovementTelemetryFilterStatus.Duplicate, freshDuplicate.Status);
    }

    [Fact]
    public void StaleRegressionAndLargeGap_ResetStateFailClosed()
    {
        var staleFilter = CreateFilter();
        var stale = staleFilter.Observe(
            300d,
            0d,
            0d,
            Epoch,
            Epoch + MillisecondsToTicks(51d));
        Assert.Equal(GameMovementTelemetryFilterStatus.Stale, stale.Status);

        var regressionFilter = CreateFilter();
        regressionFilter.Observe(300d, 0d, 0d, Epoch + 10, Epoch + 10);
        var regression = regressionFilter.Observe(300d, 0d, 0d, Epoch + 9, Epoch + 11);
        Assert.Equal(GameMovementTelemetryFilterStatus.TimestampRegression, regression.Status);

        var gapFilter = CreateFilter(maximumGap: TimeSpan.FromMilliseconds(30));
        gapFilter.Observe(300d, 0d, 0d, Epoch, Epoch);
        var afterGapTimestamp = Epoch + MillisecondsToTicks(31d);
        var afterGap = gapFilter.Observe(300d, 0d, 0d, afterGapTimestamp, afterGapTimestamp);
        Assert.Equal(GameMovementTelemetryFilterStatus.GapReset, afterGap.Status);
        Assert.Equal(1, afterGap.AcceptedSampleCount);
        Assert.False(afterGap.IsReady);
    }

    [Fact]
    public void GradualAcceleration_IsSmoothedAndPredictionStaysBounded()
    {
        var filter = CreateFilter();
        FilteredGameMovementTelemetry result = default;

        for (var index = 0; index < 10; index++)
        {
            var timestamp = Epoch + MillisecondsToTicks(index * 8d);
            result = filter.Observe(
                250d + (index * 2d),
                index * 0.5d,
                index * 0.2d,
                timestamp,
                timestamp);
        }

        var lastTimestamp = Epoch + MillisecondsToTicks(72d);
        result = filter.Observe(
            268d,
            4.5d,
            1.8d,
            lastTimestamp,
            lastTimestamp + MillisecondsToTicks(12d));

        Assert.True(result.IsReady);
        Assert.InRange(result.AccelerationMagnitude, 1d, 2_000d);
        Assert.InRange(result.PredictionHorizon, TimeSpan.FromMilliseconds(15d), TimeSpan.FromMilliseconds(20d));
        Assert.True(result.PredictedHorizontalSpeed >= result.HorizontalSpeed);
        Assert.True(result.PredictedViewYawDegrees > result.ViewYawDegrees);
    }

    [Fact]
    public void GroundContact_EmitsOneRebaseBoundaryAndRequiresFreshWarmup()
    {
        var filter = CreateFilter();
        WarmSteady(filter);
        var contactTimestamp = Epoch + MillisecondsToTicks(28d);

        var contact = filter.Observe(
            300d,
            0d,
            0d,
            contactTimestamp,
            contactTimestamp,
            GameMovementTelemetryPhase.GroundContact);

        Assert.True(contact.ShouldRebase);
        Assert.False(contact.IsReady);
        Assert.Equal(1, contact.LandingSequence);
        Assert.Equal(GameMovementTelemetryFilterStatus.GroundContact, contact.Status);

        var airborneTimestamp = contactTimestamp + MillisecondsToTicks(4d);
        var airborne = filter.Observe(
            300d,
            0d,
            0d,
            airborneTimestamp,
            airborneTimestamp,
            GameMovementTelemetryPhase.Airborne);
        Assert.False(airborne.IsReady);
        Assert.Equal(1, airborne.AcceptedSampleCount);
        Assert.Equal(1, airborne.LandingSequence);
    }

    [Fact]
    public void VelocityChangeCadence_ProducesBoundedPhysicsTickPhaseAndQuality()
    {
        var filter = CreateFilter();
        FilteredGameMovementTelemetry result = default;

        for (var index = 0; index < 8; index++)
        {
            var timestamp = Epoch + MillisecondsToTicks(index * 15.625d);
            result = filter.Observe(300d + index, index * 0.25d, 0d, timestamp, timestamp);
        }

        Assert.True(result.IsReady);
        Assert.InRange(result.TickConfidence, 0.5d, 1d);
        Assert.InRange(result.PhysicsTickPhase, 0d, 1d);
    }

    [Fact]
    public void PartialEnvironment_DoesNotDisableBaseAdaptiveFilter()
    {
        var filter = CreateFilter();
        FilteredGameMovementTelemetry result = default;
        var partialEnvironment = Environment(
            commandTick: -1,
            hasGroundSurface: false,
            hasStamina: false,
            hasTickTelemetry: false);

        for (var index = 0; index < 6; index++)
        {
            var timestamp = Epoch + MillisecondsToTicks(index * 4d);
            var telemetry = new GameMovementTelemetry(
                300d,
                0d,
                velocityZ: 120d,
                viewYawDegrees: 0d,
                isOnGround: false,
                environment: partialEnvironment);
            result = filter.Observe(telemetry, timestamp, timestamp);
        }

        Assert.True(result.IsReady);
        Assert.True(result.HasEnvironmentTelemetry);
        Assert.False(result.HasTerrainTelemetry);
        Assert.False(result.HasStaminaTelemetry);
        Assert.False(result.UsesExactCommandTick);
        Assert.Equal(GameMovementVerticalPhase.Ascending, result.VerticalPhase);
        Assert.Equal(120d, result.VelocityZ);
    }

    [Fact]
    public void ExactCommandTicks_DriveWarmupAndOverrideVelocityCadenceHeuristic()
    {
        var filter = CreateFilter();
        FilteredGameMovementTelemetry result = default;

        for (var index = 0; index < 6; index++)
        {
            var timestamp = Epoch + MillisecondsToTicks(index * 15.625d);
            var telemetry = TelemetryWithEnvironment(
                commandTick: 1_000 + index,
                lastLandedTick: 990,
                lastJumpTick: 995,
                velocityX: 300d,
                velocityZ: index < 3 ? 100d : -100d,
                onGround: false);
            result = filter.Observe(telemetry, timestamp, timestamp);
        }

        Assert.True(result.IsReady);
        Assert.True(result.UsesExactCommandTick);
        Assert.Equal(1_005, result.CommandTick);
        Assert.InRange(result.EstimatedPhysicsTickInterval.TotalMilliseconds, 15.4d, 15.9d);
        Assert.InRange(result.PredictionHorizon.TotalMilliseconds, 15.4d, 15.9d);
        Assert.InRange(result.TickConfidence, 0.7d, 1d);
        Assert.Equal(GameMovementVerticalPhase.Descending, result.VerticalPhase);
    }

    [Fact]
    public void RepeatedCommandTick_DoesNotArtificiallyCompleteWarmup()
    {
        var filter = CreateFilter();
        FilteredGameMovementTelemetry result = default;

        for (var index = 0; index < 8; index++)
        {
            var timestamp = Epoch + MillisecondsToTicks(index * 4d);
            result = filter.Observe(
                TelemetryWithEnvironment(500, 490, 495, velocityX: 300d, velocityZ: 100d, onGround: false),
                timestamp,
                timestamp);
        }

        Assert.False(result.IsReady);
        Assert.Equal(1, result.AcceptedSampleCount);
        Assert.True(result.UsesExactCommandTick);
        Assert.Equal(GameMovementTelemetryFilterStatus.Duplicate, result.Status);
        Assert.False(result.SampleAccepted);
        Assert.Equal(0d, result.Confidence);
    }

    [Fact]
    public void CommandTickRegressionAndGap_ResetFailClosed()
    {
        var regressionFilter = CreateFilter();
        regressionFilter.Observe(
            TelemetryWithEnvironment(100, 90, 95, 300d, 100d, false),
            Epoch,
            Epoch);
        var secondTimestamp = Epoch + MillisecondsToTicks(15.625d);
        var regression = regressionFilter.Observe(
            TelemetryWithEnvironment(99, 90, 95, 300d, 100d, false),
            secondTimestamp,
            secondTimestamp);
        Assert.Equal(GameMovementTelemetryFilterStatus.CommandTickRegression, regression.Status);
        Assert.False(regression.IsReady);

        var gapFilter = CreateFilter();
        gapFilter.Observe(
            TelemetryWithEnvironment(100, 90, 95, 300d, 100d, false),
            Epoch,
            Epoch);
        var gapTimestamp = Epoch + MillisecondsToTicks(20d);
        var gap = gapFilter.Observe(
            TelemetryWithEnvironment(117, 90, 95, 300d, 100d, false),
            gapTimestamp,
            gapTimestamp);
        Assert.Equal(GameMovementTelemetryFilterStatus.CommandTickGap, gap.Status);
        Assert.False(gap.IsReady);
        Assert.Equal(1, gap.AcceptedSampleCount);
    }

    [Fact]
    public void GroundContact_PreservesCoherentExactTickSynchronization()
    {
        var filter = CreateFilter();
        FilteredGameMovementTelemetry airborne = default;
        for (var index = 0; index < 5; index++)
        {
            var timestamp = Epoch + MillisecondsToTicks(index * 15.625d);
            airborne = filter.Observe(
                TelemetryWithEnvironment(200 + index, 190, 195, 300d, -100d, false),
                timestamp,
                timestamp);
        }

        Assert.True(airborne.IsReady);
        var intervalBefore = airborne.EstimatedPhysicsTickInterval;
        var contactTimestamp = Epoch + MillisecondsToTicks(5d * 15.625d);
        var contact = filter.Observe(
            TelemetryWithEnvironment(205, 205, 195, 300d, 0d, true),
            contactTimestamp,
            contactTimestamp);

        Assert.True(contact.ShouldRebase);
        Assert.False(contact.IsReady);
        Assert.True(contact.UsesExactCommandTick);
        Assert.Equal(1, contact.LandingSequence);
        Assert.Equal(GameMovementVerticalPhase.Grounded, contact.VerticalPhase);
        Assert.InRange(
            Math.Abs((contact.EstimatedPhysicsTickInterval - intervalBefore).TotalMilliseconds),
            0d,
            0.25d);
        Assert.True(contact.LandingTimingConfidence > 0.8d);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ReadyExactTickPipeline_ResumesReadyAcrossZeroToTwoGroundTicks(int groundTicks)
    {
        var filter = CreateFilter();
        const int firstCommandTick = 1_000;
        var ready = WarmExactTicks(filter, firstCommandTick);

        Assert.True(ready.IsReady);
        var landingCommandTick = firstCommandTick + 5;
        for (var groundIndex = 0; groundIndex < groundTicks; groundIndex++)
        {
            var commandTick = landingCommandTick + groundIndex;
            var timestamp = ExactTickTimestamp(commandTick - firstCommandTick);
            var ground = filter.Observe(
                TelemetryWithEnvironment(
                    commandTick,
                    lastLandedTick: landingCommandTick,
                    lastJumpTick: firstCommandTick - 5,
                    velocityX: 300d,
                    velocityZ: 0d,
                    onGround: true),
                timestamp,
                timestamp);

            Assert.False(ground.IsReady);
            Assert.False(ground.SampleAccepted);
            Assert.Equal(0d, ground.AccelerationMagnitude);
            Assert.Equal(0d, ground.JerkMagnitude);
            Assert.Equal(0d, ground.ViewYawRateDegreesPerSecond);
            Assert.Equal(0d, ground.HeadingRateDegreesPerSecond);
            Assert.Equal(
                groundIndex == 0
                    ? GameMovementTelemetryFilterStatus.GroundContact
                    : GameMovementTelemetryFilterStatus.Grounded,
                ground.Status);
            Assert.Equal(groundIndex == 0, ground.ShouldRebase);
        }

        var jumpCommandTick = landingCommandTick + groundTicks;
        var jumpTimestamp = ExactTickTimestamp(jumpCommandTick - firstCommandTick);
        var jump = filter.Observe(
            TelemetryWithEnvironment(
                jumpCommandTick,
                lastLandedTick: landingCommandTick,
                lastJumpTick: jumpCommandTick,
                velocityX: 300d,
                velocityZ: 120d,
                onGround: false),
            jumpTimestamp,
            jumpTimestamp);

        Assert.True(jump.IsReady);
        Assert.True(jump.SampleAccepted);
        Assert.True(jump.IsJumpBoundary);
        Assert.Equal(GameMovementTelemetryFilterStatus.JumpBoundary, jump.Status);
        Assert.Equal(6, jump.AcceptedSampleCount);
        Assert.Equal(1, jump.LandingSequence);
    }

    [Fact]
    public void CoherentGroundContact_ResetsPreviouslyNonZeroDerivatives()
    {
        var filter = CreateFilter();
        FilteredGameMovementTelemetry ready = default;
        for (var index = 0; index < 6; index++)
        {
            var timestamp = ExactTickTimestamp(index);
            ready = filter.Observe(
                TelemetryWithEnvironment(
                    2_000 + index,
                    lastLandedTick: 1_990,
                    lastJumpTick: 1_995,
                    velocityX: 300d + index,
                    velocityZ: -100d,
                    onGround: false,
                    viewYawDegrees: index * 0.25d),
                timestamp,
                timestamp);
        }

        Assert.True(ready.IsReady);
        Assert.True(ready.AccelerationMagnitude > 0d);
        Assert.True(ready.ViewYawRateDegreesPerSecond > 0d);

        var contactTimestamp = ExactTickTimestamp(6);
        var contact = filter.Observe(
            TelemetryWithEnvironment(
                2_006,
                lastLandedTick: 2_006,
                lastJumpTick: 1_995,
                velocityX: 305d,
                velocityZ: 0d,
                onGround: true,
                viewYawDegrees: 1.25d),
            contactTimestamp,
            contactTimestamp);

        Assert.False(contact.IsReady);
        Assert.Equal(GameMovementTelemetryFilterStatus.GroundContact, contact.Status);
        Assert.Equal(0d, contact.AccelerationX);
        Assert.Equal(0d, contact.AccelerationY);
        Assert.Equal(0d, contact.JerkMagnitude);
        Assert.Equal(0d, contact.ViewYawRateDegreesPerSecond);
        Assert.Equal(0d, contact.HeadingRateDegreesPerSecond);
    }

    [Fact]
    public void CoherentJumpBoundary_AdoptsPostLandingSpeedAndHeadingWithoutStaleMedian()
    {
        var filter = CreateFilter();
        const int firstCommandTick = 2_500;
        Assert.True(WarmExactTicks(filter, firstCommandTick).IsReady);

        const int landingCommandTick = firstCommandTick + 5;
        var contactTimestamp = ExactTickTimestamp(5);
        var contact = filter.Observe(
            TelemetryWithEnvironment(
                landingCommandTick,
                landingCommandTick,
                firstCommandTick - 5,
                velocityX: 300d,
                velocityZ: 0d,
                onGround: true),
            contactTimestamp,
            contactTimestamp);
        Assert.Equal(GameMovementTelemetryFilterStatus.GroundContact, contact.Status);

        const double postLandingSpeed = 230d;
        const double postLandingHeadingDegrees = 10d;
        var headingRadians = postLandingHeadingDegrees * (Math.PI / 180d);
        var jumpCommandTick = landingCommandTick + 1;
        var jumpTimestamp = ExactTickTimestamp(6);
        var jump = filter.Observe(
            new GameMovementTelemetry(
                postLandingSpeed * Math.Cos(headingRadians),
                postLandingSpeed * Math.Sin(headingRadians),
                velocityZ: 120d,
                viewYawDegrees: postLandingHeadingDegrees,
                isOnGround: false,
                Environment(jumpCommandTick, landingCommandTick, jumpCommandTick)),
            jumpTimestamp,
            jumpTimestamp);

        Assert.True(jump.IsReady);
        Assert.Equal(GameMovementTelemetryFilterStatus.JumpBoundary, jump.Status);
        Assert.InRange(jump.HorizontalSpeed, 229.999d, 230.001d);
        Assert.InRange(jump.VelocityHeadingDegrees, 9.999d, 10.001d);
        Assert.InRange(jump.PredictedHorizontalSpeed, 229.999d, 230.001d);
        Assert.InRange(jump.PredictedVelocityHeadingDegrees, 9.999d, 10.001d);
        Assert.Equal(0d, jump.AccelerationMagnitude);
        Assert.Equal(0d, jump.JerkMagnitude);
        Assert.Equal(0d, jump.ViewYawRateDegreesPerSecond);
        Assert.Equal(0d, jump.HeadingRateDegreesPerSecond);
    }

    [Fact]
    public void GroundDwellBeyondTwoCommandTicks_DiscardsLandingCarryAndWarmsUpAgain()
    {
        var filter = CreateFilter();
        const int firstCommandTick = 3_000;
        Assert.True(WarmExactTicks(filter, firstCommandTick).IsReady);

        const int landingCommandTick = firstCommandTick + 5;
        for (var groundIndex = 0; groundIndex <= 3; groundIndex++)
        {
            var commandTick = landingCommandTick + groundIndex;
            var timestamp = ExactTickTimestamp(commandTick - firstCommandTick);
            var ground = filter.Observe(
                TelemetryWithEnvironment(
                    commandTick,
                    landingCommandTick,
                    firstCommandTick - 5,
                    300d,
                    0d,
                    true),
                timestamp,
                timestamp);
            Assert.False(ground.IsReady);
        }

        var jumpCommandTick = landingCommandTick + 4;
        var jumpTimestamp = ExactTickTimestamp(jumpCommandTick - firstCommandTick);
        var jump = filter.Observe(
            TelemetryWithEnvironment(
                jumpCommandTick,
                landingCommandTick,
                jumpCommandTick,
                300d,
                120d,
                false),
            jumpTimestamp,
            jumpTimestamp);

        Assert.False(jump.IsReady);
        Assert.True(jump.SampleAccepted);
        Assert.Equal(GameMovementTelemetryFilterStatus.JumpBoundary, jump.Status);
        Assert.Equal(1, jump.AcceptedSampleCount);
    }

    [Fact]
    public void LandingCarry_CommandRegressionGapAndAirborneOutlier_FailClosed()
    {
        const int firstCommandTick = 4_000;

        var regressionFilter = CreateFilter();
        Assert.True(WarmExactTicks(regressionFilter, firstCommandTick).IsReady);
        ObserveGroundContact(regressionFilter, firstCommandTick, firstCommandTick + 5);
        var regressionTimestamp = ExactTickTimestamp(6);
        var regression = regressionFilter.Observe(
            TelemetryWithEnvironment(
                firstCommandTick + 4,
                firstCommandTick + 5,
                firstCommandTick - 5,
                300d,
                0d,
                true),
            regressionTimestamp,
            regressionTimestamp);
        Assert.Equal(GameMovementTelemetryFilterStatus.CommandTickRegression, regression.Status);
        Assert.False(regression.IsReady);

        var gapFilter = CreateFilter();
        Assert.True(WarmExactTicks(gapFilter, firstCommandTick).IsReady);
        ObserveGroundContact(gapFilter, firstCommandTick, firstCommandTick + 5);
        var gapCommandTick = firstCommandTick + 22;
        var gapTimestamp = ExactTickTimestamp(6);
        var gap = gapFilter.Observe(
            TelemetryWithEnvironment(
                gapCommandTick,
                firstCommandTick + 5,
                gapCommandTick,
                300d,
                120d,
                false),
            gapTimestamp,
            gapTimestamp);
        Assert.Equal(GameMovementTelemetryFilterStatus.CommandTickGap, gap.Status);
        Assert.False(gap.IsReady);
        Assert.Equal(1, gap.AcceptedSampleCount);

        var outlierFilter = CreateFilter();
        Assert.True(WarmExactTicks(outlierFilter, firstCommandTick).IsReady);
        ObserveGroundContact(outlierFilter, firstCommandTick, firstCommandTick + 5);
        var outlierCommandTick = firstCommandTick + 6;
        var outlierTimestamp = ExactTickTimestamp(6);
        var outlier = outlierFilter.Observe(
            TelemetryWithEnvironment(
                outlierCommandTick,
                firstCommandTick + 5,
                outlierCommandTick,
                1_200d,
                120d,
                false),
            outlierTimestamp,
            outlierTimestamp);
        Assert.Contains(
            outlier.Status,
            new[]
            {
                GameMovementTelemetryFilterStatus.VelocityOutlier,
                GameMovementTelemetryFilterStatus.AccelerationOutlier,
            });
        Assert.False(outlier.IsReady);
        Assert.False(outlier.SampleAccepted);
    }

    [Fact]
    public void StaleRejection_ClearsPreviouslyDecoratedOrigin()
    {
        var filter = CreateFilter();
        var environment = new GameMovementEnvironmentTelemetry(
            fallVelocity: 0d,
            groundNormalX: 0d,
            groundNormalY: 0d,
            groundNormalZ: 1d,
            surfaceFriction: 1d,
            stamina: 0d,
            oldOriginZ: 0d,
            commandTick: 100,
            lastLandedTick: 90,
            lastLandedFraction: 0.25d,
            lastJumpTick: 95,
            lastJumpFraction: 0.5d,
            maxJumpHeightLastJump: 57d,
            velocityMultiplierAtJumpStart: 1d,
            wasSurfing: false,
            hasOldOrigin: true,
            oldOriginX: 321d,
            oldOriginY: -654d);
        var decorated = filter.Observe(
            new GameMovementTelemetry(300d, 0d, 100d, 0d, false, environment),
            Epoch,
            Epoch);
        Assert.True(decorated.HasOriginTelemetry);

        var staleTimestamp = Epoch + MillisecondsToTicks(4d);
        var stale = filter.Observe(
            300d,
            0d,
            0d,
            staleTimestamp,
            staleTimestamp + MillisecondsToTicks(51d));
        Assert.Equal(GameMovementTelemetryFilterStatus.Stale, stale.Status);

        var recoveryTimestamp = Epoch + MillisecondsToTicks(60d);
        var recovery = filter.Observe(300d, 0d, 0d, recoveryTimestamp, recoveryTimestamp);
        Assert.False(recovery.HasOriginTelemetry);
        Assert.Equal(0d, recovery.OriginX);
        Assert.Equal(0d, recovery.OriginY);
        Assert.Equal(1, recovery.AcceptedSampleCount);
    }

    [Fact]
    public void TerrainNormal_IsNormalizedBeforeSlopeIsExposed()
    {
        var filter = CreateFilter();
        var environment = Environment(
            commandTick: -1,
            groundNormalX: 0d,
            groundNormalY: 0.6d,
            groundNormalZ: 0.8d,
            hasTickTelemetry: false);
        var telemetry = new GameMovementTelemetry(300d, 0d, 100d, 0d, false, environment);
        var result = filter.Observe(telemetry, Epoch, Epoch);

        Assert.True(result.HasTerrainTelemetry);
        Assert.InRange(result.GroundSlopeDegrees, 36.86d, 36.88d);
        Assert.Equal(environment.SurfaceFriction, result.SurfaceFriction);
    }

    [Fact]
    public void HotPath_DoesNotAllocateAfterWarmup()
    {
        var filter = CreateFilter();
        WarmSteady(filter);
        var telemetry = new GameMovementTelemetry(300d, 0d, 0d);
        var timestamp = Epoch + MillisecondsToTicks(24d);
        // Cross the tiered-JIT promotion threshold before taking the per-thread
        // allocation baseline; otherwise a concurrent full-suite run can charge
        // runtime bookkeeping to the measured loop even though Observe is zero-GC.
        for (var index = 0; index < 256; index++)
        {
            _ = filter.Observe(telemetry, timestamp, timestamp);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        double sink = 0d;
        for (var index = 0; index < 10_000; index++)
        {
            sink += filter.Observe(telemetry, timestamp, timestamp).HorizontalSpeed;
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.True(sink > 0d);
    }

    private static GameMovementTelemetryFilter CreateFilter(TimeSpan? maximumGap = null) =>
        new(
            maximumSampleAge: TimeSpan.FromMilliseconds(50),
            maximumSampleGap: maximumGap,
            maximumPredictionHorizon: TimeSpan.FromMilliseconds(20),
            actuationLead: TimeSpan.FromMilliseconds(4));

    private static void WarmSteady(GameMovementTelemetryFilter filter, int firstIndex = 0)
    {
        for (var index = firstIndex; index <= 6; index++)
        {
            var timestamp = Epoch + MillisecondsToTicks(index * 4d);
            filter.Observe(300d, 0d, 0d, timestamp, timestamp);
        }
    }

    private static GameMovementTelemetry TelemetryWithEnvironment(
        int commandTick,
        int lastLandedTick,
        int lastJumpTick,
        double velocityX,
        double velocityZ,
        bool onGround,
        double viewYawDegrees = 0d) =>
        new(
            velocityX,
            0d,
            velocityZ,
            viewYawDegrees,
            isOnGround: onGround,
            environment: Environment(commandTick, lastLandedTick, lastJumpTick));

    private static FilteredGameMovementTelemetry WarmExactTicks(
        GameMovementTelemetryFilter filter,
        int firstCommandTick)
    {
        FilteredGameMovementTelemetry result = default;
        for (var index = 0; index < 5; index++)
        {
            var timestamp = ExactTickTimestamp(index);
            result = filter.Observe(
                TelemetryWithEnvironment(
                    firstCommandTick + index,
                    firstCommandTick - 10,
                    firstCommandTick - 5,
                    300d,
                    -100d,
                    false),
                timestamp,
                timestamp);
        }

        return result;
    }

    private static FilteredGameMovementTelemetry ObserveGroundContact(
        GameMovementTelemetryFilter filter,
        int firstCommandTick,
        int landingCommandTick)
    {
        var timestamp = ExactTickTimestamp(landingCommandTick - firstCommandTick);
        return filter.Observe(
            TelemetryWithEnvironment(
                landingCommandTick,
                landingCommandTick,
                firstCommandTick - 5,
                300d,
                0d,
                true),
            timestamp,
            timestamp);
    }

    private static long ExactTickTimestamp(int tickOffset) =>
        Epoch + MillisecondsToTicks(tickOffset * 15.625d);

    private static GameMovementEnvironmentTelemetry Environment(
        int commandTick,
        int lastLandedTick = -1,
        int lastJumpTick = -1,
        double groundNormalX = 0d,
        double groundNormalY = 0d,
        double groundNormalZ = 1d,
        bool hasGroundSurface = true,
        bool hasStamina = true,
        bool hasTickTelemetry = true) =>
        new(
            fallVelocity: 0d,
            groundNormalX,
            groundNormalY,
            groundNormalZ,
            surfaceFriction: 1d,
            stamina: 0d,
            oldOriginZ: 0d,
            commandTick,
            lastLandedTick,
            lastLandedFraction: 0.25d,
            lastJumpTick,
            lastJumpFraction: 0.5d,
            maxJumpHeightLastJump: 57d,
            velocityMultiplierAtJumpStart: 1d,
            wasSurfing: false,
            hasGroundSurface,
            hasStamina,
            hasTickTelemetry,
            hasOldOrigin: false);

    private static long MillisecondsToTicks(double milliseconds) => checked((long)Math.Round(
        milliseconds / 1_000d * Stopwatch.Frequency,
        MidpointRounding.AwayFromZero));
}
