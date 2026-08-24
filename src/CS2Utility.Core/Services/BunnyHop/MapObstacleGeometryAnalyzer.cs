using System.Numerics;
using CS2Utility.Core.Models;
using ValveResourceFormat.Renderer;

namespace CS2Utility.Core.Services.BunnyHop;

internal readonly record struct MapObstacleClearances(
    double Left,
    double Right,
    double Forward,
    double ForwardLeft,
    double ForwardRight,
    double Overhead,
    double LeftOverhead,
    double RightOverhead,
    double SourceOriginX,
    double SourceOriginY,
    double ProbeForwardX,
    double ProbeForwardY);

/// <summary>
/// Converts a coherent movement/origin snapshot into eight player-hull probes. Body
/// probes include pure lateral clearance plus center and curved forward corridors.
/// Overhead probes follow three ballistic lanes, and a hit is
/// classified as overhead only when the corresponding ground-height lane remains clear;
/// this prevents an ordinary wall from masquerading as a low doorway header.
/// </summary>
internal static class MapObstacleGeometryAnalyzer
{
    internal const float PlayerHullWidth = 32f;
    internal const float PlayerHullHeight = 72f;

    private const float PlayerHullSkin = 0.25f;
    internal const float MinimumDirectionSpeed = 20f;
    private const float MinimumForwardProbe = 96f;
    private const float MaximumForwardProbe = 256f;
    private const float MinimumSideProbe = 40f;
    private const float MaximumSideProbe = 112f;
    private const float ProbeLookaheadSeconds = 0.55f;
    private const float SideLookaheadSeconds = 0.24f;
    private const float JumpLaunchVelocity = 301.993f;
    private const float Gravity = 800f;
    private const float GroundPredictionStepSeconds = 1f / 64f;
    private const float MaximumAirbornePredictionStepSeconds = 1f / 32f;
    private const float MaximumBallisticSeconds = 0.65f;
    private const float LaneOffset = 24f;
    private const float FloorNormalThreshold = 0.45f;
    private const float SameObstacleTolerance = 3f;
    private const float BodySegmentLength = 8f;
    private const float MaximumStepHeight = 18f;
    private const float GroundFollowDistance = 20f;
    private const float GroundSnapSkin = 0.25f;
    private const float WalkableGroundNormalThreshold = 0.7f;
    private const float ClearanceEpsilon = 0.001f;
    private const float MaximumLateralChordError = 0.125f;

    private static readonly Vector3 HullCenterOffset = new(0f, 0f, PlayerHullHeight * 0.5f);
    private static readonly Vector3 HullHalfExtents = new(
        (PlayerHullWidth * 0.5f) - PlayerHullSkin,
        (PlayerHullWidth * 0.5f) - PlayerHullSkin,
        (PlayerHullHeight * 0.5f) - PlayerHullSkin);

    internal static bool TryAnalyze(
        IMapCollisionWorld world,
        in GameMovementTelemetry telemetry,
        Vector3 feetOrigin,
        out MapObstacleClearances clearances)
    {
        clearances = default;
        if (!IsFinite(feetOrigin) ||
            !double.IsFinite(telemetry.VelocityX) ||
            !double.IsFinite(telemetry.VelocityY) ||
            !double.IsFinite(telemetry.VelocityZ) ||
            !double.IsFinite(telemetry.ViewYawDegrees))
        {
            return false;
        }

        var velocity = new Vector3(
            checked((float)telemetry.VelocityX),
            checked((float)telemetry.VelocityY),
            checked((float)telemetry.VelocityZ));
        if (!IsFinite(velocity))
        {
            return false;
        }

        var horizontalSpeed = new Vector2(velocity.X, velocity.Y).Length();
        var forward = ResolveForward(telemetry, horizontalSpeed);
        if (!IsFinite(forward))
        {
            return false;
        }

        var left = new Vector3(-forward.Y, forward.X, 0f);
        var forwardProbe = Math.Clamp(
            horizontalSpeed * ProbeLookaheadSeconds,
            MinimumForwardProbe,
            MaximumForwardProbe);
        var sideProbe = Math.Clamp(
            horizontalSpeed * SideLookaheadSeconds,
            MinimumSideProbe,
            MaximumSideProbe);
        var useGroundFollowing = telemetry.IsOnGround == true;
        if (!TryLinearBodyLane(world, feetOrigin, left, sideProbe, useGroundFollowing, out var leftClearance) ||
            !TryLinearBodyLane(world, feetOrigin, -left, sideProbe, useGroundFollowing, out var rightClearance) ||
            !TryLinearBodyLane(world, feetOrigin, forward, forwardProbe, useGroundFollowing, out var forwardClearance) ||
            !TryCurvedBodyLane(world, feetOrigin, forward, left, horizontalSpeed, forwardProbe, 1f, useGroundFollowing, out var forwardLeftClearance) ||
            !TryCurvedBodyLane(world, feetOrigin, forward, left, horizontalSpeed, forwardProbe, -1f, useGroundFollowing, out var forwardRightClearance) ||
            !TryBallisticLane(world, telemetry, feetOrigin, forward, left, horizontalSpeed, forwardProbe, forwardClearance, 0f, out var overhead) ||
            !TryBallisticLane(world, telemetry, feetOrigin, forward, left, horizontalSpeed, forwardProbe, forwardLeftClearance, 1f, out var leftOverhead) ||
            !TryBallisticLane(world, telemetry, feetOrigin, forward, left, horizontalSpeed, forwardProbe, forwardRightClearance, -1f, out var rightOverhead))
        {
            return false;
        }

        clearances = new MapObstacleClearances(
            leftClearance,
            rightClearance,
            forwardClearance,
            forwardLeftClearance,
            forwardRightClearance,
            overhead,
            leftOverhead,
            rightOverhead,
            feetOrigin.X,
            feetOrigin.Y,
            forward.X,
            forward.Y);
        return true;
    }

