using System.Diagnostics;
using System.Text;
using CS2Utility.Core.Models;
using CS2Utility.Core.Services.BunnyHop;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class AdaptiveMemoryPhysicalHandoffCadenceTests
{
    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(48)]
    [InlineData(64)]
    [InlineData(120)]
    public void MissingCommandTick_PhysicalReleaseEventuallyRestoresADAndMouse(int memoryCadenceMs)
    {
        const double mouseDegreesPerCount = 0.022d;
        const double physicsSeconds = 1d / 64d;
        const double physicsAcceleration = 12d * 250d * physicsSeconds;
        const int outputCadenceMs = 4;
        var planner = new MomentumStrafePlanner(
            sensitivity: 1d,
            directionHold: TimeSpan.FromMilliseconds(384),
            stepInterval: TimeSpan.FromMilliseconds(outputCadenceMs),
            maximumMouseStep: 64,
            maximumYawDegreesPerSecond: 48d);
        var filter = new GameMovementTelemetryFilter(
            maximumSampleAge: TimeSpan.FromMilliseconds(50),
            maximumSampleGap: TimeSpan.FromMilliseconds(200),
            actuationLead: TimeSpan.FromMilliseconds(outputCadenceMs));
        var controller = new AdaptiveMemoryStrafeController(
            sensitivity: 1d,
            stepInterval: TimeSpan.FromMilliseconds(outputCadenceMs),
            maximumMouseStep: 64,
            maximumYawDegreesPerSecond: 48d,
            maximumSampleAge: TimeSpan.FromMilliseconds(50));

        // A realistic release snapshot: velocity course is the new route, while
        // the physical mouse has left the camera several degrees ahead of it.
        var velocityHeading = 8d;
        var speed = 300d;
        var velocityX = speed * Math.Cos(ToRadians(velocityHeading));
        var velocityY = speed * Math.Sin(ToRadians(velocityHeading));
        var viewYaw = 14d;
        var route = velocityHeading;
        var baseTimestamp = Stopwatch.Frequency * 100L;
        // Engine keeps this filter warm while physical steering owns A/D. Seed
        // the same stable no-command-tick chain before the post-quiet handoff.
        for (var warmupIndex = 4; warmupIndex >= 1; warmupIndex--)
        {
            var warmupTimestamp = baseTimestamp - Ticks(warmupIndex * memoryCadenceMs);
            _ = filter.Observe(
                new GameMovementTelemetry(
                    velocityX,
                    velocityY,
                    velocityZ: 0d,
                    viewYawDegrees: viewYaw,
                    isOnGround: false),
                warmupTimestamp,
                warmupTimestamp);
        }

        controller.ResetForPhysicalHandoff(route, viewYaw);
        planner.RebaseAtCurrentView();

        var sampleNumber = 0;
        var nextSampleMs = 0;
        var lastSampleMs = int.MinValue;
        var physicsAccumulator = 0d;
        var movement = MovementKeys.None;
        var filtered = default(FilteredGameMovementTelemetry);
        var rawTimestamp = 0L;
        var deliveredOffset = 0;
        var left = 0;
        var right = 0;
        var firstLeftMs = -1;
        var firstRightMs = -1;
        var positiveMouse = 0;
        var negativeMouse = 0;
        var readySamples = 0;
        var trace = new StringBuilder();

        for (var elapsedMs = 0; elapsedMs <= 10_000; elapsedMs += outputCadenceMs)
        {
            var nowTimestamp = baseTimestamp + Ticks(elapsedMs);
            if (elapsedMs >= nextSampleMs)
            {
                rawTimestamp = nowTimestamp;
                lastSampleMs = elapsedMs;
                sampleNumber++;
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
                readySamples += filtered.IsReady ? 1 : 0;
            }

            var planned = planner.PeekNextStep();
            var hasFreshObservation = elapsedMs - lastSampleMs <= 50;
            var controllerTelemetry = hasFreshObservation
                ? filtered
                : filtered with { IsReady = false };
            if (!hasFreshObservation)
            {
                // The engine replaces an observation older than MaximumVisualAge
                // with an invalid placeholder and resets only transient controller
                // state while preserving the captured physical-handoff route.
                controller.ResetForTelemetryGap();
            }

            MomentumStrafeStep output;
            if (!controller.TryCorrect(planned, controllerTelemetry, nowTimestamp, deliveredOffset, out output))
            {
                output = controller.RecoverBoundedRoute(
                    planned,
                    deliveredOffset,
                    hasFreshObservation ? viewYaw : null,
                    hasFreshObservation ? rawTimestamp : 0);
            }

            movement = output.Movement;
            viewYaw = Normalize(viewYaw - (output.MouseDeltaX * mouseDegreesPerCount));
            deliveredOffset += output.MouseDeltaX;
            left += movement == MovementKeys.Left ? 1 : 0;
            right += movement == MovementKeys.Right ? 1 : 0;
            if (movement == MovementKeys.Left && firstLeftMs < 0)
            {
                firstLeftMs = elapsedMs;
            }

            if (movement == MovementKeys.Right && firstRightMs < 0)
            {
                firstRightMs = elapsedMs;
            }
            positiveMouse += output.MouseDeltaX > 0 ? 1 : 0;
            negativeMouse += output.MouseDeltaX < 0 ? 1 : 0;
            if (!BunnyHopEngine.ShouldFreezeAdaptivePlanner(
                    controller.LastDecision.Status,
                    output.Movement))
            {
                planner.CommitNextStep();
            }

            physicsAccumulator += outputCadenceMs / 1_000d;
            while (physicsAccumulator + 1e-12d >= physicsSeconds)
            {
                ApplyAirAcceleration(
                    ref velocityX,
                    ref velocityY,
                    viewYaw,
                    movement,
                    physicsAcceleration);
                physicsAccumulator -= physicsSeconds;
            }

            if (elapsedMs % 100 == 0)
            {
                trace.AppendLine(
                    $"t={elapsedMs,4} sample={sampleNumber,3} filter={filtered.Status,-20} ready={filtered.IsReady,-5} " +
                    $"ctrl={controller.LastDecision.Status,-24} ad={movement,-5} dx={output.MouseDeltaX,3} " +
                    $"view={viewYaw,7:0.000} course={Heading(velocityX, velocityY),7:0.000}");
            }
        }

        Assert.False(filtered.UsesExactCommandTick);
        Assert.Equal(-1, filtered.CommandTick);
        Assert.True(
            readySamples > 0 &&
            left > 0 &&
            right > 0 &&
            firstLeftMs <= 3_000 &&
            firstRightMs <= 3_000 &&
            positiveMouse > 0 &&
            negativeMouse > 0,
            $"cadence={memoryCadenceMs}; ready={readySamples}; L={left}@{firstLeftMs}ms; " +
            $"R={right}@{firstRightMs}ms; +dx={positiveMouse}; -dx={negativeMouse}\n{trace}");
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

    private static double Heading(double x, double y) => Normalize(Math.Atan2(y, x) * 180d / Math.PI);

    private static double ToRadians(double degrees) => degrees * Math.PI / 180d;

    private static double Normalize(double degrees)
    {
        var result = Math.IEEERemainder(degrees, 360d);
        return result == -180d ? 180d : result;
    }
}
