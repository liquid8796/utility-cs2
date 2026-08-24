using System.Diagnostics;
using System.Text;
using CS2Utility.Core.Models;
using CS2Utility.Core.Services.BunnyHop;
using Xunit;
using Xunit.Abstractions;

namespace CS2Utility.Core.Tests;

public sealed class AdaptiveMemoryPhysicalTurnResidualTests(ITestOutputHelper output)
{
    private const int OutputCadenceMs = 4;
    private const double MouseDegreesPerCount = 0.022d;
    private const double PhysicsSeconds = 1d / 64d;
    private const double PhysicsAcceleration = 12d * 250d * PhysicsSeconds;

    [Fact]
    public void DirectionAwarePhysicalTurnHandoff_RemainsMirrorSymmetricAcrossMemoryCadences()
    {
        int[] cadences = [4, 8, 16, 32, 48, 64, 120];
        double[] turnMagnitudes = [5d, 15d, 45d, 90d, 135d, 170d];
        var report = new StringBuilder();
        var maximumMirroredRouteBias = 0d;
        var maximumMirroredViewBias = 0d;
        var maximumMirroredCrossTrackBias = 0d;
        var maximumMeanRouteError = 0d;

        report.AppendLine(
            "cad turn | left route/view meanRoute/meanView A/D F/A | right route/view meanRoute/meanView A/D F/A | mirror route/view");
        foreach (var cadence in cadences)
        {
            foreach (var turnMagnitude in turnMagnitudes)
            {
                var left = Replay(
                    -turnMagnitude,
                    -6d,
                    initialVelocityRouteErrorDegrees: 0d,
                    cadence,
                    balanceAfterPhysicalSteering: true);
                var right = Replay(
                    turnMagnitude,
                    6d,
                    initialVelocityRouteErrorDegrees: 0d,
                    cadence,
                    balanceAfterPhysicalSteering: true);
                var mirroredRouteBias = Math.Abs(left.FinalRouteError + right.FinalRouteError);
                var mirroredViewBias = Math.Abs(left.FinalViewRouteError + right.FinalViewRouteError);
                var mirroredCrossTrackBias = Math.Abs(left.CrossTrackDistance + right.CrossTrackDistance);
                maximumMirroredRouteBias = Math.Max(maximumMirroredRouteBias, mirroredRouteBias);
                maximumMirroredViewBias = Math.Max(maximumMirroredViewBias, mirroredViewBias);
                maximumMirroredCrossTrackBias = Math.Max(
                    maximumMirroredCrossTrackBias,
                    mirroredCrossTrackBias);
                maximumMeanRouteError = Math.Max(
                    maximumMeanRouteError,
                    Math.Max(Math.Abs(left.MeanRouteError), Math.Abs(right.MeanRouteError)));
                report.AppendLine(
                    $"{cadence,3} {turnMagnitude,4:0} | " +
                    $"{left.FinalRouteError,6:0.000}/{left.FinalViewRouteError,6:0.000} " +
                    $"{left.MeanRouteError,7:0.000}/{left.MeanViewRouteError,7:0.000} " +
                    $"{left.LeftSteps}/{left.RightSteps} {left.FallbackSteps}/{left.AdaptiveSteps} | " +
                    $"{right.FinalRouteError,6:0.000}/{right.FinalViewRouteError,6:0.000} " +
                    $"{right.MeanRouteError,7:0.000}/{right.MeanViewRouteError,7:0.000} " +
                    $"{right.LeftSteps}/{right.RightSteps} {right.FallbackSteps}/{right.AdaptiveSteps} | " +
                    $"{mirroredRouteBias,6:0.000}/{mirroredViewBias,6:0.000} " +
                    $"cross={mirroredCrossTrackBias:0.000}");
            }
        }

        output.WriteLine(report.ToString());
        Assert.True(
            maximumMirroredRouteBias <= 0.000_001d &&
            maximumMirroredViewBias <= 0.000_001d &&
            maximumMirroredCrossTrackBias <= 0.000_001d &&
            maximumMeanRouteError <= 1.5d,
            $"max mirrored route={maximumMirroredRouteBias:0.###}, " +
            $"view={maximumMirroredViewBias:0.###}, " +
            $"cross={maximumMirroredCrossTrackBias:0.###}, " +
            $"mean route={maximumMeanRouteError:0.###}\n{report}");
    }