    private static bool TryLinearBodyLane(
        IMapCollisionWorld world,
        Vector3 feetOrigin,
        Vector3 direction,
        float probeDistance,
        bool useGroundFollowing,
        out double clearance)
    {
        if (!useGroundFollowing)
        {
            var center = feetOrigin + HullCenterOffset;
            return TrySweepDistance(
                world,
                center,
                center + (direction * probeDistance),
                probeDistance,
                out clearance);
        }

        var segmentCount = Math.Max(1, checked((int)MathF.Ceiling(probeDistance / BodySegmentLength)));
        var currentFeet = feetOrigin;
        var previousDistance = 0f;
        for (var segment = 1; segment <= segmentCount; segment++)
        {
            var distance = probeDistance * (segment / (float)segmentCount);
            var desiredFeet = new Vector3(
                feetOrigin.X + (direction.X * distance),
                feetOrigin.Y + (direction.Y * distance),
                currentFeet.Z);
            if (!TryAdvanceGroundedSegment(
                    world,
                    currentFeet,
                    desiredFeet,
                    out var nextFeet,
                    out var hitFraction))
            {
                clearance = 0d;
                return false;
            }

            if (hitFraction.HasValue)
            {
                clearance = Math.Clamp(
                    previousDistance + ((distance - previousDistance) * hitFraction.Value),
                    0f,
                    probeDistance);
                return true;
            }

            currentFeet = nextFeet;
            previousDistance = distance;
        }

        clearance = probeDistance;
        return true;
    }

