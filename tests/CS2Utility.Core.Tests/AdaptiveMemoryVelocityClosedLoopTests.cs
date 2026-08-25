using System.Diagnostics;
using System.Text;
using CS2Utility.Core.Models;
using CS2Utility.Core.Services.BunnyHop;
using Xunit;
using Xunit.Abstractions;

namespace CS2Utility.Core.Tests;

public sealed class AdaptiveMemoryVelocityClosedLoopTests(ITestOutputHelper output)
{
    private const double OutputStepSeconds = 0.004d;
    private const double MouseDegreesPerCount = 0.022d;
    private const double DurationSeconds = 20d;

    [Theory]
    [InlineData(64, 0, 390d)]
    [InlineData(128, 0, 440d)]
    public void IdealExactTickLoop_ReachesVelocityTargetAndClosesSpatialRoute(
        int tickRate,
        int airTicksPerHop,
        double minimumPeakSpeed)
    {
        var physicsSeconds = 1d / tickRate;
        var physicsInterval = TimeSpan.FromSeconds(physicsSeconds);
        var planner = new MomentumStrafePlanner(
            sensitivity: 1d,
            directionHold: TimeSpan.FromMilliseconds(384),
            stepInterval: TimeSpan.FromMilliseconds(4),
            maximumMouseStep: 64,
            maximumYawDegreesPerSecond: 48d);
        var controller = new AdaptiveMemoryStrafeController(
            sensitivity: 1d,
            stepInterval: TimeSpan.FromMilliseconds(4),
            maximumMouseStep: 64,
            maximumYawDegreesPerSecond: 48d,
            maximumSampleAge: TimeSpan.FromMilliseconds(50));

        var velocityX = 250d;
        var velocityY = 0d;
        var positionX = 0d;
        var positionY = 0d;
        var viewYawDegrees = 0d;
        var heldMovement = MovementKeys.None;
        var deliveredOffsetX = 0;
        var commandTick = 0;
        var lastGroundResetTick = -1;
        var epoch = Stopwatch.Frequency * 20L;
        var sampleTimestamp = epoch;
        var latest = ReadyTelemetry(
            velocityX,
            velocityY,
            viewYawDegrees,
            positionX,
            positionY,
            sampleTimestamp,
            commandTick,
            physicsInterval,
            isContact: false);

        var physicsAccumulator = 0d;
        var minimumSpeed = 250d;
        var peakSpeed = 250d;
        var finalSpeed = 250d;
        var maximumRouteError = 0d;
        var routeErrorSquaredSum = 0d;
        var routeSamples = 0;
        var maximumViewRouteError = 0d;
        var maximumCrossTrack = 0d;
        var physicsTicks = 0;
        var actuatedPhysicsTicks = 0;
        var leftPhysicsTicks = 0;
        var rightPhysicsTicks = 0;
        var unsafeSpeedLossTicks = 0;
        var rejectedDecisions = 0;
        var contactTicks = 0;
        var appliedSeen = false;
        var waitingSeen = false;
        var maximumCountYawRate = 0d;
        double? reachedTargetAtSeconds = null;

        var outputCount = checked((int)Math.Ceiling(DurationSeconds / OutputStepSeconds));
        for (var outputIndex = 0; outputIndex <= outputCount; outputIndex++)
        {
            var elapsedOutputSeconds = outputIndex * OutputStepSeconds;
            var nowTimestamp = epoch + SecondsToTicks(elapsedOutputSeconds);
            if (outputIndex > 0)
            {
                physicsAccumulator += OutputStepSeconds;
            }

            while (physicsAccumulator + 1e-12d >= physicsSeconds)
            {
                commandTick++;
                var isContact = airTicksPerHop > 0 &&
                                commandTick % (airTicksPerHop + 1) == 0;
                var oldOriginX = positionX;
                var oldOriginY = positionY;
                var speedBefore = Magnitude(velocityX, velocityY);
                if (isContact)
                {
                    contactTicks++;
                    heldMovement = MovementKeys.None;
                }
                else
                {
                    ApplyAirAcceleration(
                        ref velocityX,
                        ref velocityY,
                        viewYawDegrees,
                        heldMovement,
                        physicsSeconds);
                    actuatedPhysicsTicks += heldMovement == MovementKeys.None ? 0 : 1;
                    leftPhysicsTicks += heldMovement == MovementKeys.Left ? 1 : 0;
                    rightPhysicsTicks += heldMovement == MovementKeys.Right ? 1 : 0;
                }

                positionX += velocityX * physicsSeconds;
                positionY += velocityY * physicsSeconds;
                physicsTicks++;
                finalSpeed = Magnitude(velocityX, velocityY);
                if (!isContact && heldMovement != MovementKeys.None && finalSpeed + 1e-9d < speedBefore)
                {
                    unsafeSpeedLossTicks++;
                }

                minimumSpeed = Math.Min(minimumSpeed, finalSpeed);
                peakSpeed = Math.Max(peakSpeed, finalSpeed);
                if (!reachedTargetAtSeconds.HasValue && finalSpeed >= 300d)
                {
                    reachedTargetAtSeconds = commandTick * physicsSeconds;
                }

                var routeError = Math.Abs(NormalizeDegrees(
                    RadiansToDegrees(Math.Atan2(velocityY, velocityX))));
                maximumRouteError = Math.Max(maximumRouteError, routeError);
                routeErrorSquaredSum += routeError * routeError;
                routeSamples++;
                maximumViewRouteError = Math.Max(
                    maximumViewRouteError,
                    Math.Abs(NormalizeDegrees(viewYawDegrees)));
                maximumCrossTrack = Math.Max(maximumCrossTrack, Math.Abs(positionY));

                sampleTimestamp = epoch + SecondsToTicks(commandTick * physicsSeconds);
                latest = ReadyTelemetry(
                    velocityX,
                    velocityY,
                    viewYawDegrees,
                    oldOriginX,
                    oldOriginY,
                    sampleTimestamp,
                    commandTick,
                    physicsInterval,
                    isContact);
                physicsAccumulator -= physicsSeconds;
            }

            if (latest.Phase is GameMovementTelemetryPhase.GroundContact or
                GameMovementTelemetryPhase.Grounded)
            {
                heldMovement = MovementKeys.None;
                if (lastGroundResetTick != latest.CommandTick)
                {
                    controller.ResetForGroundContact(preserveBoundedRouteArc: true);
                    lastGroundResetTick = latest.CommandTick;
                }

                continue;
            }

            var planned = planner.PeekNextStep();
            var corrected = controller.TryCorrect(
                planned,
                latest,
                nowTimestamp,
                deliveredOffsetX,
                out var adaptive);
            var step = corrected
                ? adaptive
                : controller.RecoverBoundedRoute(
                    planned,
                    deliveredOffsetX,
                    viewYawDegrees,
                    sampleTimestamp);
            rejectedDecisions += corrected ? 0 : 1;

            var decision = controller.LastDecision;
            appliedSeen |= decision.Status == AdaptiveMemoryStrafeStatus.Applied;
            waitingSeen |= decision.Status == AdaptiveMemoryStrafeStatus.WaitingForFreshTick;
            if (decision.Status == AdaptiveMemoryStrafeStatus.WaitingForFreshTick)
            {
                Assert.Equal(0, step.MouseDeltaX);
            }

            viewYawDegrees = NormalizeDegrees(
                viewYawDegrees - (step.MouseDeltaX * MouseDegreesPerCount));
            deliveredOffsetX = checked(deliveredOffsetX + step.MouseDeltaX);
            heldMovement = step.Movement;
            if (step.MouseDeltaX != 0)
            {
                maximumCountYawRate = Math.Max(
                    maximumCountYawRate,
                    Math.Abs(step.MouseDeltaX * MouseDegreesPerCount) / physicsSeconds);
            }

            var freezePlanner = BunnyHopEngine.ShouldFreezeAdaptivePlanner(
                decision.Status,
                step.Movement);
            if (!freezePlanner)
            {
                planner.CommitNextStep();
            }
            else if (decision.Status == AdaptiveMemoryStrafeStatus.WaitingForFreshTick)
            {
                Assert.Equal(planned, planner.PeekNextStep());
            }
        }

        var routeRms = Math.Sqrt(routeErrorSquaredSum / Math.Max(1, routeSamples));
        var dutyCycle = actuatedPhysicsTicks / (double)Math.Max(1, physicsTicks - contactTicks);
        var sideTotal = leftPhysicsTicks + rightPhysicsTicks;
        var sideImbalance = Math.Abs(leftPhysicsTicks - rightPhysicsTicks) /
                            (double)Math.Max(1, sideTotal);
        var retention = finalSpeed / peakSpeed;
        var diagnostic =
            $"tick={tickRate}; airTicks={airTicksPerHop}; t300={reachedTargetAtSeconds:0.###}; " +
            $"peak={peakSpeed:0.###}; final={finalSpeed:0.###}; min={minimumSpeed:0.###}; " +
            $"routeMax={maximumRouteError:0.###}; routeRms={routeRms:0.###}; " +
            $"viewMax={maximumViewRouteError:0.###}; crossMax={maximumCrossTrack:0.###}; " +
            $"crossFinal={positionY:0.###}; forward={positionX:0.###}; duty={dutyCycle:P2}; " +
            $"imbalance={sideImbalance:P2}; unsafe={unsafeSpeedLossTicks}; " +
            $"rejected={rejectedDecisions}; retention={retention:P3}; mouseRate={maximumCountYawRate:0.###}";

        Assert.True(
            reachedTargetAtSeconds is <= 6d &&
            peakSpeed >= minimumPeakSpeed &&
            minimumSpeed >= 249.999d &&
            retention >= 0.999d &&
            maximumRouteError <= 13.25d &&
            routeRms <= 5.5d &&
            maximumViewRouteError <= 10.05d &&
            maximumCrossTrack <= 16d &&
            Math.Abs(positionY) <= 12d &&
            dutyCycle >= 0.75d &&
            sideImbalance <= 0.05d &&
            unsafeSpeedLossTicks == 0 &&
            rejectedDecisions == 0 &&
            maximumCountYawRate <= 48.01d &&
            appliedSeen &&
            waitingSeen &&
            (airTicksPerHop == 0 || contactTicks > 0),
            diagnostic);
    }

