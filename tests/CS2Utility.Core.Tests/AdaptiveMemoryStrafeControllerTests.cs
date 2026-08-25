using System.Diagnostics;
using CS2Utility.Core.Models;
using CS2Utility.Core.Services.BunnyHop;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class AdaptiveMemoryStrafeControllerTests
{
    private static readonly long Timestamp = Stopwatch.Frequency * 20L;

    [Fact]
    public void TryCorrect_UnreadyOrLowConfidenceTelemetry_ReturnsExactPlannerFallback()
    {
        var controller = CreateController();
        var planned = LeftStep();
        var unready = ReadyTelemetry() with { IsReady = false };

        Assert.False(controller.TryCorrect(planned, unready, Timestamp, out var first));
        Assert.Equal(planned, first);
        Assert.Equal(AdaptiveMemoryStrafeStatus.TelemetryNotReady, controller.LastDecision.Status);

        var lowConfidence = ReadyTelemetry() with { Confidence = 0.4d };
        Assert.False(controller.TryCorrect(planned, lowConfidence, Timestamp, out var second));
        Assert.Equal(planned, second);
        Assert.Equal(AdaptiveMemoryStrafeStatus.ConfidenceTooLow, controller.LastDecision.Status);
    }

    [Fact]
    public void TryCorrect_UsesRateFeedForwardAndPreservesAdMousePairing()
    {
        var leftController = CreateController();
        var leftTelemetry = ReadyTelemetry() with
        {
            HeadingRateDegreesPerSecond = 50d,
            ViewYawRateDegreesPerSecond = 0d,
        };

        Assert.True(leftController.TryCorrect(LeftStep(), leftTelemetry, Timestamp, out var left));
        Assert.Equal(MovementKeys.Left, left.Movement);
        Assert.InRange(left.MouseDeltaX, -8, 0);

        var rightController = CreateController();
        var rightTelemetry = ReadyTelemetry() with
        {
            HeadingRateDegreesPerSecond = -50d,
            ViewYawRateDegreesPerSecond = 0d,
        };

        Assert.True(rightController.TryCorrect(RightStep(), rightTelemetry, Timestamp, out var right));
        Assert.Equal(MovementKeys.Right, right.Movement);
        Assert.InRange(right.MouseDeltaX, 0, 8);
    }

    [Fact]
    public void TryCorrect_SelectsSideWithGreaterPredictedSourceAirGain()
    {
        var controller = CreateController();
        var telemetry = ReadyTelemetry() with
        {
            PredictedViewYawDegrees = 0d,
            PredictedVelocityHeadingDegrees = 5d,
        };

        Assert.True(controller.TryCorrect(LeftStep(), telemetry, Timestamp, out var corrected));

        Assert.Equal(MovementKeys.Right, corrected.Movement);
        Assert.Equal(StraightComboPhase.RightArc, corrected.Phase);
        Assert.True(
            controller.LastDecision.ExpectedRightSpeedSquaredGain >
            controller.LastDecision.ExpectedLeftSpeedSquaredGain);
        Assert.Equal(AdaptiveMemoryStrafeStatus.Applied, controller.LastDecision.Status);
    }

    [Fact]
    public void TryCorrect_HardCapsMouseRateAndSlewAcrossRepeatedSteps()
    {
        var controller = CreateController();
        var telemetry = ReadyTelemetry() with
        {
            HeadingRateDegreesPerSecond = 700d,
            ViewYawRateDegreesPerSecond = 0d,
        };

        for (var index = 0; index < 20; index++)
        {
            Assert.True(controller.TryCorrect(LeftStep(), telemetry, Timestamp, out var corrected));
            Assert.InRange(corrected.MouseDeltaX, -8, 0);
            Assert.Equal(MovementKeys.Left, corrected.Movement);
        }
    }

    [Fact]
    public void TryCorrect_SideSwitchPassesThroughNeutralMouseStep()
    {
        var controller = CreateController(minimumSideHoldSteps: 1);
        var neutral = ReadyTelemetry() with { HeadingRateDegreesPerSecond = 50d };
        Assert.True(controller.TryCorrect(LeftStep(), neutral, Timestamp, out var left));
        Assert.True(left.MouseDeltaX < 0);

        var rightFavored = ReadyTelemetry() with
        {
            PredictedViewYawDegrees = 0d,
            PredictedVelocityHeadingDegrees = 5d,
        };
        Assert.True(controller.TryCorrect(LeftStep(), rightFavored, Timestamp, out var switched));

        Assert.Equal(MovementKeys.Right, switched.Movement);
        Assert.Equal(0, switched.MouseDeltaX);
    }

    [Fact]
    public void TryCorrect_RejectsStaleRegressionAndImplausibleHeadingFailClosed()
    {
        var planned = LeftStep();
        var staleController = CreateController();
        var staleNow = Timestamp + MillisecondsToTicks(51d);
        Assert.False(staleController.TryCorrect(planned, ReadyTelemetry(), staleNow, out var stale));
        Assert.Equal(planned, stale);
        Assert.Equal(AdaptiveMemoryStrafeStatus.TelemetryStale, staleController.LastDecision.Status);

        var regressionController = CreateController();
        Assert.True(regressionController.TryCorrect(planned, ReadyTelemetry(), Timestamp, out _));
        var older = ReadyTelemetry() with { SampleTimestamp = Timestamp - 1 };
        Assert.False(regressionController.TryCorrect(planned, older, Timestamp, out var regression));
        Assert.Equal(planned, regression);
        Assert.Equal(AdaptiveMemoryStrafeStatus.TelemetryRegression, regressionController.LastDecision.Status);

        var headingController = CreateController(maximumHeadingError: 2d);
        var heading = ReadyTelemetry() with
        {
            PredictedViewYawDegrees = 0d,
            PredictedVelocityHeadingDegrees = 5d,
        };
        Assert.False(headingController.TryCorrect(planned, heading, Timestamp, out var implausible));
        Assert.Equal(planned, implausible);
        Assert.Equal(AdaptiveMemoryStrafeStatus.HeadingErrorTooLarge, headingController.LastDecision.Status);
    }

    [Fact]
    public void TryCorrect_NoPositiveAirGainFallsBackWithoutMutation()
    {
        var controller = CreateController();
        var planned = LeftStep();
        var telemetry = ReadyTelemetry() with
        {
            PredictedViewYawDegrees = 90d,
            PredictedVelocityHeadingDegrees = 0d,
        };

        Assert.False(controller.TryCorrect(planned, telemetry, Timestamp, out var corrected));
        Assert.Equal(planned, corrected);
        Assert.Equal(AdaptiveMemoryStrafeStatus.NoPositiveGain, controller.LastDecision.Status);
    }

    [Fact]
    public void TerrainStaminaAndVerticalPhase_ScheduleGainWithinHardEnvelope()
    {
        var highController = CreateController();
        var highContext = ReadyTelemetry() with
        {
            HasEnvironmentTelemetry = true,
            HasTerrainTelemetry = true,
            HasStaminaTelemetry = true,
            SurfaceFriction = 4d,
            GroundSlopeDegrees = 0d,
            Stamina = 0d,
            VerticalPhase = GameMovementVerticalPhase.Ascending,
        };
        Assert.True(highController.TryCorrect(LeftStep(), highContext, Timestamp, out _));
        Assert.InRange(highController.LastDecision.EnvironmentGainScale, 1d, 1.25d);

        var lowController = CreateController();
        var lowContext = ReadyTelemetry() with
        {
            HasEnvironmentTelemetry = true,
            HasTerrainTelemetry = true,
            HasStaminaTelemetry = true,
            SurfaceFriction = 0d,
            GroundSlopeDegrees = 90d,
            Stamina = 10_000d,
            VerticalPhase = GameMovementVerticalPhase.Descending,
            LandingTimingConfidence = 1d,
            WasSurfing = true,
        };
        Assert.True(lowController.TryCorrect(LeftStep(), lowContext, Timestamp, out _));
        Assert.InRange(lowController.LastDecision.EnvironmentGainScale, 0.55d, 1d);
        Assert.True(
            lowController.LastDecision.SideSwitchThreshold >
            highController.LastDecision.SideSwitchThreshold);
    }

    [Fact]
    public void MissingEnvironment_KeepsBaseAdaptiveGain()
    {
        var controller = CreateController();

        Assert.True(controller.TryCorrect(LeftStep(), ReadyTelemetry(), Timestamp, out _));

        Assert.Equal(1d, controller.LastDecision.EnvironmentGainScale, precision: 10);
    }

    [Fact]
    public void ExactPhysicsInterval_ScalesPredictedAirAccelerationBudget()
    {
        var sixtyFourTick = CreateController();
        var oneTwentyEightTick = CreateController();
        var telemetry = ReadyTelemetry() with
        {
            PredictedVelocityHeadingDegrees = 2d,
        };

        Assert.True(sixtyFourTick.TryCorrect(
            LeftStep(),
            telemetry with { EstimatedPhysicsTickInterval = TimeSpan.FromSeconds(1d / 64d) },
            Timestamp,
            out _));
        Assert.True(oneTwentyEightTick.TryCorrect(
            LeftStep(),
            telemetry with { EstimatedPhysicsTickInterval = TimeSpan.FromSeconds(1d / 128d) },
            Timestamp,
            out _));

        Assert.Equal(1d, sixtyFourTick.LastDecision.PhysicsTickScale, precision: 5);
        Assert.Equal(0.5d, oneTwentyEightTick.LastDecision.PhysicsTickScale, precision: 5);
        Assert.NotEqual(
            sixtyFourTick.LastDecision.ExpectedLeftSpeedSquaredGain,
            oneTwentyEightTick.LastDecision.ExpectedLeftSpeedSquaredGain);
    }

    [Fact]
    public void ResetForGroundContact_DoesNotForceNextValidStepThroughNeutral()
    {
        var controller = CreateController();
        var leftTelemetry = ReadyTelemetry() with { HeadingRateDegreesPerSecond = 50d };
        Assert.True(controller.TryCorrect(LeftStep(), leftTelemetry, Timestamp, out var left));
        Assert.True(left.MouseDeltaX < 0);

        controller.ResetForGroundContact();

        var rightTelemetry = ReadyTelemetry() with { HeadingRateDegreesPerSecond = -50d };
        Assert.True(controller.TryCorrect(RightStep(), rightTelemetry, Timestamp, out var right));
        Assert.True(right.MouseDeltaX > 0);
    }

    [Fact]
    public void BoundedRoute_AdaptiveOutputNeverAccumulatesBeyondYawCorridor()
    {
        var planner = new MomentumStrafePlanner(
            sensitivity: 1d,
            directionHold: TimeSpan.FromMilliseconds(64),
            stepInterval: TimeSpan.FromMilliseconds(4),
            maximumMouseStep: 64,
            maximumYawDegreesPerSecond: 48d);
        var controller = CreateController(minimumSideHoldSteps: 1);
        var deliveredOffset = 0;
        var sawAdaptiveCount = false;
        var timestamp = Timestamp;

        for (var cycle = 0; cycle < 24; cycle++)
        {
            MomentumStrafeStep planned;
            do
            {
                planned = planner.NextStep();
                timestamp++;
                var viewYaw = NormalizeDegrees(-deliveredOffset * 0.022d);
                var courseError = cycle % 2 == 0 ? 0.5d : -0.5d;
                var telemetry = ReadyTelemetry() with
                {
                    SampleTimestamp = timestamp,
                    NowTimestamp = timestamp,
                    ViewYawDegrees = viewYaw,
                    PredictedViewYawDegrees = viewYaw,
                    VelocityHeadingDegrees = courseError,
                    PredictedVelocityHeadingDegrees = courseError,
                    HeadingRateDegreesPerSecond = courseError > 0d ? 45d : -45d,
                };

                MomentumStrafeStep output;
                if (!controller.TryCorrect(
                        planned,
                        telemetry,
                        timestamp,
                        deliveredOffset,
                        out output))
                {
                    output = controller.RecoverBoundedRoute(planned, deliveredOffset);
                }

                sawAdaptiveCount |= output.MouseDeltaX != planned.MouseDeltaX;
                deliveredOffset = checked(deliveredOffset + output.MouseDeltaX);
                Assert.InRange(Math.Abs(output.MouseDeltaX), 0, 8);
                Assert.True(output.Movement is MovementKeys.None or MovementKeys.Left or MovementKeys.Right);
            }
            while (!planned.CompletesCycle);

            Assert.InRange(Math.Abs(deliveredOffset * 0.022d), 0d, 10d);
        }

        Assert.True(sawAdaptiveCount);
    }

    [Fact]
    public void RouteLock_TelemetryFailureHoldsNeutralWithoutTrustingAttemptedCounts()
    {
        var controller = CreateController(minimumSideHoldSteps: 1);
        var opening = LeftStep();
        var telemetry = ReadyTelemetry() with
        {
            HeadingRateDegreesPerSecond = 50d,
        };

        Assert.True(controller.TryCorrect(
            opening,
            telemetry,
            Timestamp,
            deliveredCycleOffsetX: 0,
            out var adaptiveOpening));
        Assert.NotEqual(opening.MouseDeltaX, adaptiveOpening.MouseDeltaX);
        var deliveredOffset = adaptiveOpening.MouseDeltaX;

        var closing = RightStep() with
        {
            OffsetX = 0,
            CompletesCycle = true,
        };
        var missing = telemetry with { IsReady = false };
        Assert.False(controller.TryCorrect(
            closing,
            missing,
            Timestamp + 1,
            deliveredOffset,
            out _));

        var compensated = controller.RecoverBoundedRoute(closing, deliveredOffset);
        Assert.NotEqual(0, deliveredOffset);
        Assert.Equal(MovementKeys.None, compensated.Movement);
        Assert.Equal(0, compensated.MouseDeltaX);
        Assert.Equal(StraightComboPhase.RouteAligning, compensated.Phase);
    }

    [Fact]
    public void BoundedRoute_SaturatedOneSidedStateRecentersCameraInsteadOfHoldingZero()
    {
        var controller = CreateController(minimumSideHoldSteps: 1);
        controller.ResetForPhysicalHandoff(0d);
        var telemetry = ReadyTelemetry() with
        {
            SampleTimestamp = Timestamp + 1,
            NowTimestamp = Timestamp + 1,
            VelocityX = 250d,
            HorizontalSpeed = 250d,
            PredictedHorizontalSpeed = 250d,
            ViewYawDegrees = 6.53968d,
            RawViewYawDegrees = 6.53968d,
            PredictedViewYawDegrees = 6.53968d,
            VelocityHeadingDegrees = 0.347481d,
            PredictedVelocityHeadingDegrees = 0.347481d,
        };

        Assert.True(controller.TryCorrect(
            LeftStep(),
            telemetry,
            Timestamp + 1,
            deliveredCycleOffsetX: 454,
            out var corrected));

        Assert.Equal(MovementKeys.None, corrected.Movement);
        Assert.Equal(StraightComboPhase.RouteAligning, corrected.Phase);
        Assert.True(corrected.MouseDeltaX > 0);
        Assert.True(Math.Abs(controller.LastDecision.ViewRouteErrorDegrees) > 6d);
    }

    [Fact]
    public void BoundedRoute_SameCommandTickHoldsCurrentADAndDoesNotReplayMouse()
    {
        var controller = CreateController(minimumSideHoldSteps: 1);
        controller.ResetForPhysicalHandoff(0d);
        var firstTelemetry = ReadyTelemetry() with
        {
            RawViewYawDegrees = 0d,
            PredictedVelocityHeadingDegrees = 2d,
            VelocityHeadingDegrees = 2d,
            UsesExactCommandTick = true,
            CommandTick = 1_000,
            EstimatedPhysicsTickInterval = TimeSpan.FromSeconds(1d / 64d),
        };

        Assert.True(controller.TryCorrect(
            LeftStep(),
            firstTelemetry,
            Timestamp,
            deliveredCycleOffsetX: 0,
            out var first));
        var duplicate = firstTelemetry with
        {
            SampleTimestamp = Timestamp + 1,
            NowTimestamp = Timestamp + 1,
            SampleAccepted = false,
            Status = GameMovementTelemetryFilterStatus.Duplicate,
        };

        Assert.True(controller.TryCorrect(
            RightStep(),
            duplicate,
            Timestamp + 1,
            deliveredCycleOffsetX: first.MouseDeltaX,
            out var held));

        Assert.Equal(first.Movement, held.Movement);
        Assert.Equal(0, held.MouseDeltaX);
        Assert.Equal(AdaptiveMemoryStrafeStatus.WaitingForFreshTick, controller.LastDecision.Status);
    }

    [Fact]
    public void ExactCommandTick_TransientGapDoesNotReopenConsumedTick()
    {
        var controller = CreateController(minimumSideHoldSteps: 1);
        var telemetry = ReadyTelemetry() with
        {
            RawViewYawDegrees = 0d,
            UsesExactCommandTick = true,
            CommandTick = 2_000,
            EstimatedPhysicsTickInterval = TimeSpan.FromSeconds(1d / 64d),
        };

        Assert.True(controller.TryCorrect(
            LeftStep(),
            telemetry,
            Timestamp,
            deliveredCycleOffsetX: 0,
            out var applied));
        Assert.NotEqual(0, applied.MouseDeltaX);

        controller.ResetForTelemetryGap();
        var sameTickAfterGap = telemetry with
        {
            SampleTimestamp = Timestamp + 1,
            NowTimestamp = Timestamp + 1,
            SampleAccepted = false,
            Status = GameMovementTelemetryFilterStatus.Duplicate,
        };

        Assert.True(controller.TryCorrect(
            RightStep(),
            sameTickAfterGap,
            Timestamp + 1,
            deliveredCycleOffsetX: applied.MouseDeltaX,
            out var held));
        Assert.Equal(MovementKeys.None, held.Movement);
        Assert.Equal(0, held.MouseDeltaX);
        Assert.Equal(AdaptiveMemoryStrafeStatus.WaitingForFreshTick, controller.LastDecision.Status);
    }

    [Fact]
    public void OriginDiscontinuity_EmitsNeutralRebaseAndAdoptsNewRoute()
    {
        var controller = CreateController(minimumSideHoldSteps: 1);
        var tickInterval = TimeSpan.FromSeconds(1d / 64d);
        var first = ReadyTelemetry() with
        {
            RawViewYawDegrees = 0d,
            HasOriginTelemetry = true,
            OriginX = 100d,
            OriginY = 200d,
            UsesExactCommandTick = true,
            CommandTick = 10_000,
            EstimatedPhysicsTickInterval = tickInterval,
        };
        Assert.True(controller.TryCorrect(
            LeftStep(),
            first,
            Timestamp,
            deliveredCycleOffsetX: 0,
            out _));

        var coherentTimestamp = Timestamp + MillisecondsToTicks(tickInterval.TotalMilliseconds);
        var coherent = first with
        {
            SampleTimestamp = coherentTimestamp,
            NowTimestamp = coherentTimestamp,
            OriginX = 105d,
            CommandTick = 10_001,
        };
        Assert.True(controller.TryCorrect(
            RightStep(),
            coherent,
            coherentTimestamp,
            deliveredCycleOffsetX: 0,
            out _));
        Assert.False(controller.LastDecision.RequiresPlannerRebase);

        var teleportedTimestamp = coherentTimestamp + MillisecondsToTicks(tickInterval.TotalMilliseconds);
        var teleported = coherent with
        {
            SampleTimestamp = teleportedTimestamp,
            NowTimestamp = teleportedTimestamp,
            RawViewYawDegrees = 35d,
            ViewYawDegrees = 35d,
            PredictedViewYawDegrees = 35d,
            VelocityHeadingDegrees = 35d,
            PredictedVelocityHeadingDegrees = 35d,
            OriginX = 4_096d,
            OriginY = -2_048d,
            CommandTick = 10_002,
        };
        Assert.True(controller.TryCorrect(
            LeftStep(),
            teleported,
            teleportedTimestamp,
            deliveredCycleOffsetX: 19,
            out var rebased));
        Assert.Equal(MovementKeys.None, rebased.Movement);
        Assert.Equal(0, rebased.MouseDeltaX);
        Assert.True(controller.LastDecision.RequiresPlannerRebase);
        Assert.Equal(35d, controller.LastDecision.RouteHeadingDegrees, precision: 8);
        Assert.Equal(0d, controller.LastDecision.CrossTrackErrorUnits, precision: 8);

        var headingRadians = 35d * (Math.PI / 180d);
        var resumedTimestamp = teleportedTimestamp + MillisecondsToTicks(tickInterval.TotalMilliseconds);
        var resumed = teleported with
        {
            SampleTimestamp = resumedTimestamp,
            NowTimestamp = resumedTimestamp,
            OriginX = teleported.OriginX + (5d * Math.Cos(headingRadians)),
            OriginY = teleported.OriginY + (5d * Math.Sin(headingRadians)),
            CommandTick = 10_003,
        };
        Assert.True(controller.TryCorrect(
            RightStep(),
            resumed,
            resumedTimestamp,
            deliveredCycleOffsetX: 0,
            out _));
        Assert.False(controller.LastDecision.RequiresPlannerRebase);
        Assert.InRange(Math.Abs(controller.LastDecision.CrossTrackErrorUnits), 0d, 0.000_001d);
    }

    [Fact]
    public void BoundedRoute_CorridorUsesObservedYawInsteadOfPhantomDeliveredOffset()
    {
        var controller = CreateController(minimumSideHoldSteps: 1);
        controller.ResetForPhysicalHandoff(0d);
        var telemetry = ReadyTelemetry() with
        {
            RawViewYawDegrees = 0d,
            VelocityHeadingDegrees = 5d,
            PredictedVelocityHeadingDegrees = 5d,
        };

        Assert.True(controller.TryCorrect(
            LeftStep(),
            telemetry,
            Timestamp,
            deliveredCycleOffsetX: 454,
            out var corrected));

        Assert.NotEqual(0, corrected.MouseDeltaX);
    }

    [Fact]
    public void FixedRouteAnchor_SurvivesTelemetryGapAndWrapsYaw()
    {
        var controller = CreateController(minimumSideHoldSteps: 1);
        var first = ReadyTelemetry() with
        {
            ViewYawDegrees = 179d,
            PredictedViewYawDegrees = 179d,
            VelocityHeadingDegrees = 179d,
            PredictedVelocityHeadingDegrees = 179d,
        };
        Assert.True(controller.TryCorrect(
            LeftStep(),
            first,
            Timestamp,
            deliveredCycleOffsetX: 0,
            out _));
        Assert.Equal(179d, controller.LastDecision.RouteHeadingDegrees, precision: 8);

        controller.ResetForTelemetryGap();
        var afterGap = first with
        {
            SampleTimestamp = Timestamp + 1,
            NowTimestamp = Timestamp + 1,
            ViewYawDegrees = -179d,
            PredictedViewYawDegrees = -179d,
            VelocityHeadingDegrees = -178.5d,
            PredictedVelocityHeadingDegrees = -178.5d,
        };
        Assert.True(controller.TryCorrect(
            LeftStep(),
            afterGap,
            Timestamp + 1,
            deliveredCycleOffsetX: 0,
            out _));
        Assert.Equal(179d, controller.LastDecision.RouteHeadingDegrees, precision: 8);

        controller.Reset();
        Assert.True(controller.TryCorrect(
            LeftStep(),
            afterGap,
            Timestamp + 1,
            deliveredCycleOffsetX: 0,
            out _));
        Assert.Equal(-179d, controller.LastDecision.RouteHeadingDegrees, precision: 8);
    }

    [Fact]
    public void BoundedRoute_CenteredSeedAcquiresGainConeAndActuallyPressesAD()
    {
        var controller = CreateController(minimumSideHoldSteps: 1);
        controller.ResetForPhysicalHandoff(0d, 0d);
        var viewYaw = 0d;
        var sawActuation = false;

        for (var index = 1; index <= 32; index++)
        {
            var timestamp = Timestamp + index;
            var telemetry = ReadyTelemetry() with
            {
                SampleTimestamp = timestamp,
                NowTimestamp = timestamp,
                ViewYawDegrees = viewYaw,
                RawViewYawDegrees = viewYaw,
                PredictedViewYawDegrees = viewYaw,
                VelocityHeadingDegrees = 0d,
                PredictedVelocityHeadingDegrees = 0d,
            };

            Assert.True(controller.TryCorrect(
                LeftStep(),
                telemetry,
                timestamp,
                deliveredCycleOffsetX: 0,
                out var corrected));
            viewYaw = NormalizeDegrees(viewYaw - (corrected.MouseDeltaX * 0.022d));
            sawActuation |= corrected.Movement is MovementKeys.Left or MovementKeys.Right;
            if (sawActuation)
            {
                break;
            }
        }

        Assert.True(
            sawActuation,
            $"view={viewYaw:0.###}; status={controller.LastDecision.Status}; " +
            $"dx={controller.LastDecision.MouseDeltaX}; " +
            $"route={controller.LastDecision.RouteErrorDegrees:0.###}");
    }

    [Fact]
    public void PhysicalHandoffPendingAndYawOnlyRecoveryNeverReplayLegacyMouse()
    {
        var controller = CreateController(minimumSideHoldSteps: 1);
        var planned = LeftStep() with { MouseDeltaX = -8, OffsetX = -8 };

        controller.ResetForPendingPhysicalHandoff();
        var waiting = controller.RecoverBoundedRoute(
            planned,
            deliveredCycleOffsetX: 300,
            rawViewYawDegrees: 15d,
            observationTimestamp: Timestamp);

        Assert.Equal(MovementKeys.None, waiting.Movement);
        Assert.Equal(0, waiting.MouseDeltaX);
        Assert.Equal(
            AdaptiveMemoryStrafeStatus.WaitingForHandoffAnchor,
            controller.LastDecision.Status);

        controller.ResetForPhysicalHandoff(rawRouteHeadingDegrees: 5d, rawViewYawDegrees: 8d);
        var closing = controller.RecoverBoundedRoute(
            planned,
            deliveredCycleOffsetX: 300,
            rawViewYawDegrees: 8d,
            observationTimestamp: Timestamp + 1);
        var duplicate = controller.RecoverBoundedRoute(
            planned,
            deliveredCycleOffsetX: 300,
            rawViewYawDegrees: 8d,
            observationTimestamp: Timestamp + 1);
        var reversed = controller.RecoverBoundedRoute(
            planned,
            deliveredCycleOffsetX: 300,
            rawViewYawDegrees: 4d,
            observationTimestamp: Timestamp + 2);

        Assert.Equal(MovementKeys.None, closing.Movement);
        Assert.True(closing.MouseDeltaX > 0);
        Assert.Equal(0, duplicate.MouseDeltaX);
        Assert.True(reversed.MouseDeltaX < 0);
        Assert.Equal(AdaptiveMemoryStrafeStatus.YawOnlyRecovery, controller.LastDecision.Status);
    }

    [Fact]
    public void PhysicalHandoff_FreshYawCentersBeforeLatchingAcrossDuplicateAndStaleReads()
    {
        var controller = CreateController(minimumSideHoldSteps: 1);
        var plannedLeft = LeftStep() with { MouseDeltaX = -8, OffsetX = -8 };
        var plannedRight = RightStep() with { MouseDeltaX = 7, OffsetX = 7 };
        controller.ResetForPhysicalHandoff(
            rawRouteHeadingDegrees: 5d,
            rawViewYawDegrees: 8d);

        var firstCorrection = controller.RecoverBoundedRoute(
            plannedLeft,
            deliveredCycleOffsetX: 0,
            rawViewYawDegrees: 5.25d,
            observationTimestamp: Timestamp + 1);
        var firstYaw = 5.25d - (firstCorrection.MouseDeltaX * 0.022d);
        var secondCorrection = controller.RecoverBoundedRoute(
            plannedLeft,
            deliveredCycleOffsetX: firstCorrection.MouseDeltaX,
            rawViewYawDegrees: firstYaw,
            observationTimestamp: Timestamp + 2);
        var centeredYaw = firstYaw - (secondCorrection.MouseDeltaX * 0.022d);
        var aligned = controller.RecoverBoundedRoute(
            plannedLeft,
            deliveredCycleOffsetX: firstCorrection.MouseDeltaX + secondCorrection.MouseDeltaX,
            rawViewYawDegrees: centeredYaw,
            observationTimestamp: Timestamp + 3);
        var duplicate = controller.RecoverBoundedRoute(
            plannedRight,
            deliveredCycleOffsetX: firstCorrection.MouseDeltaX + secondCorrection.MouseDeltaX,
            rawViewYawDegrees: centeredYaw,
            observationTimestamp: Timestamp + 3);
        var stale = controller.RecoverBoundedRoute(
            plannedLeft,
            deliveredCycleOffsetX: firstCorrection.MouseDeltaX +
                                   secondCorrection.MouseDeltaX +
                                   duplicate.MouseDeltaX,
            rawViewYawDegrees: null,
            observationTimestamp: 0);

        Assert.Equal(MovementKeys.None, firstCorrection.Movement);
        Assert.Equal(MovementKeys.None, secondCorrection.Movement);
        Assert.True(firstCorrection.MouseDeltaX > 0);
        Assert.True(secondCorrection.MouseDeltaX > 0);
        Assert.InRange(Math.Abs(centeredYaw - 5d), 0d, 0.02d);
        Assert.Equal(plannedLeft, aligned);
        Assert.Equal(plannedRight, duplicate);
        Assert.Equal(plannedLeft, stale);
        Assert.Equal(
            AdaptiveMemoryStrafeStatus.LegacyRouteFallback,
            controller.LastDecision.Status);
    }

    [Fact]
    public void PhysicalHandoff_AdaptiveImpulseClearsActiveFallbackButRouteCanRearm()
    {
        var controller = CreateController(minimumSideHoldSteps: 1);
        var planned = LeftStep() with { MouseDeltaX = -8, OffsetX = -8 };
        controller.ResetForPhysicalHandoff(0d, 0d);

        Assert.Equal(
            planned,
            controller.RecoverBoundedRoute(
                planned,
                deliveredCycleOffsetX: 0,
                rawViewYawDegrees: 0d,
                observationTimestamp: Timestamp + 1));

        var telemetry = ReadyTelemetry() with
        {
            SampleTimestamp = Timestamp + 2,
            NowTimestamp = Timestamp + 2,
            ViewYawDegrees = 8d,
            RawViewYawDegrees = 8d,
            PredictedViewYawDegrees = 8d,
            VelocityHeadingDegrees = 5d,
            PredictedVelocityHeadingDegrees = 5d,
        };
        Assert.True(controller.TryCorrect(
            planned,
            telemetry,
            Timestamp + 2,
            deliveredCycleOffsetX: 0,
            out var adaptive));
        Assert.NotEqual(MovementKeys.None, adaptive.Movement);
        Assert.Equal(AdaptiveMemoryStrafeStatus.Applied, controller.LastDecision.Status);

        var afterAdaptiveGap = controller.RecoverBoundedRoute(
            planned,
            deliveredCycleOffsetX: 0,
            rawViewYawDegrees: null,
            observationTimestamp: 0);

        Assert.Equal(MovementKeys.None, afterAdaptiveGap.Movement);
        Assert.Equal(0, afterAdaptiveGap.MouseDeltaX);
        Assert.Equal(
            AdaptiveMemoryStrafeStatus.StaleRouteHold,
            controller.LastDecision.Status);

        var firstRecovery = controller.RecoverBoundedRoute(
            planned,
            deliveredCycleOffsetX: 0,
            rawViewYawDegrees: 0.2d,
            observationTimestamp: Timestamp + 3);
        var firstRecoveredYaw = 0.2d - (firstRecovery.MouseDeltaX * 0.022d);
        var secondRecovery = controller.RecoverBoundedRoute(
            planned,
            deliveredCycleOffsetX: firstRecovery.MouseDeltaX,
            rawViewYawDegrees: firstRecoveredYaw,
            observationTimestamp: Timestamp + 4);
        var centeredYaw = firstRecoveredYaw - (secondRecovery.MouseDeltaX * 0.022d);
        var rearmed = controller.RecoverBoundedRoute(
            planned,
            deliveredCycleOffsetX: firstRecovery.MouseDeltaX + secondRecovery.MouseDeltaX,
            rawViewYawDegrees: centeredYaw,
            observationTimestamp: Timestamp + 5);

        Assert.Equal(MovementKeys.None, firstRecovery.Movement);
        Assert.Equal(MovementKeys.None, secondRecovery.Movement);
        Assert.True(firstRecovery.MouseDeltaX > 0);
        Assert.True(secondRecovery.MouseDeltaX > 0);
        Assert.Equal(planned, rearmed);
        Assert.Equal(
            AdaptiveMemoryStrafeStatus.LegacyRouteFallback,
            controller.LastDecision.Status);
    }

    [Theory]
    [InlineData(32)]
    [InlineData(48)]
    [InlineData(64)]
    [InlineData(120)]
    public void PhysicalHandoff_YawRecoveryScalesWithFreshObservationCadence(
        int observationCadenceMilliseconds)
    {
        var controller = CreateController(minimumSideHoldSteps: 1);
        var planned = LeftStep() with { MouseDeltaX = -8, OffsetX = -8 };
        controller.ResetForPhysicalHandoff(
            rawRouteHeadingDegrees: 0d,
            rawViewYawDegrees: 6d);
        var firstTimestamp = Timestamp + MillisecondsToTicks(1d);

        var first = controller.RecoverBoundedRoute(
            planned,
            deliveredCycleOffsetX: 0,
            rawViewYawDegrees: 6d,
            observationTimestamp: firstTimestamp);
        var second = controller.RecoverBoundedRoute(
            planned,
            deliveredCycleOffsetX: first.MouseDeltaX,
            rawViewYawDegrees: 6d,
            observationTimestamp: firstTimestamp +
                                  MillisecondsToTicks(observationCadenceMilliseconds));

        Assert.Equal(MovementKeys.None, first.Movement);
        Assert.Equal(MovementKeys.None, second.Movement);
        Assert.InRange(first.MouseDeltaX, 1, 8);
        Assert.InRange(second.MouseDeltaX, first.MouseDeltaX + 1, 64);
        Assert.Equal(
            AdaptiveMemoryStrafeStatus.YawOnlyRecovery,
            controller.LastDecision.Status);
    }

    [Theory]
    [InlineData(32)]
    [InlineData(48)]
    [InlineData(64)]
    [InlineData(120)]
    public void PhysicalHandoff_SlowFreshYawRecoveryReachesLegacyFallback(
        int observationCadenceMilliseconds)
    {
        var controller = CreateController(minimumSideHoldSteps: 1);
        var planned = LeftStep() with { MouseDeltaX = -8, OffsetX = -8 };
        controller.ResetForPhysicalHandoff(
            rawRouteHeadingDegrees: 0d,
            rawViewYawDegrees: 6d);
        var viewYaw = 6d;
        var deliveredOffset = 0;
        var timestamp = Timestamp;
        var reachedFallback = false;

        for (var sample = 1; sample <= 16; sample++)
        {
            timestamp += MillisecondsToTicks(observationCadenceMilliseconds);
            var output = controller.RecoverBoundedRoute(
                planned,
                deliveredOffset,
                viewYaw,
                timestamp);
            viewYaw = NormalizeDegrees(viewYaw - (output.MouseDeltaX * 0.022d));
            deliveredOffset = checked(deliveredOffset + output.MouseDeltaX);
            if (controller.LastDecision.Status == AdaptiveMemoryStrafeStatus.LegacyRouteFallback)
            {
                Assert.Equal(planned, output);
                reachedFallback = true;
                break;
            }
        }

        Assert.True(
            reachedFallback,
            $"cadence={observationCadenceMilliseconds}ms; view={viewYaw:0.000}");
    }

    [Theory]
    [InlineData(32, 0.5d)]
    [InlineData(48, 0.5d)]
    [InlineData(64, 0.5d)]
    [InlineData(120, 0.5d)]
    [InlineData(32, 1d)]
    [InlineData(48, 1d)]
    [InlineData(64, 1d)]
    [InlineData(120, 1d)]
    [InlineData(32, 4d)]
    [InlineData(48, 4d)]
    [InlineData(64, 4d)]
    [InlineData(120, 4d)]
    public void PhysicalHandoff_YawRecoveryConvergesMonotonicallyAtSparseCadences(
        int observationCadenceMilliseconds,
        double sensitivity)
    {
        double[] initialErrors = [0.16d, 0.20d, 0.34d, 2d];
        var planned = LeftStep() with { MouseDeltaX = -8, OffsetX = -8 };
        var mouseDegreesPerCount = sensitivity * 0.022d;
        var tolerance = Math.Max(0.03d, (mouseDegreesPerCount * 0.5d) + 0.000_001d);

        foreach (var initialMagnitude in initialErrors)
        {
            foreach (var direction in new[] { -1d, 1d })
            {
                var controller = CreateController(
                    minimumSideHoldSteps: 1,
                    sensitivity: sensitivity);
                var viewYaw = initialMagnitude * direction;
                var previousMagnitude = Math.Abs(viewYaw);
                var deliveredOffset = 0;
                var timestamp = Timestamp;
                var reachedFallback = false;
                controller.ResetForPhysicalHandoff(0d, viewYaw);

                for (var sample = 0; sample < 24; sample++)
                {
                    timestamp += MillisecondsToTicks(observationCadenceMilliseconds);
                    var step = controller.RecoverBoundedRoute(
                        planned,
                        deliveredOffset,
                        viewYaw,
                        timestamp);
                    if (controller.LastDecision.Status ==
                        AdaptiveMemoryStrafeStatus.LegacyRouteFallback)
                    {
                        Assert.InRange(Math.Abs(viewYaw), 0d, tolerance);
                        reachedFallback = true;
                        break;
                    }

                    Assert.Equal(MovementKeys.None, step.Movement);
                    Assert.Equal(Math.Sign(viewYaw), Math.Sign(step.MouseDeltaX));
                    viewYaw = NormalizeDegrees(
                        viewYaw - (step.MouseDeltaX * mouseDegreesPerCount));
                    deliveredOffset = checked(deliveredOffset + step.MouseDeltaX);
                    Assert.True(
                        Math.Abs(viewYaw) < previousMagnitude,
                        $"cadence={observationCadenceMilliseconds}; sens={sensitivity}; " +
                        $"initial={initialMagnitude * direction:0.###}; " +
                        $"previous={previousMagnitude:0.###}; current={viewYaw:0.###}");
                    previousMagnitude = Math.Abs(viewYaw);
                }

                Assert.True(
                    reachedFallback,
                    $"cadence={observationCadenceMilliseconds}; sens={sensitivity}; " +
                    $"initial={initialMagnitude * direction:0.###}; view={viewYaw:0.###}");
            }
        }
    }

    [Theory]
    [InlineData(48)]
    [InlineData(120)]
    public void PhysicalHandoff_NonExactFreshTelemetryScalesAdaptiveMouseCap(
        int observationCadenceMilliseconds)
    {
        var controller = CreateController(minimumSideHoldSteps: 1);
        controller.ResetForPhysicalHandoff(
            rawRouteHeadingDegrees: 8d,
            rawViewYawDegrees: 14d);
        var planned = LeftStep();
        var firstTimestamp = Timestamp + MillisecondsToTicks(1d);
        var firstTelemetry = ReadyTelemetry() with
        {
            SampleTimestamp = firstTimestamp,
            NowTimestamp = firstTimestamp,
            ViewYawDegrees = 14d,
            RawViewYawDegrees = 14d,
            PredictedViewYawDegrees = 14d,
            VelocityHeadingDegrees = 8d,
            PredictedVelocityHeadingDegrees = 8d,
            UsesExactCommandTick = false,
        };

        Assert.True(controller.TryCorrect(
            planned,
            firstTelemetry,
            firstTimestamp,
            deliveredCycleOffsetX: 0,
            out var first));
        // Engine clears transient PID state while a cadence slower than MaximumVisualAge
        // leaves the last sample stale. The durable observation cadence must survive it.
        controller.ResetForTelemetryGap();
        var nextViewYaw = NormalizeDegrees(14d - (first.MouseDeltaX * 0.022d));
        var secondTimestamp = firstTimestamp +
                              MillisecondsToTicks(observationCadenceMilliseconds);
        var secondTelemetry = firstTelemetry with
        {
            SampleTimestamp = secondTimestamp,
            NowTimestamp = secondTimestamp,
            ViewYawDegrees = nextViewYaw,
            RawViewYawDegrees = nextViewYaw,
            PredictedViewYawDegrees = nextViewYaw,
        };

        Assert.True(controller.TryCorrect(
            planned,
            secondTelemetry,
            secondTimestamp,
            deliveredCycleOffsetX: first.MouseDeltaX,
            out var second));

        Assert.Equal(MovementKeys.None, first.Movement);
        Assert.Equal(MovementKeys.None, second.Movement);
        Assert.InRange(Math.Abs(first.MouseDeltaX), 1, 8);
        Assert.InRange(
            Math.Abs(second.MouseDeltaX),
            24,
            64);
    }

    [Fact]
    public void PhysicalHandoff_RawYawResidualIsCorrectedDespiteFilteredYawLag()
    {
        var controller = CreateController(minimumSideHoldSteps: 1);
        var planned = LeftStep() with { MouseDeltaX = -8, OffsetX = -8 };
        controller.ResetForPhysicalHandoff(
            rawRouteHeadingDegrees: 0d,
            rawViewYawDegrees: 6d);
        var timestamp = Timestamp + MillisecondsToTicks(48d);
        var laggingTelemetry = ReadyTelemetry() with
        {
            SampleTimestamp = timestamp,
            NowTimestamp = timestamp,
            ViewYawDegrees = 6d,
            RawViewYawDegrees = 0.25d,
            PredictedViewYawDegrees = 6d,
            VelocityHeadingDegrees = 0d,
            PredictedVelocityHeadingDegrees = 0d,
        };

        Assert.True(controller.TryCorrect(
            planned,
            laggingTelemetry,
            timestamp,
            deliveredCycleOffsetX: 0,
            out var corrected));
        Assert.Equal(MovementKeys.None, corrected.Movement);
        Assert.True(corrected.MouseDeltaX > 0);
        Assert.True(Math.Abs(0.25d - (corrected.MouseDeltaX * 0.022d)) < 0.25d);
        Assert.Equal(AdaptiveMemoryStrafeStatus.Applied, controller.LastDecision.Status);
    }

    [Fact]
    public void PhysicalHandoff_NewViewRouteCorrectsLaggingVelocityWithoutChangingCenterline()
    {
        var controller = CreateController(minimumSideHoldSteps: 1);
        var planned = LeftStep();
        controller.ResetForPhysicalHandoff(
            rawRouteHeadingDegrees: 15d,
            rawViewYawDegrees: 15d);
        var viewYaw = 15d;
        var deliveredOffset = 0;
        var sawActuation = false;
        for (var sample = 1; sample <= 64; sample++)
        {
            var timestamp = Timestamp + MillisecondsToTicks(sample * 4d);
            var telemetry = ReadyTelemetry() with
            {
                SampleTimestamp = timestamp,
                NowTimestamp = timestamp,
                ViewYawDegrees = viewYaw,
                RawViewYawDegrees = viewYaw,
                PredictedViewYawDegrees = viewYaw,
                VelocityHeadingDegrees = 9d,
                PredictedVelocityHeadingDegrees = 9d,
            };

            Assert.True(controller.TryCorrect(
                planned,
                telemetry,
                timestamp,
                deliveredOffset,
                out var corrected));
            viewYaw = NormalizeDegrees(viewYaw - (corrected.MouseDeltaX * 0.022d));
            deliveredOffset = checked(deliveredOffset + corrected.MouseDeltaX);
            if (corrected.Movement != MovementKeys.None)
            {
                sawActuation = true;
                break;
            }
        }

        Assert.True(
            sawActuation,
            $"view={viewYaw:0.###}; status={controller.LastDecision.Status}; " +
            $"dx={controller.LastDecision.MouseDeltaX}; " +
            $"route={controller.LastDecision.RouteErrorDegrees:0.###}");
        Assert.Equal(15d, controller.LastDecision.RouteHeadingDegrees);
        Assert.Equal(-6d, controller.LastDecision.RouteErrorDegrees);
    }

    [Fact]
    public void HotPath_DoesNotAllocateAfterWarmup()
    {
        var controller = CreateController();
        var planned = LeftStep();
        var telemetry = ReadyTelemetry() with { HeadingRateDegreesPerSecond = 20d };
        _ = controller.TryCorrect(planned, telemetry, Timestamp, out _);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var sink = 0;
        for (var index = 0; index < 10_000; index++)
        {
            if (controller.TryCorrect(planned, telemetry, Timestamp, out var corrected))
            {
                sink += corrected.MouseDeltaX;
            }
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.True(sink < 0);
    }

    private static AdaptiveMemoryStrafeController CreateController(
        int minimumSideHoldSteps = 3,
        double maximumHeadingError = 60d,
        double sensitivity = 1d) =>
        new(
            sensitivity,
            stepInterval: TimeSpan.FromMilliseconds(4),
            maximumMouseStep: 64,
            maximumYawDegreesPerSecond: 48d,
            maximumSampleAge: TimeSpan.FromMilliseconds(50),
            maximumHeadingErrorDegrees: maximumHeadingError,
            minimumSideHoldSteps: minimumSideHoldSteps);

    private static FilteredGameMovementTelemetry ReadyTelemetry() => new()
    {
        IsReady = true,
        SampleAccepted = true,
        Status = GameMovementTelemetryFilterStatus.Ready,
        Phase = GameMovementTelemetryPhase.Airborne,
        SampleTimestamp = Timestamp,
        NowTimestamp = Timestamp,
        AcceptedSampleCount = 8,
        PredictionHorizon = TimeSpan.FromMilliseconds(4),
        VelocityX = 300d,
        VelocityY = 0d,
        HorizontalSpeed = 300d,
        ViewYawDegrees = 0d,
        VelocityHeadingDegrees = 0d,
        PredictedViewYawDegrees = 0d,
        PredictedVelocityHeadingDegrees = 0d,
        PredictedHorizontalSpeed = 300d,
        Confidence = 0.9d,
        TickConfidence = 0.9d,
    };

    private static MomentumStrafeStep LeftStep() => new(
        MovementKeys.Left,
        MouseDeltaX: -1,
        StraightComboPhase.LeftArc,
        OffsetX: -1,
        CompletesCycle: false,
        PredictedSpeed: 300d,
        PredictedExtremumDegrees: 4d,
        GainScale: 1d);

    private static MomentumStrafeStep RightStep() => new(
        MovementKeys.Right,
        MouseDeltaX: 1,
        StraightComboPhase.RightArc,
        OffsetX: 1,
        CompletesCycle: false,
        PredictedSpeed: 300d,
        PredictedExtremumDegrees: 4d,
        GainScale: 1d);

    private static long MillisecondsToTicks(double milliseconds) => checked((long)Math.Round(
        milliseconds / 1_000d * Stopwatch.Frequency,
        MidpointRounding.AwayFromZero));

    private static double NormalizeDegrees(double value)
    {
        var normalized = value % 360d;
        if (normalized > 180d)
        {
            normalized -= 360d;
        }
        else if (normalized < -180d)
        {
            normalized += 360d;
        }

        return normalized;
    }

}