    private static bool TryCurvedBodyLane(
        IMapCollisionWorld world,
        Vector3 feetOrigin,
        Vector3 forward,
        Vector3 left,
        float horizontalSpeed,
        float probeDistance,
        float laneSign,
        bool useGroundFollowing,
        out double clearance)
    {
        clearance = probeDistance;
        var predictionSpeed = Math.Max(horizontalSpeed, MinimumForwardProbe / ProbeLookaheadSeconds);
        var duration = probeDistance / predictionSpeed;
        var maximumStepSeconds = useGroundFollowing
            ? GroundPredictionStepSeconds
            : MaximumAirbornePredictionStepSeconds;
        var segmentCount = CalculatePredictionSegmentCount(
            duration,
            maximumStepSeconds,
            laneSign);
        var lateralChordError = CalculateSmoothstepChordError(laneSign, segmentCount);
        var airborneHalfExtents = ExpandHullForPathError(left, lateralChordError, 0f);
        var previousFeet = feetOrigin;
        var previousHorizontalDistance = 0f;

        for (var segment = 1; segment <= segmentCount; segment++)
        {
            var progress = segment / (float)segmentCount;
            var horizontalDistance = probeDistance * progress;
            var laneProgress = progress * progress * (3f - (2f * progress));
            var pathFeet = feetOrigin +
                           (forward * horizontalDistance) +
                           (left * (laneSign * LaneOffset * laneProgress));
            var feet = new Vector3(pathFeet.X, pathFeet.Y, previousFeet.Z);
            float fraction;
            if (useGroundFollowing)
            {
                if (!TryAdvanceGroundedSegment(
                        world,
                        previousFeet,
                        feet,
                        out var nextFeet,
                        out var hitFraction))
                {
                    return false;
                }

                if (!hitFraction.HasValue)
                {
                    previousFeet = nextFeet;
                    previousHorizontalDistance = horizontalDistance;
                    continue;
                }

                fraction = hitFraction.Value;
            }
            else
            {
                var sweep = world.SweepAabb(
                    previousFeet + HullCenterOffset,
                    feet + HullCenterOffset,
                    airborneHalfExtents);
                if (!sweep.IsValid)
                {
                    return false;
                }

                if (!sweep.Hit)
                {
                    previousFeet = feet;
                    previousHorizontalDistance = horizontalDistance;
                    continue;
                }

                var segmentLength = Vector3.Distance(previousFeet, feet);
                fraction = segmentLength > Rubikon.Epsilon
                    ? Math.Clamp(sweep.Distance / segmentLength, 0f, 1f)
                    : 0f;
            }

            clearance = Math.Clamp(
                previousHorizontalDistance +
                ((horizontalDistance - previousHorizontalDistance) * fraction),
                0f,
                probeDistance);
            return true;
        }

        return true;
    }

    /// <summary>
    /// Advances one short grounded body segment using a Source-style step-up and
    /// ground-snap. A walkable ramp or <=18u stair changes probe Z instead of
    /// becoming a false wall; a tall wall or low ceiling still blocks the lane.
    /// </summary>
    private static bool TryAdvanceGroundedSegment(
        IMapCollisionWorld world,
        Vector3 fromFeet,
        Vector3 desiredFeet,
        out Vector3 nextFeet,
        out float? blockingHitFraction)
    {
        nextFeet = fromFeet;
        blockingHitFraction = null;
        var fromCenter = fromFeet + HullCenterOffset;
        var desiredCenter = desiredFeet + HullCenterOffset;
        var horizontalLength = Vector2.Distance(
            new Vector2(fromFeet.X, fromFeet.Y),
            new Vector2(desiredFeet.X, desiredFeet.Y));
        if (horizontalLength <= Rubikon.Epsilon)
        {
            return false;
        }

        var direct = world.SweepAabb(fromCenter, desiredCenter, HullHalfExtents);
        if (!direct.IsValid)
        {
            return false;
        }

        if (!direct.Hit)
        {
            return TrySnapGround(world, desiredCenter, out nextFeet);
        }

        var upward = world.SweepAabb(
            fromCenter,
            fromCenter + (Vector3.UnitZ * MaximumStepHeight),
            HullHalfExtents);
        if (!upward.IsValid)
        {
            return false;
        }

        var lift = upward.Hit
            ? Math.Max(0f, upward.Distance - GroundSnapSkin)
            : MaximumStepHeight;
        if (lift <= GroundSnapSkin)
        {
            blockingHitFraction = Math.Clamp(direct.Distance / horizontalLength, 0f, 1f);
            return true;
        }

        var raisedStart = fromCenter + (Vector3.UnitZ * lift);
        var raisedEnd = desiredCenter + (Vector3.UnitZ * lift);
        var raised = world.SweepAabb(raisedStart, raisedEnd, HullHalfExtents);
        if (!raised.IsValid)
        {
            return false;
        }

        if (raised.Hit)
        {
            blockingHitFraction = Math.Clamp(
                Math.Min(direct.Distance, raised.Distance) / horizontalLength,
                0f,
                1f);
            return true;
        }

        if (TrySnapGround(world, raisedEnd, out nextFeet, lift + GroundFollowDistance))
        {
            return true;
        }

        // A step into unsupported/non-walkable space is not proven traversable.
        blockingHitFraction = Math.Clamp(direct.Distance / horizontalLength, 0f, 1f);
        return true;
    }