    [Theory]
    [InlineData(64, 40)]
    [InlineData(128, 80)]
    public void IdealMultiHop_RawExactTickPipeline_ReachesVelocityTargetWithoutDuplicateActuation(
        int tickRate,
        int airTicksPerHop)
    {
        var result = RunRawFilteredMultiHop(tickRate, airTicksPerHop);
        output.WriteLine(result.Diagnostic);

        Assert.True(
            result.ReachedTargetAtSeconds is <= 6d &&
            result.PeakSpeed >= 300d &&
            result.MinimumSpeed >= 249.999d &&
            result.MaximumRouteError <= 13.25d &&
            result.RouteRms <= 5.5d &&
            result.MaximumViewRouteError <= 10.05d &&
            result.MaximumCrossTrack <= 16d &&
            Math.Abs(result.FinalCrossTrack) <= 12d &&
            result.UnsafeSpeedLossTicks == 0 &&
            result.RejectedFilterSamples == 0 &&
            result.GroundContactStatuses == result.PhysicsGroundContacts &&
            result.JumpBoundaryStatuses == result.PhysicsJumpBoundaries &&
            result.ReadyJumpBoundaries == result.JumpBoundaryStatuses &&
            result.GroundContactStatuses > 0 &&
            result.DuplicatePolls > 0 &&
            result.ReadyDuplicatePolls > 0 &&
            result.FallbackSteps > 0 &&
            result.WaitingForFreshTickDecisions > 0 &&
            result.NonZeroMouseOnWaitingDecisions == 0 &&
            result.MaximumAdaptiveApplicationsPerCommandTick <= 1 &&
            result.AdaptiveApplications == result.AdaptiveCommandTicks &&
            result.MaximumCountYawRate <= 48.01d,
            result.Diagnostic);
    }