    private static ReplayResult Replay(
        double routeHeadingDegrees,
        double initialCameraLeadDegrees,
        double initialVelocityRouteErrorDegrees,
        int memoryCadenceMs,
        bool balanceAfterPhysicalSteering,
        MovementKeys? lastPhysicalDirection = null)
    {
        var planner = new MomentumStrafePlanner(
            sensitivity: 1d,
            directionHold: TimeSpan.FromMilliseconds(384),
            stepInterval: TimeSpan.FromMilliseconds(OutputCadenceMs),
            maximumMouseStep: 64,
            maximumYawDegreesPerSecond: 48d);
        var filter = new GameMovementTelemetryFilter(
            maximumSampleAge: TimeSpan.FromMilliseconds(50),
            maximumSampleGap: TimeSpan.FromMilliseconds(200),
            actuationLead: TimeSpan.FromMilliseconds(OutputCadenceMs));
        var controller = new AdaptiveMemoryStrafeController(
            sensitivity: 1d,
            stepInterval: TimeSpan.FromMilliseconds(OutputCadenceMs),
            maximumMouseStep: 64,
            maximumYawDegreesPerSecond: 48d,
            maximumSampleAge: TimeSpan.FromMilliseconds(50));

        const double speed = 300d;
        var initialVelocityHeading = routeHeadingDegrees + initialVelocityRouteErrorDegrees;
        var velocityX = speed * Math.Cos(ToRadians(initialVelocityHeading));
        var velocityY = speed * Math.Sin(ToRadians(initialVelocityHeading));
        var viewYaw = Normalize(routeHeadingDegrees + initialCameraLeadDegrees);
        var baseTimestamp = Stopwatch.Frequency * 100L;

        // Match the engine: telemetry stays warm while physical steering owns A/D.
        for (var warmupIndex = 4; warmupIndex >= 1; warmupIndex--)
        {
            var timestamp = baseTimestamp - Ticks(warmupIndex * memoryCadenceMs);
            _ = filter.Observe(
                new GameMovementTelemetry(
                    velocityX,
                    velocityY,
                    velocityZ: 0d,
                    viewYawDegrees: viewYaw,
                    isOnGround: false),
                timestamp,
                timestamp);
        }

        controller.ResetForPhysicalHandoff(routeHeadingDegrees, viewYaw);
        if (balanceAfterPhysicalSteering)
        {
            planner.RebaseAfterPhysicalSteering(
                lastPhysicalDirection ??
                (initialCameraLeadDegrees < 0d ? MovementKeys.Right : MovementKeys.Left));
        }
        else
        {
            planner.RebaseAtCurrentView();
        }

        var nextSampleMs = 0;
        var lastSampleMs = int.MinValue;
        var rawTimestamp = 0L;
        var filtered = default(FilteredGameMovementTelemetry);
        var deliveredOffset = 0;
        var physicsAccumulator = 0d;
        var movement = MovementKeys.None;
        var meanRouteError = 0d;
        var meanViewRouteError = 0d;
        var meanSamples = 0;
        var leftSteps = 0;
        var rightSteps = 0;
        var fallbackSteps = 0;
        var adaptiveSteps = 0;
        var forwardDistance = 0d;
        var crossTrackDistance = 0d;
        var routeRadians = ToRadians(routeHeadingDegrees);
        var routeForwardX = Math.Cos(routeRadians);
        var routeForwardY = Math.Sin(routeRadians);
        var routeLeftX = -routeForwardY;
        var routeLeftY = routeForwardX;

        const int replayDurationMs = 12_000;
        const int averagingWindowMs = 4_000;
        for (var elapsedMs = 0; elapsedMs <= replayDurationMs; elapsedMs += OutputCadenceMs)
        {
            var nowTimestamp = baseTimestamp + Ticks(elapsedMs);
            if (elapsedMs >= nextSampleMs)
            {
                rawTimestamp = nowTimestamp;
                lastSampleMs = elapsedMs;
                filtered = filter.Observe(
                    new GameMovementTelemetry(
                        velocityX,
                        velocityY,
                        velocityZ: 0d,
                        viewYawDegrees: viewYaw,
                        isOnGround: false),
                    rawTimestamp,
                    nowTimestamp);
                nextSampleMs += memoryCadenceMs;
            }

            var planned = planner.PeekNextStep();
            var hasFreshObservation = elapsedMs - lastSampleMs <= 50;
            var controllerTelemetry = hasFreshObservation
                ? filtered
                : filtered with { IsReady = false };
            if (!hasFreshObservation)
            {
                controller.ResetForTelemetryGap();
            }

            MomentumStrafeStep step;
            if (!controller.TryCorrect(
                    planned,
                    controllerTelemetry,
                    nowTimestamp,
                    deliveredOffset,
                    out step))
            {
                step = controller.RecoverBoundedRoute(
                    planned,
                    deliveredOffset,
                    hasFreshObservation ? viewYaw : null,
                    hasFreshObservation ? rawTimestamp : 0);
            }

            movement = step.Movement;
            viewYaw = Normalize(viewYaw - (step.MouseDeltaX * MouseDegreesPerCount));
            deliveredOffset = checked(deliveredOffset + step.MouseDeltaX);
            leftSteps += movement == MovementKeys.Left ? 1 : 0;
            rightSteps += movement == MovementKeys.Right ? 1 : 0;
            fallbackSteps += controller.LastDecision.Status == AdaptiveMemoryStrafeStatus.LegacyRouteFallback ? 1 : 0;
            adaptiveSteps += controller.LastDecision.Status == AdaptiveMemoryStrafeStatus.Applied ? 1 : 0;

            if (!BunnyHopEngine.ShouldFreezeAdaptivePlanner(
                    controller.LastDecision.Status,
                    movement))
            {
                planner.CommitNextStep();
            }

            physicsAccumulator += OutputCadenceMs / 1_000d;
            while (physicsAccumulator + 1e-12d >= PhysicsSeconds)
            {
                ApplyAirAcceleration(
                    ref velocityX,
                    ref velocityY,
                    viewYaw,
                    movement,
                    PhysicsAcceleration);
                forwardDistance += ((velocityX * routeForwardX) + (velocityY * routeForwardY)) * PhysicsSeconds;
                crossTrackDistance += ((velocityX * routeLeftX) + (velocityY * routeLeftY)) * PhysicsSeconds;
                physicsAccumulator -= PhysicsSeconds;
            }

            if (elapsedMs >= replayDurationMs - averagingWindowMs)
            {
                meanRouteError += Normalize(Heading(velocityX, velocityY) - routeHeadingDegrees);
                meanViewRouteError += Normalize(viewYaw - routeHeadingDegrees);
                meanSamples++;
            }
        }

        return new ReplayResult(
            Normalize(Heading(velocityX, velocityY) - routeHeadingDegrees),
            Normalize(viewYaw - routeHeadingDegrees),
            meanRouteError / meanSamples,
            meanViewRouteError / meanSamples,
            leftSteps,
            rightSteps,
            fallbackSteps,
            adaptiveSteps,
            crossTrackDistance,
            Math.Atan2(crossTrackDistance, forwardDistance) * 180d / Math.PI);
    }