    private static bool TrySnapGround(
        IMapCollisionWorld world,
        Vector3 center,
        out Vector3 feet,
        float distance = GroundFollowDistance)
    {
        feet = center - HullCenterOffset;
        var down = world.SweepAabb(
            center,
            center - (Vector3.UnitZ * distance),
            HullHalfExtents);
        if (!down.IsValid)
        {
            return false;
        }

        if (!down.Hit)
        {
            // A ledge/drop is not a wall. The next live sample supplies falling Z.
            return true;
        }

        if (down.HitNormal.Z < WalkableGroundNormalThreshold)
        {
            return false;
        }

        var descent = Math.Max(0f, down.Distance - GroundSnapSkin);
        feet = center - (Vector3.UnitZ * descent) - HullCenterOffset;
        return true;
    }

    private static Vector3 ResolveForward(in GameMovementTelemetry telemetry, float horizontalSpeed)
    {
        if (horizontalSpeed >= MinimumDirectionSpeed)
        {
            return Vector3.Normalize(new Vector3(
                (float)telemetry.VelocityX,
                (float)telemetry.VelocityY,
                0f));
        }

        var radians = telemetry.ViewYawDegrees * (Math.PI / 180d);
        return new Vector3((float)Math.Cos(radians), (float)Math.Sin(radians), 0f);
    }

    private static bool TrySweepDistance(
        IMapCollisionWorld world,
        Vector3 from,
        Vector3 to,
        float maximumDistance,
        out double clearance)
    {
        var result = world.SweepAabb(from, to, HullHalfExtents);
        if (!result.IsValid)
        {
            clearance = 0d;
            return false;
        }

        clearance = result.Hit
            ? Math.Clamp(result.Distance, 0f, maximumDistance)
            : maximumDistance;
        return true;
    }

    private static bool TryBallisticLane(
        IMapCollisionWorld world,
        in GameMovementTelemetry telemetry,
        Vector3 feetOrigin,
        Vector3 forward,
        Vector3 left,
        float horizontalSpeed,
        float probeDistance,
        double bodyClearance,
        float laneSign,
        out double clearance)
    {
        clearance = probeDistance;
        var predictionSpeed = Math.Max(horizontalSpeed, MinimumForwardProbe / ProbeLookaheadSeconds);
        var duration = Math.Min(MaximumBallisticSeconds, probeDistance / predictionSpeed);
        var initialVerticalVelocity = telemetry.IsOnGround == true
            ? JumpLaunchVelocity
            : (float)telemetry.VelocityZ;
        var segmentCount = CalculatePredictionSegmentCount(
            duration,
            MaximumAirbornePredictionStepSeconds,
            laneSign);
        var stepSeconds = duration / segmentCount;
        var lateralChordError = CalculateSmoothstepChordError(laneSign, segmentCount);
        var ballisticChordError = Gravity * stepSeconds * stepSeconds * 0.125f;
        var lowHalfExtents = ExpandHullForPathError(left, lateralChordError, 0f);
        var raisedHalfExtents = ExpandHullForPathError(
            left,
            lateralChordError,
            ballisticChordError * 0.5f);
        var raisedCenterShift = Vector3.UnitZ * (ballisticChordError * 0.5f);
        // When airborne, each low ballistic lane is exactly the body corridor that
        // was already swept above (including its conservative chord expansion).
        // Reusing that clearance removes one duplicate world query per segment.
        var reuseAirborneBodyClearance = telemetry.IsOnGround != true;
        var bodyLaneBlocked = bodyClearance < probeDistance - ClearanceEpsilon;
        var previousRaisedFeet = feetOrigin;
        var previousLowFeet = feetOrigin;
        var previousHorizontalDistance = 0f;

        for (var segment = 1; segment <= segmentCount; segment++)
        {
            var time = duration * (segment / (float)segmentCount);
            var horizontalDistance = Math.Min(probeDistance, predictionSpeed * time);
            var progress = Math.Clamp(horizontalDistance / probeDistance, 0f, 1f);
            var laneProgress = progress * progress * (3f - (2f * progress));
            var laneOffset = left * (laneSign * LaneOffset * laneProgress);
            var lowFeet = feetOrigin + (forward * horizontalDistance) + laneOffset;
            var verticalOffset = (initialVerticalVelocity * time) - (0.5f * Gravity * time * time);
            var raisedFeet = lowFeet + (Vector3.UnitZ * verticalOffset);

            var lowSweep = MapSweepResult.Invalid;
            if (!reuseAirborneBodyClearance)
            {
                lowSweep = world.SweepAabb(
                    previousLowFeet + HullCenterOffset,
                    lowFeet + HullCenterOffset,
                    lowHalfExtents);
            }

            var raisedSweep = world.SweepAabb(
                previousRaisedFeet + HullCenterOffset + raisedCenterShift,
                raisedFeet + HullCenterOffset + raisedCenterShift,
                raisedHalfExtents);
            if ((!reuseAirborneBodyClearance && !lowSweep.IsValid) || !raisedSweep.IsValid)
            {
                return false;
            }

            if (raisedSweep.Hit)
            {
                var segmentLength = Vector3.Distance(previousRaisedFeet, raisedFeet);
                var fraction = segmentLength > Rubikon.Epsilon
                    ? Math.Clamp(raisedSweep.Distance / segmentLength, 0f, 1f)
                    : 0f;
                var hitHorizontalDistance = previousHorizontalDistance +
                                            ((horizontalDistance - previousHorizontalDistance) * fraction);
                var lowHitBeforeSamePoint = reuseAirborneBodyClearance
                    ? bodyLaneBlocked && bodyClearance <= hitHorizontalDistance + SameObstacleTolerance
                    : IsLowSweepBlockedBefore(
                        lowSweep,
                        previousLowFeet,
                        lowFeet,
                        previousHorizontalDistance,
                        horizontalDistance,
                        hitHorizontalDistance);
                var isFloor = raisedSweep.HitNormal.Z >= FloorNormalThreshold;
                if (!lowHitBeforeSamePoint && !isFloor)
                {
                    clearance = Math.Clamp(hitHorizontalDistance, 0f, probeDistance);
                    return true;
                }

                // A wall/body collision or predicted landing is not an overhead obstacle.
                return true;
            }

            if (reuseAirborneBodyClearance
                    ? bodyLaneBlocked && bodyClearance <= horizontalDistance + ClearanceEpsilon
                    : lowSweep.Hit)
            {
                // This lane is body-blocked first; the side/forward governor handles it.
                return true;
            }

            previousLowFeet = lowFeet;
            previousRaisedFeet = raisedFeet;
            previousHorizontalDistance = horizontalDistance;
        }

        return true;
    }