    private static RawPipelineBenchmarkResult RunRawFilteredMultiHop(
        int tickRate,
        int airTicksPerHop)
    {
        var physicsSeconds = 1d / tickRate;
        var filter = new GameMovementTelemetryFilter(
            maximumSampleAge: TimeSpan.FromMilliseconds(50),
            maximumSampleGap: TimeSpan.FromMilliseconds(200),
            maximumPredictionHorizon: TimeSpan.FromMilliseconds(20),
            actuationLead: TimeSpan.FromMilliseconds(4));
        var planner = new MomentumStrafePlanner(
            sensitivity: 1d,
            directionHold: TimeSpan.FromMilliseconds(384),
            stepInterval: TimeSpan.FromMilliseconds(4),
            maximumMouseStep: 64,
            maximumYawDegreesPerSecond: 48d);
        var controller = new AdaptiveMemoryStrafeController(
            sensitivity: 1d,
            stepInterval: TimeSpan.FromMilliseconds(4),
            maximumMouseStep: 64,
            maximumYawDegreesPerSecond: 48d,
            maximumSampleAge: TimeSpan.FromMilliseconds(50));

        var velocityX = 250d;
        var velocityY = 0d;
        var velocityZ = 150d;
        var positionX = 0d;
        var positionY = 0d;
        var previousOriginX = 0d;
        var previousOriginY = 0d;
        var viewYawDegrees = 0d;
        var heldMovement = MovementKeys.None;
        var deliveredOffsetX = 0;
        var commandTick = 1_000;
        var lastLandedTick = 900;
        var lastJumpTick = 901;
        var airTicksSinceJump = 0;
        var previousPhysicsWasContact = false;
        var isOnGround = false;
        var epoch = Stopwatch.Frequency * 20L;
        var physicsAccumulator = 0d;
        var latest = default(FilteredGameMovementTelemetry);

        var minimumSpeed = 250d;
        var peakSpeed = 250d;
        var maximumRouteError = 0d;
        var routeErrorSquaredSum = 0d;
        var routeSamples = 0;
        var maximumViewRouteError = 0d;
        var maximumCrossTrack = 0d;
        var unsafeSpeedLossTicks = 0;
        var actuatedPhysicsTicks = 0;
        var rejectedFilterSamples = 0;
        var physicsGroundContacts = 0;
        var physicsJumpBoundaries = 0;
        var groundContactStatuses = 0;
        var jumpBoundaryStatuses = 0;
        var readyJumpBoundaries = 0;
        var duplicatePolls = 0;
        var readyDuplicatePolls = 0;
        var fallbackSteps = 0;
        var waitingForFreshTickDecisions = 0;
        var nonZeroMouseOnWaitingDecisions = 0;
        var adaptiveApplications = 0;
        var adaptiveLeft = 0;
        var adaptiveRight = 0;
        var adaptiveNeutral = 0;
        var consecutiveAdaptiveNeutral = 0;
        var maximumConsecutiveAdaptiveNeutral = 0;
        var lastAppliedDecision = default(AdaptiveMemoryStrafeDecision);
        var maximumCountYawRate = 0d;
        var appliedPerCommandTick = new Dictionary<int, int>();
        var unsafeTrace = new StringBuilder();
        var lastIssuedTrace = "no-output";
        var lastAdaptiveAppliedTrace = "no-adaptive-output";
        double? reachedTargetAtSeconds = null;

        var outputCount = checked((int)Math.Ceiling(DurationSeconds / OutputStepSeconds));
        for (var outputIndex = 0; outputIndex <= outputCount; outputIndex++)
        {
            var elapsedOutputSeconds = outputIndex * OutputStepSeconds;
            var nowTimestamp = epoch + SecondsToTicks(elapsedOutputSeconds);
            if (outputIndex > 0)
            {
                physicsAccumulator += OutputStepSeconds;
            }

            while (physicsAccumulator + 1e-12d >= physicsSeconds)
            {
                commandTick++;
                previousOriginX = positionX;
                previousOriginY = positionY;
                var speedBefore = Magnitude(velocityX, velocityY);
                var velocityHeadingBefore = RadiansToDegrees(Math.Atan2(velocityY, velocityX));
                var movementSide = heldMovement switch
                {
                    MovementKeys.Left => 1d,
                    MovementKeys.Right => -1d,
                    _ => 0d,
                };
                var wishYawBefore = viewYawDegrees + (movementSide * 90d);
                var actualProjection = movementSide == 0d
                    ? 0d
                    : (velocityX * Math.Cos(DegreesToRadians(wishYawBefore))) +
                      (velocityY * Math.Sin(DegreesToRadians(wishYawBefore)));
                var actualAppliedAcceleration = movementSide == 0d
                    ? 0d
                    : Math.Min(
                        12d * 250d * physicsSeconds,
                        Math.Max(0d, 30d - actualProjection));
                var actualSpeedSquaredGain =
                    (2d * actualAppliedAcceleration * actualProjection) +
                    (actualAppliedAcceleration * actualAppliedAcceleration);
                if (previousPhysicsWasContact)
                {
                    previousPhysicsWasContact = false;
                    isOnGround = false;
                    lastJumpTick = commandTick;
                    physicsJumpBoundaries++;
                    airTicksSinceJump = 1;
                    velocityZ = 300d;
                    ApplyAirAcceleration(
                        ref velocityX,
                        ref velocityY,
                        viewYawDegrees,
                        heldMovement,
                        physicsSeconds);
                }
                else if (airTicksSinceJump >= airTicksPerHop)
                {
                    isOnGround = true;
                    lastLandedTick = commandTick;
                    physicsGroundContacts++;
                    previousPhysicsWasContact = true;
                    heldMovement = MovementKeys.None;
                    velocityZ = 0d;
                }
                else
                {
                    isOnGround = false;
                    airTicksSinceJump++;
                    velocityZ = airTicksSinceJump <= airTicksPerHop / 2 ? 150d : -150d;
                    ApplyAirAcceleration(
                        ref velocityX,
                        ref velocityY,
                        viewYawDegrees,
                        heldMovement,
                        physicsSeconds);
                }

                actuatedPhysicsTicks += !isOnGround && heldMovement != MovementKeys.None ? 1 : 0;

                positionX += velocityX * physicsSeconds;
                positionY += velocityY * physicsSeconds;
                var speed = Magnitude(velocityX, velocityY);
                if (!isOnGround && heldMovement != MovementKeys.None && speed + 1e-9d < speedBefore)
                {
                    unsafeSpeedLossTicks++;
                    unsafeTrace.AppendLine(
                        $"LOSS#{unsafeSpeedLossTicks} execCmd={commandTick} " +
                        $"t={elapsedOutputSeconds:0.000}s air={airTicksSinceJump}/{airTicksPerHop} " +
                        $"lastLand={lastLandedTick} lastJump={lastJumpTick} " +
                        $"move={heldMovement} speed={speedBefore:0.######}->{speed:0.######} " +
                        $"actualHeading={velocityHeadingBefore:0.######} view={viewYawDegrees:0.######} " +
                        $"wish={NormalizeDegrees(wishYawBefore):0.######} q={actualProjection:0.######} " +
                        $"a={actualAppliedAcceleration:0.######} gain2={actualSpeedSquaredGain:0.######}\n" +
                        lastIssuedTrace + "\n  originating adaptive: " + lastAdaptiveAppliedTrace);
                }

                minimumSpeed = Math.Min(minimumSpeed, speed);
                peakSpeed = Math.Max(peakSpeed, speed);
                if (!reachedTargetAtSeconds.HasValue && speed >= 300d)
                {
                    reachedTargetAtSeconds = elapsedOutputSeconds;
                }

                var routeError = Math.Abs(NormalizeDegrees(
                    RadiansToDegrees(Math.Atan2(velocityY, velocityX))));
                maximumRouteError = Math.Max(maximumRouteError, routeError);
                routeErrorSquaredSum += routeError * routeError;
                routeSamples++;
                maximumViewRouteError = Math.Max(
                    maximumViewRouteError,
                    Math.Abs(NormalizeDegrees(viewYawDegrees)));
                maximumCrossTrack = Math.Max(maximumCrossTrack, Math.Abs(positionY));
                physicsAccumulator -= physicsSeconds;
            }

            var rawTelemetry = RawTelemetry(
                velocityX,
                velocityY,
                velocityZ,
                viewYawDegrees,
                previousOriginX,
                previousOriginY,
                commandTick,
                lastLandedTick,
                lastJumpTick,
                isOnGround);
            latest = filter.Observe(rawTelemetry, nowTimestamp, nowTimestamp);
            rejectedFilterSamples += latest.Status is
                GameMovementTelemetryFilterStatus.NonFinite or
                GameMovementTelemetryFilterStatus.SpeedOutOfRange or
                GameMovementTelemetryFilterStatus.VelocityOutlier or
                GameMovementTelemetryFilterStatus.AccelerationOutlier or
                GameMovementTelemetryFilterStatus.AngularOutlier or
                GameMovementTelemetryFilterStatus.JerkOutlier or
                GameMovementTelemetryFilterStatus.CommandTickRegression or
                GameMovementTelemetryFilterStatus.CommandTickGap
                    ? 1
                    : 0;
            groundContactStatuses += latest.Status == GameMovementTelemetryFilterStatus.GroundContact ? 1 : 0;
            jumpBoundaryStatuses += latest.Status == GameMovementTelemetryFilterStatus.JumpBoundary ? 1 : 0;
            readyJumpBoundaries += latest.Status == GameMovementTelemetryFilterStatus.JumpBoundary && latest.IsReady ? 1 : 0;
            duplicatePolls += latest.Status == GameMovementTelemetryFilterStatus.Duplicate ? 1 : 0;
            readyDuplicatePolls += latest.Status == GameMovementTelemetryFilterStatus.Duplicate && latest.IsReady ? 1 : 0;

            if (BunnyHopEngine.IsAdaptiveGroundSample(latest))
            {
                controller.ResetForGroundContact(preserveBoundedRouteArc: true);
            }
            else if (!latest.IsReady &&
                     latest.Status != GameMovementTelemetryFilterStatus.Duplicate &&
                     latest.Phase is not (GameMovementTelemetryPhase.GroundContact or
                         GameMovementTelemetryPhase.Grounded))
            {
                controller.ResetForTelemetryGap();
            }

            if (latest.Phase is GameMovementTelemetryPhase.GroundContact or
                GameMovementTelemetryPhase.Grounded)
            {
                heldMovement = MovementKeys.None;
                continue;
            }

            var planned = planner.PeekNextStep();
            var corrected = controller.TryCorrect(
                planned,
                latest,
                nowTimestamp,
                deliveredOffsetX,
                out var adaptive);
            var step = corrected
                ? adaptive
                : controller.RecoverBoundedRoute(
                    planned,
                    deliveredOffsetX,
                    viewYawDegrees,
                    nowTimestamp);
            fallbackSteps += corrected ? 0 : 1;
            var decision = controller.LastDecision;
            if (decision.Status == AdaptiveMemoryStrafeStatus.Applied)
            {
                adaptiveApplications++;
                appliedPerCommandTick.TryGetValue(commandTick, out var count);
                appliedPerCommandTick[commandTick] = count + 1;
                adaptiveLeft += step.Movement == MovementKeys.Left ? 1 : 0;
                adaptiveRight += step.Movement == MovementKeys.Right ? 1 : 0;
                adaptiveNeutral += step.Movement == MovementKeys.None ? 1 : 0;
                consecutiveAdaptiveNeutral = step.Movement == MovementKeys.None
                    ? consecutiveAdaptiveNeutral + 1
                    : 0;
                maximumConsecutiveAdaptiveNeutral = Math.Max(
                    maximumConsecutiveAdaptiveNeutral,
                    consecutiveAdaptiveNeutral);
                lastAppliedDecision = decision;
            }

            if (decision.Status == AdaptiveMemoryStrafeStatus.WaitingForFreshTick)
            {
                waitingForFreshTickDecisions++;
                nonZeroMouseOnWaitingDecisions += step.MouseDeltaX == 0 ? 0 : 1;
            }

            viewYawDegrees = NormalizeDegrees(
                viewYawDegrees - (step.MouseDeltaX * MouseDegreesPerCount));
            deliveredOffsetX = checked(deliveredOffsetX + step.MouseDeltaX);
            heldMovement = step.Movement;
            var selectedExpectedGain = step.Movement switch
            {
                MovementKeys.Left => decision.ExpectedLeftSpeedSquaredGain,
                MovementKeys.Right => decision.ExpectedRightSpeedSquaredGain,
                _ => 0d,
            };
            lastIssuedTrace =
                $"  issuedAt={elapsedOutputSeconds:0.000}s sourceCmd={latest.CommandTick} " +
                $"filter={latest.Status}/{latest.Phase}/{latest.VerticalPhase} " +
                $"accepted={latest.SampleAccepted} ready={latest.IsReady} jumpBoundary={latest.IsJumpBoundary} " +
                $"ticks(L/J)={latest.LastLandedTick}/{latest.LastJumpTick} " +
                $"decision={decision.Status} step={step.Movement}/{step.MouseDeltaX} " +
                $"viewAfter={viewYawDegrees:0.######} " +
                $"filtered(speed/yaw/heading)={latest.PredictedHorizontalSpeed:0.######}/" +
                $"{latest.PredictedViewYawDegrees:0.######}/" +
                $"{latest.PredictedVelocityHeadingDegrees:0.######} " +
                $"rawYaw={latest.RawViewYawDegrees:0.######} " +
                $"tickMs={latest.EstimatedPhysicsTickInterval.TotalMilliseconds:0.######} " +
                $"tickScale={decision.PhysicsTickScale:0.######} envScale={decision.EnvironmentGainScale:0.######} " +
                $"rates(view/heading)={latest.ViewYawRateDegreesPerSecond:0.######}/" +
                $"{latest.HeadingRateDegreesPerSecond:0.######} " +
                $"route/view/cross={decision.RouteErrorDegrees:0.######}/" +
                $"{decision.ViewRouteErrorDegrees:0.######}/{decision.CrossTrackErrorUnits:0.######} " +
                $"gain(L/R/selected)={decision.ExpectedLeftSpeedSquaredGain:0.######}/" +
                $"{decision.ExpectedRightSpeedSquaredGain:0.######}/{selectedExpectedGain:0.######}";
            if (decision.Status == AdaptiveMemoryStrafeStatus.Applied)
            {
                lastAdaptiveAppliedTrace = lastIssuedTrace;
            }
            if (step.MouseDeltaX != 0)
            {
                maximumCountYawRate = Math.Max(
                    maximumCountYawRate,
                    Math.Abs(step.MouseDeltaX * MouseDegreesPerCount) / physicsSeconds);
            }

            if (!BunnyHopEngine.ShouldFreezeAdaptivePlanner(decision.Status, step.Movement))
            {
                planner.CommitNextStep();
            }
        }

        var routeRms = Math.Sqrt(routeErrorSquaredSum / Math.Max(1, routeSamples));
        var maximumApplicationsPerTick = appliedPerCommandTick.Count == 0
            ? 0
            : appliedPerCommandTick.Values.Max();
        var diagnostic =
            $"raw-filter tick={tickRate}; airTicks={airTicksPerHop}; " +
            $"t300={reachedTargetAtSeconds:0.###}; peak={peakSpeed:0.###}; min={minimumSpeed:0.###}; " +
            $"routeMax={maximumRouteError:0.###}; routeRms={routeRms:0.###}; " +
            $"viewMax={maximumViewRouteError:0.###}; crossMax={maximumCrossTrack:0.###}; " +
            $"crossFinal={positionY:0.###}; contacts={groundContactStatuses}/{physicsGroundContacts}; " +
            $"jumps={jumpBoundaryStatuses}/{physicsJumpBoundaries}; readyJumps={readyJumpBoundaries}; " +
            $"duplicates={duplicatePolls}; readyDuplicates={readyDuplicatePolls}; " +
            $"fallback={fallbackSteps}; " +
            $"wait={waitingForFreshTickDecisions}; waitMouse={nonZeroMouseOnWaitingDecisions}; " +
            $"adaptive={adaptiveApplications}/{appliedPerCommandTick.Count}; maxPerTick={maximumApplicationsPerTick}; " +
            $"A/D/N={adaptiveLeft}/{adaptiveRight}/{adaptiveNeutral}; physDuty={actuatedPhysicsTicks / (double)Math.Max(1, commandTick - 1_000):P2}; " +
            $"neutralRun={maximumConsecutiveAdaptiveNeutral}; " +
            $"last(route/view/cross)={lastAppliedDecision.RouteErrorDegrees:0.###}/" +
            $"{lastAppliedDecision.ViewRouteErrorDegrees:0.###}/{lastAppliedDecision.CrossTrackErrorUnits:0.###}; " +
            $"lastGain(L/R/applied)={lastAppliedDecision.ExpectedLeftSpeedSquaredGain:0.###}/" +
            $"{lastAppliedDecision.ExpectedRightSpeedSquaredGain:0.###}/{lastAppliedDecision.AppliedGain:0.###}; " +
            $"reject={rejectedFilterSamples}; unsafe={unsafeSpeedLossTicks}; mouseRate={maximumCountYawRate:0.###}" +
            (unsafeTrace.Length > 0 ? $"\n{unsafeTrace}" : string.Empty);
        return new RawPipelineBenchmarkResult(
            reachedTargetAtSeconds,
            peakSpeed,
            minimumSpeed,
            maximumRouteError,
            routeRms,
            maximumViewRouteError,
            maximumCrossTrack,
            positionY,
            unsafeSpeedLossTicks,
            rejectedFilterSamples,
            physicsGroundContacts,
            physicsJumpBoundaries,
            groundContactStatuses,
            jumpBoundaryStatuses,
            readyJumpBoundaries,
            duplicatePolls,
            readyDuplicatePolls,
            fallbackSteps,
            waitingForFreshTickDecisions,
            nonZeroMouseOnWaitingDecisions,
            adaptiveApplications,
            appliedPerCommandTick.Count,
            maximumApplicationsPerTick,
            maximumCountYawRate,
            diagnostic);
    }