    private static void ApplyAirAcceleration(
        ref double velocityX,
        ref double velocityY,
        double viewYaw,
        MovementKeys movement,
        double budget)
    {
        var side = movement switch
        {
            MovementKeys.Left => 1d,
            MovementKeys.Right => -1d,
            _ => 0d,
        };
        if (side == 0d)
        {
            return;
        }

        var wish = ToRadians(viewYaw + (side * 90d));
        var wishX = Math.Cos(wish);
        var wishY = Math.Sin(wish);
        var addSpeed = 30d - ((velocityX * wishX) + (velocityY * wishY));
        if (addSpeed > 0d)
        {
            var applied = Math.Min(budget, addSpeed);
            velocityX += applied * wishX;
            velocityY += applied * wishY;
        }
    }

    private static long Ticks(int milliseconds) =>
        checked((long)Math.Round(Stopwatch.Frequency * milliseconds / 1_000d));

    private static double Heading(double x, double y) =>
        Normalize(Math.Atan2(y, x) * 180d / Math.PI);

    private static double ToRadians(double degrees) => degrees * Math.PI / 180d;

    private static double Normalize(double degrees)
    {
        var result = Math.IEEERemainder(degrees, 360d);
        return result == -180d ? 180d : result;
    }

    private readonly record struct ReplayResult(
        double FinalRouteError,
        double FinalViewRouteError,
        double MeanRouteError,
        double MeanViewRouteError,
        int LeftSteps,
        int RightSteps,
        int FallbackSteps,
        int AdaptiveSteps,
        double CrossTrackDistance,
        double PathAngleDegrees);
}