    private static bool IsLowSweepBlockedBefore(
        in MapSweepResult lowSweep,
        Vector3 previousLowFeet,
        Vector3 lowFeet,
        float previousHorizontalDistance,
        float horizontalDistance,
        float raisedHitHorizontalDistance)
    {
        if (!lowSweep.Hit)
        {
            return false;
        }

        var lowSegmentLength = Vector3.Distance(previousLowFeet, lowFeet);
        var lowFraction = lowSegmentLength > Rubikon.Epsilon
            ? Math.Clamp(lowSweep.Distance / lowSegmentLength, 0f, 1f)
            : 0f;
        var lowHitHorizontalDistance = previousHorizontalDistance +
                                       ((horizontalDistance - previousHorizontalDistance) * lowFraction);
        return lowHitHorizontalDistance <= raisedHitHorizontalDistance + SameObstacleTolerance;
    }

    private static int CalculatePredictionSegmentCount(
        float duration,
        float maximumStepSeconds,
        float laneSign)
    {
        var timeBoundedCount = Math.Max(
            1,
            checked((int)MathF.Ceiling(duration / maximumStepSeconds)));
        if (MathF.Abs(laneSign) <= float.Epsilon)
        {
            return timeBoundedCount;
        }

        // The smoothstep lateral lane has max chord error 0.75*A/N^2.
        var lateralBoundedCount = checked((int)MathF.Ceiling(MathF.Sqrt(
            MathF.Abs(laneSign) * LaneOffset * 0.75f / MaximumLateralChordError)));
        return Math.Max(timeBoundedCount, lateralBoundedCount);
    }

    private static float CalculateSmoothstepChordError(float laneSign, int segmentCount)
    {
        // smoothstep(p) = 3p^2 - 2p^3 has |f''(p)| <= 6. The linear chord
        // interpolation error is bounded by max(|f''|) * h^2 / 8.
        var normalizedStep = 1f / segmentCount;
        return MathF.Abs(laneSign) * LaneOffset * 0.75f * normalizedStep * normalizedStep;
    }

    private static Vector3 ExpandHullForPathError(
        Vector3 lateralDirection,
        float lateralChordError,
        float verticalChordError) =>
        new(
            HullHalfExtents.X + (MathF.Abs(lateralDirection.X) * lateralChordError),
            HullHalfExtents.Y + (MathF.Abs(lateralDirection.Y) * lateralChordError),
            HullHalfExtents.Z + verticalChordError);

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