    private static GameMovementTelemetry RawTelemetry(
        double velocityX,
        double velocityY,
        double velocityZ,
        double viewYawDegrees,
        double oldOriginX,
        double oldOriginY,
        int commandTick,
        int lastLandedTick,
        int lastJumpTick,
        bool isOnGround) =>
        new(
            velocityX,
            velocityY,
            velocityZ,
            viewYawDegrees,
            isOnGround,
            new GameMovementEnvironmentTelemetry(
                fallVelocity: Math.Max(0d, -velocityZ),
                groundNormalX: 0d,
                groundNormalY: 0d,
                groundNormalZ: 1d,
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
                hasGroundSurface: true,
                hasStamina: true,
                hasTickTelemetry: true,
                hasOldOrigin: true,
                oldOriginX,
                oldOriginY));

    private sealed record RawPipelineBenchmarkResult(
        double? ReachedTargetAtSeconds,
        double PeakSpeed,
        double MinimumSpeed,
        double MaximumRouteError,
        double RouteRms,
        double MaximumViewRouteError,
        double MaximumCrossTrack,
        double FinalCrossTrack,
        int UnsafeSpeedLossTicks,
        int RejectedFilterSamples,
        int PhysicsGroundContacts,
        int PhysicsJumpBoundaries,
        int GroundContactStatuses,
        int JumpBoundaryStatuses,
        int ReadyJumpBoundaries,
        int DuplicatePolls,
        int ReadyDuplicatePolls,
        int FallbackSteps,
        int WaitingForFreshTickDecisions,
        int NonZeroMouseOnWaitingDecisions,
        int AdaptiveApplications,
        int AdaptiveCommandTicks,
        int MaximumAdaptiveApplicationsPerCommandTick,
        double MaximumCountYawRate,
        string Diagnostic);

