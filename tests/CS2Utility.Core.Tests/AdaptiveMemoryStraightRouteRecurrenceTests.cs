using System.Diagnostics;
using CS2Utility.Core.Models;
using CS2Utility.Core.Services.BunnyHop;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class AdaptiveMemoryStraightRouteRecurrenceTests
{
    private const double MouseDegreesPerCount = 0.022d;
    private const double OutputStepSeconds = 0.004d;
    private const double PhysicsStepSeconds = 1d / 64d;
    private const double InitialSpeed = 250d;
    private const double AirAccelerationBudget = 12d * 250d * PhysicsStepSeconds;

    [Theory]
    [InlineData(-0.5d, MovementKeys.Right)]
    [InlineData(0.5d, MovementKeys.Left)]
    [InlineData(-2d, MovementKeys.Right)]
    [InlineData(2d, MovementKeys.Left)]
    [InlineData(-5d, MovementKeys.Right)]
    [InlineData(5d, MovementKeys.Left)]
    [InlineData(-10d, MovementKeys.Right)]
    [InlineData(10d, MovementKeys.Left)]
    public void PhysicalHandoffRecovery_FeedsActuationBackAndKeepsPositiveStraightMomentum(
        double initialVelocityHeadingDegrees,
        MovementKeys physicalDirection)
    {
        var planner = new MomentumStrafePlanner(
            sensitivity: 1d,
            directionHold: TimeSpan.FromMilliseconds(384),
            stepInterval: TimeSpan.FromMilliseconds(4),
            maximumMouseStep: 64,
            maximumYawDegreesPerSecond: 48d);
        planner.RebaseAfterPhysicalSteering(physicalDirection);
        var controller = new AdaptiveMemoryStrafeController(
            sensitivity: 1d,
            stepInterval: TimeSpan.FromMilliseconds(4),
            maximumMouseStep: 64,
            maximumYawDegreesPerSecond: 48d,
            maximumSampleAge: TimeSpan.FromMilliseconds(50));

        var initialHeadingRadians = DegreesToRadians(initialVelocityHeadingDegrees);
        var velocityX = InitialSpeed * Math.Cos(initialHeadingRadians);
        var velocityY = InitialSpeed * Math.Sin(initialHeadingRadians);
        var positionX = 0d;
        var positionY = 0d;
        var viewYawDegrees = 0d;
        var previousViewYawDegrees = viewYawDegrees;
        var previousVelocityHeadingDegrees = initialVelocityHeadingDegrees;
        var deliveredOffsetX = 0;
        var minimumSpeed = InitialSpeed;
        var peakSpeed = InitialSpeed;
        var maximumHeadingError = Math.Abs(initialVelocityHeadingDegrees);
        var maximumCrossTrackDistance = 0d;
        double? reachedTargetAtSeconds = null;
        var elapsedPhysicsSeconds = 0d;
        var physicsTicks = 0;
        var actuatedPhysicsTicks = 0;
        var consecutiveNeutralPhysicsTicks = 0;
        var maximumNeutralPhysicsTickStreak = 0;
        var physicsAccumulator = 0d;
        var timestamp = Stopwatch.Frequency * 20L;
        var negativeMouseSteps = 0;
        var positiveMouseSteps = 0;
        var neutralMovementSteps = 0;
        var leftCommandTicks = 0;
        var rightCommandTicks = 0;
        var lastObservedCommandTick = -1;
        var lastActuatedMovement = MovementKeys.None;
        var sameSideCommandTickStreak = 0;
        var maximumSameSideCommandTickStreak = 0;
        var commandTick = 1_000;
        var timestampStep = Math.Max(1L, checked((long)Math.Round(
            OutputStepSeconds * Stopwatch.Frequency,
            MidpointRounding.AwayFromZero)));

        const int cycleCount = 24;
        for (var cycle = 0; cycle < cycleCount; cycle++)
        {
            MomentumStrafeStep planned;
            do
            {
                planned = planner.NextStep();
                timestamp = checked(timestamp + timestampStep);
                var speed = Magnitude(velocityX, velocityY);
                var velocityHeadingDegrees = RadiansToDegrees(Math.Atan2(velocityY, velocityX));
                var viewYawRate = NormalizeDegrees(viewYawDegrees - previousViewYawDegrees) /
                                  OutputStepSeconds;
                var headingRate = NormalizeDegrees(
                    velocityHeadingDegrees - previousVelocityHeadingDegrees) /
                                  OutputStepSeconds;
                previousViewYawDegrees = viewYawDegrees;
                previousVelocityHeadingDegrees = velocityHeadingDegrees;

                var telemetry = new FilteredGameMovementTelemetry
                {
                    IsReady = true,
                    SampleAccepted = true,
                    Status = GameMovementTelemetryFilterStatus.Ready,
                    Phase = GameMovementTelemetryPhase.Airborne,
                    VerticalPhase = GameMovementVerticalPhase.Apex,
                    SampleTimestamp = timestamp,
                    NowTimestamp = timestamp,
                    AcceptedSampleCount = 8,
                    PredictionHorizon = TimeSpan.FromMilliseconds(4),
                    VelocityX = velocityX,
                    VelocityY = velocityY,
                    HorizontalSpeed = speed,
                    ViewYawDegrees = NormalizeDegrees(viewYawDegrees),
                    VelocityHeadingDegrees = NormalizeDegrees(velocityHeadingDegrees),
                    PredictedViewYawDegrees = NormalizeDegrees(viewYawDegrees),
                    PredictedVelocityHeadingDegrees = NormalizeDegrees(velocityHeadingDegrees),
                    PredictedHorizontalSpeed = speed,
                    ViewYawRateDegreesPerSecond = viewYawRate,
                    HeadingRateDegreesPerSecond = headingRate,
                    Confidence = 0.9d,
                    TickConfidence = 0.9d,
                    HasOriginTelemetry = true,
                    OriginX = positionX,
                    OriginY = positionY,
                    UsesExactCommandTick = true,
                    CommandTick = commandTick,
                    EstimatedPhysicsTickInterval = TimeSpan.FromSeconds(PhysicsStepSeconds),
                };

                var output = controller.TryCorrect(
                    planned,
                    telemetry,
                    timestamp,
                    deliveredOffsetX,
                    out var adaptive)
                    ? adaptive
                    : controller.RecoverBoundedRoute(planned, deliveredOffsetX);

                Assert.True(output.Movement is MovementKeys.None or MovementKeys.Left or MovementKeys.Right);
                Assert.InRange(Math.Abs(output.MouseDeltaX), 0, 34);
                negativeMouseSteps += output.MouseDeltaX < 0 ? 1 : 0;
                positiveMouseSteps += output.MouseDeltaX > 0 ? 1 : 0;
                neutralMovementSteps += output.Movement == MovementKeys.None ? 1 : 0;
                if (commandTick != lastObservedCommandTick)
                {
                    lastObservedCommandTick = commandTick;
                    leftCommandTicks += output.Movement == MovementKeys.Left ? 1 : 0;
                    rightCommandTicks += output.Movement == MovementKeys.Right ? 1 : 0;
                    if (output.Movement == MovementKeys.None)
                    {
                        sameSideCommandTickStreak = 0;
                        lastActuatedMovement = MovementKeys.None;
                    }
                    else if (output.Movement == lastActuatedMovement)
                    {
                        sameSideCommandTickStreak++;
                    }
                    else
                    {
                        lastActuatedMovement = output.Movement;
                        sameSideCommandTickStreak = 1;
                    }

                    maximumSameSideCommandTickStreak = Math.Max(
                        maximumSameSideCommandTickStreak,
                        sameSideCommandTickStreak);
                }

                deliveredOffsetX = checked(deliveredOffsetX + output.MouseDeltaX);
                // Source yaw grows in the opposite direction to a positive raw mouse count.
                viewYawDegrees = NormalizeDegrees(
                    viewYawDegrees - (output.MouseDeltaX * MouseDegreesPerCount));

                physicsAccumulator += OutputStepSeconds;
                while (physicsAccumulator + 1e-12d >= PhysicsStepSeconds)
                {
                    ApplyAirAcceleration(
                        ref velocityX,
                        ref velocityY,
                        viewYawDegrees,
                        output.Movement);
                    positionX += velocityX * PhysicsStepSeconds;
                    positionY += velocityY * PhysicsStepSeconds;
                    elapsedPhysicsSeconds += PhysicsStepSeconds;
                    physicsTicks++;
                    if (output.Movement == MovementKeys.None)
                    {
                        consecutiveNeutralPhysicsTicks++;
                        maximumNeutralPhysicsTickStreak = Math.Max(
                            maximumNeutralPhysicsTickStreak,
                            consecutiveNeutralPhysicsTicks);
                    }
                    else
                    {
                        actuatedPhysicsTicks++;
                        consecutiveNeutralPhysicsTicks = 0;
                    }

                    var currentSpeed = Magnitude(velocityX, velocityY);
                    var currentHeadingError = Math.Abs(NormalizeDegrees(
                        RadiansToDegrees(Math.Atan2(velocityY, velocityX))));
                    minimumSpeed = Math.Min(minimumSpeed, currentSpeed);
                    peakSpeed = Math.Max(peakSpeed, currentSpeed);
                    maximumHeadingError = Math.Max(maximumHeadingError, currentHeadingError);
                    maximumCrossTrackDistance = Math.Max(
                        maximumCrossTrackDistance,
                        Math.Abs(positionY));
                    if (!reachedTargetAtSeconds.HasValue && currentSpeed >= 300d)
                    {
                        reachedTargetAtSeconds = elapsedPhysicsSeconds;
                    }

                    physicsAccumulator -= PhysicsStepSeconds;
                    commandTick++;
                }
            }
            while (!planned.CompletesCycle);

            // A bounded camera lead is legitimate while A/D is rotating the actual
            // velocity back onto the route. Requiring count zero on every arbitrary
            // planner cycle can force a symmetric but speed-losing A/D pattern.
            Assert.InRange(
                Math.Abs(deliveredOffsetX * MouseDegreesPerCount),
                0d,
                10d);
        }

        var finalSpeed = Magnitude(velocityX, velocityY);
        var finalHeadingError = Math.Abs(NormalizeDegrees(
            RadiansToDegrees(Math.Atan2(velocityY, velocityX))));

        // Camera lead is expected while acquiring the positive-gain cone. The hard
        // invariant is the route corridor plus real, alternating A/D acceleration;
        // an arbitrary planner cycle is not guaranteed to end on the center frame.
        var finalCameraLead = Math.Abs(NormalizeDegrees(viewYawDegrees));
        var actuationDutyCycle = physicsTicks > 0
            ? actuatedPhysicsTicks / (double)physicsTicks
            : 0d;
        Assert.True(
            minimumSpeed >= 225d &&
            peakSpeed >= 300d &&
            reachedTargetAtSeconds is <= 8d &&
            maximumHeadingError <= 16d &&
            finalHeadingError <= 16d &&
            finalCameraLead <= 10d &&
            maximumCrossTrackDistance <= 64d &&
            Math.Abs(positionY) <= 48d &&
            actuationDutyCycle >= 0.7d &&
            maximumNeutralPhysicsTickStreak <= 24 &&
            negativeMouseSteps > 0 &&
            positiveMouseSteps > 0 &&
            leftCommandTicks > 0 &&
            rightCommandTicks > 0 &&
            maximumSameSideCommandTickStreak < 64,
            $"seed={initialVelocityHeadingDegrees:0.###}; minSpeed={minimumSpeed:0.###}; " +
            $"peakSpeed={peakSpeed:0.###}; finalSpeed={finalSpeed:0.###}; " +
            $"t300={reachedTargetAtSeconds:0.###}; maxHeading={maximumHeadingError:0.###}; " +
            $"finalHeadingError={finalHeadingError:0.###}; maxCross={maximumCrossTrackDistance:0.###}; " +
            $"finalCross={positionY:0.###}; duty={actuationDutyCycle:P1}; " +
            $"maxNeutralTicks={maximumNeutralPhysicsTickStreak}; " +
            $"finalCameraLead={finalCameraLead:0.###}; neg={negativeMouseSteps}; " +
            $"pos={positiveMouseSteps}; leftTicks={leftCommandTicks}; rightTicks={rightCommandTicks}; " +
            $"maxSideStreak={maximumSameSideCommandTickStreak}; neutral={neutralMovementSteps}; " +
            $"status={controller.LastDecision.Status}; movement={controller.LastDecision.SelectedMovement}; " +
            $"dx={controller.LastDecision.MouseDeltaX}; route={controller.LastDecision.RouteErrorDegrees:0.###}; " +
            $"viewRoute={controller.LastDecision.ViewRouteErrorDegrees:0.###}; " +
            $"heading={controller.LastDecision.HeadingErrorDegrees:0.###}");
    }

    private static void ApplyAirAcceleration(
        ref double velocityX,
        ref double velocityY,
        double viewYawDegrees,
        MovementKeys movement)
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
        var currentProjection = (velocityX * wishX) + (velocityY * wishY);
        var addSpeed = 30d - currentProjection;
        if (!(addSpeed > 0d))
        {
            return;
        }

        var applied = Math.Min(AirAccelerationBudget, addSpeed);
        velocityX += applied * wishX;
        velocityY += applied * wishY;
    }

    private static double Magnitude(double x, double y) => Math.Sqrt((x * x) + (y * y));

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