    private static FilteredGameMovementTelemetry ReadyTelemetry(
        double velocityX,
        double velocityY,
        double viewYawDegrees,
        double originX,
        double originY,
        long sampleTimestamp,
        int commandTick,
        TimeSpan physicsInterval,
        bool isContact)
    {
        var speed = Magnitude(velocityX, velocityY);
        var heading = RadiansToDegrees(Math.Atan2(velocityY, velocityX));
        return new FilteredGameMovementTelemetry
        {
            IsReady = !isContact,
            SampleAccepted = true,
            Status = isContact
                ? GameMovementTelemetryFilterStatus.GroundContact
                : GameMovementTelemetryFilterStatus.Ready,
            Phase = isContact
                ? GameMovementTelemetryPhase.GroundContact
                : GameMovementTelemetryPhase.Airborne,
            VerticalPhase = isContact
                ? GameMovementVerticalPhase.Grounded
                : GameMovementVerticalPhase.Apex,
            IsOnGround = isContact,
            SampleTimestamp = sampleTimestamp,
            NowTimestamp = sampleTimestamp,
            AcceptedSampleCount = 8,
            PredictionHorizon = TimeSpan.Zero,
            VelocityX = velocityX,
            VelocityY = velocityY,
            HorizontalSpeed = speed,
            ViewYawDegrees = NormalizeDegrees(viewYawDegrees),
            RawViewYawDegrees = NormalizeDegrees(viewYawDegrees),
            VelocityHeadingDegrees = NormalizeDegrees(heading),
            PredictedViewYawDegrees = NormalizeDegrees(viewYawDegrees),
            PredictedVelocityHeadingDegrees = NormalizeDegrees(heading),
            PredictedHorizontalSpeed = speed,
            Confidence = 0.95d,
            TickConfidence = 0.95d,
            HasOriginTelemetry = true,
            OriginX = originX,
            OriginY = originY,
            UsesExactCommandTick = true,
            CommandTick = commandTick,
            EstimatedPhysicsTickInterval = physicsInterval,
        };
    }

    private static void ApplyAirAcceleration(
        ref double velocityX,
        ref double velocityY,
        double viewYawDegrees,
        MovementKeys movement,
        double physicsSeconds)
    {
        var side = movement switch
        {
            MovementKeys.Left => 1d,
            MovementKeys.Right => -1d,
            MovementKeys.None => 0d,
            _ => throw new ArgumentOutOfRangeException(nameof(movement)),
        };
        if (side == 0d)
        {
            return;
        }

        var wishYaw = DegreesToRadians(viewYawDegrees + (side * 90d));
        var wishX = Math.Cos(wishYaw);
        var wishY = Math.Sin(wishYaw);
        var projection = (velocityX * wishX) + (velocityY * wishY);
        var addSpeed = 30d - projection;
        if (!(addSpeed > 0d))
        {
            return;
        }

        var accelerationBudget = 12d * 250d * physicsSeconds;
        var applied = Math.Min(accelerationBudget, addSpeed);
        velocityX += applied * wishX;
        velocityY += applied * wishY;
    }

    private static double Magnitude(double x, double y) => Math.Sqrt((x * x) + (y * y));

    private static long SecondsToTicks(double seconds) => checked((long)Math.Round(
        seconds * Stopwatch.Frequency,
        MidpointRounding.AwayFromZero));

    private static double DegreesToRadians(double value) => value * (Math.PI / 180d);

    private static double RadiansToDegrees(double value) => value * (180d / Math.PI);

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
