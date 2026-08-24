using System.Diagnostics;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services.BunnyHop;

internal enum MapObstacleFilterStatus
{
    None,
    Ready,
    Unsupported,
    Invalid,
    NonFinite,
    FutureTimestamp,
    Stale,
    TimestampRegression,
    IncoherentDuplicate,
}

/// <summary>
/// Snapshot geometry đã qua kiểm tra coherence/freshness. Clearance giảm
/// được nhận ngay; clearance tăng bị slew-limit để một khe hẹp không
/// biến mất chỉ vì một probe liệng ra ngoài trong một tick.
/// </summary>
internal readonly record struct FilteredMapObstacleObservation
{
    internal bool IsReady { get; init; }

    internal bool IsNewSample { get; init; }

    internal bool IsSupported { get; init; }

    internal MapObstacleFilterStatus Status { get; init; }

    internal string? CurrentMapName { get; init; }

    internal string? DiagnosticCode { get; init; }

    internal long SampleTimestamp { get; init; }

    internal TimeSpan SampleAge { get; init; }

    internal double LeftClearance { get; init; }

    internal double RightClearance { get; init; }

    internal double ForwardClearance { get; init; }

    internal double ForwardLeftClearance { get; init; }

    internal double ForwardRightClearance { get; init; }

    internal double OverheadClearance { get; init; }

    internal double LeftOverheadClearance { get; init; }

    internal double RightOverheadClearance { get; init; }

    internal bool HasProbeFrame { get; init; }

    internal double SourceOriginX { get; init; }

    internal double SourceOriginY { get; init; }

    internal double ProbeForwardX { get; init; }

    internal double ProbeForwardY { get; init; }
}

/// <summary>
/// Bộ lọc geometry không cấp phát trên hot path. Nó không làm warm-up:
/// hull sweep là phép đo tuyệt đối nên mẫu coherent đầu tiên có thể
/// chặn va chạm ngay. Mọi lỗi đều trả IsReady=false để caller fail-open.
/// </summary>
internal sealed class MapObstacleObservationFilter
{
    private const double MaximumPlausibleClearance = 1_000_000d;

    private readonly TimeSpan _maximumSampleAge;
    private readonly double _maximumClearanceRisePerSecond;

    private MapObstacleObservation? _lastRaw;
    private FilteredMapObstacleObservation _lastFiltered;
    private bool _hasSample;

    internal MapObstacleObservationFilter(
        TimeSpan maximumSampleAge,
        double maximumClearanceRisePerSecond = 2_400d)
    {
        if (maximumSampleAge <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumSampleAge));
        }

        if (!double.IsFinite(maximumClearanceRisePerSecond) || maximumClearanceRisePerSecond <= 0d)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumClearanceRisePerSecond));
        }

        _maximumSampleAge = maximumSampleAge;
        _maximumClearanceRisePerSecond = maximumClearanceRisePerSecond;
    }

    internal FilteredMapObstacleObservation Observe(
        in MapObstacleObservation observation,
        long nowTimestamp)
    {
        if (!observation.IsSupported)
        {
            return Unready(
                MapObstacleFilterStatus.Unsupported,
                observation,
                nowTimestamp,
                isSupported: false);
        }

        if (!observation.IsValid || string.IsNullOrWhiteSpace(observation.CurrentMapName) ||
            observation.Timestamp <= 0)
        {
            return Unready(
                MapObstacleFilterStatus.Invalid,
                observation,
                nowTimestamp,
                isSupported: true);
        }

        if (!HasFiniteClearances(observation))
        {
            return Unready(
                MapObstacleFilterStatus.NonFinite,
                observation,
                nowTimestamp,
                isSupported: true);
        }

        if (nowTimestamp < observation.Timestamp)
        {
            return Unready(
                MapObstacleFilterStatus.FutureTimestamp,
                observation,
                nowTimestamp,
                isSupported: true);
        }

        var age = Elapsed(observation.Timestamp, nowTimestamp);
        if (age > _maximumSampleAge)
        {
            return Unready(
                MapObstacleFilterStatus.Stale,
                observation,
                nowTimestamp,
                isSupported: true,
                age);
        }

        if (_hasSample && observation.Timestamp < _lastRaw!.Timestamp)
        {
            return Unready(
                MapObstacleFilterStatus.TimestampRegression,
                observation,
                nowTimestamp,
                isSupported: true,
                age);
        }

        var isSameMap = _hasSample && string.Equals(
            observation.CurrentMapName,
            _lastRaw!.CurrentMapName,
            StringComparison.OrdinalIgnoreCase);
        var sourceSampleRelation = isSameMap
            ? CompareSourceSample(observation, _lastRaw!)
            : SourceSampleRelation.New;
        if (isSameMap && sourceSampleRelation == SourceSampleRelation.Same)
        {
            if (!HasCoherentPayload(observation, _lastRaw!))
            {
                return Unready(
                    MapObstacleFilterStatus.IncoherentDuplicate,
                    observation,
                    nowTimestamp,
                    isSupported: true,
                    age);
            }

            var refreshed = _lastFiltered with
            {
                IsNewSample = false,
                SampleTimestamp = observation.Timestamp,
                SampleAge = age,
            };
            _lastRaw = observation;
            _lastFiltered = refreshed;
            return refreshed;
        }

        var elapsedSeconds = isSameMap
            ? Elapsed(_lastRaw!.Timestamp, observation.Timestamp).TotalSeconds
            : 0d;
        var maximumRise = elapsedSeconds > 0d
            ? _maximumClearanceRisePerSecond * elapsedSeconds
            : 0d;

        var hasProbeFrame = TryResolveProbeFrame(
            observation,
            out var sourceOriginX,
            out var sourceOriginY,
            out var probeForwardX,
            out var probeForwardY);
        var filtered = new FilteredMapObstacleObservation
        {
            IsReady = true,
            // View/raw-origin can legitimately change while CS2 still reports the
            // same command tick. Refresh the absolute sweep immediately, but do not
            // let that second poll advance sample-counted debounce/hysteresis.
            IsNewSample = sourceSampleRelation == SourceSampleRelation.New,
            IsSupported = true,
            Status = MapObstacleFilterStatus.Ready,
            CurrentMapName = observation.CurrentMapName,
            DiagnosticCode = observation.DiagnosticCode,
            SampleTimestamp = observation.Timestamp,
            SampleAge = age,
            LeftClearance = FilterClearance(
                observation.LeftClearance,
                _lastFiltered.LeftClearance,
                isSameMap,
                maximumRise),
            RightClearance = FilterClearance(
                observation.RightClearance,
                _lastFiltered.RightClearance,
                isSameMap,
                maximumRise),
            ForwardClearance = FilterClearance(
                observation.ForwardClearance,
                _lastFiltered.ForwardClearance,
                isSameMap,
                maximumRise),
            ForwardLeftClearance = FilterClearance(
                observation.ForwardLeftClearance,
                _lastFiltered.ForwardLeftClearance,
                isSameMap,
                maximumRise),
            ForwardRightClearance = FilterClearance(
                observation.ForwardRightClearance,
                _lastFiltered.ForwardRightClearance,
                isSameMap,
                maximumRise),
            OverheadClearance = FilterClearance(
                observation.OverheadObstacleClearance,
                _lastFiltered.OverheadClearance,
                isSameMap,
                maximumRise),
            LeftOverheadClearance = FilterClearance(
                observation.LeftOverheadClearance,
                _lastFiltered.LeftOverheadClearance,
                isSameMap,
                maximumRise),
            RightOverheadClearance = FilterClearance(
                observation.RightOverheadClearance,
                _lastFiltered.RightOverheadClearance,
                isSameMap,
                maximumRise),
            HasProbeFrame = hasProbeFrame,
            SourceOriginX = sourceOriginX,
            SourceOriginY = sourceOriginY,
            ProbeForwardX = probeForwardX,
            ProbeForwardY = probeForwardY,
        };

        _lastRaw = observation;
        _lastFiltered = filtered;
        _hasSample = true;
        return filtered;
    }

    internal void Reset()
    {
        _lastRaw = default;
        _lastFiltered = default;
        _hasSample = false;
    }

    private static double FilterClearance(
        double raw,
        double previous,
        bool hasPrevious,
        double maximumRise) =>
        !hasPrevious || raw <= previous
            ? raw
            : Math.Min(raw, previous + maximumRise);

    private static bool HasFiniteClearances(in MapObstacleObservation observation) =>
        IsPlausibleClearance(observation.LeftClearance) &&
        IsPlausibleClearance(observation.RightClearance) &&
        IsPlausibleClearance(observation.ForwardClearance) &&
        IsPlausibleClearance(observation.ForwardLeftClearance) &&
        IsPlausibleClearance(observation.ForwardRightClearance) &&
        IsPlausibleClearance(observation.OverheadObstacleClearance) &&
        IsPlausibleClearance(observation.LeftOverheadClearance) &&
        IsPlausibleClearance(observation.RightOverheadClearance);

    private static bool IsPlausibleClearance(double value) =>
        double.IsFinite(value) && value is >= 0d and <= MaximumPlausibleClearance;

    private static SourceSampleRelation CompareSourceSample(
        in MapObstacleObservation current,
        in MapObstacleObservation previous)
    {
        if (current.SourceCommandTick.HasValue || previous.SourceCommandTick.HasValue)
        {
            if (!current.SourceCommandTick.HasValue || !previous.SourceCommandTick.HasValue ||
                current.SourceCommandTick.Value != previous.SourceCommandTick.Value)
            {
                return SourceSampleRelation.New;
            }

            if (current.SourceSnapshotIdentity.HasValue &&
                previous.SourceSnapshotIdentity.HasValue &&
                current.SourceSnapshotIdentity.Value == previous.SourceSnapshotIdentity.Value)
            {
                return SourceSampleRelation.Same;
            }

            if (!current.SourceSnapshotIdentity.HasValue &&
                !previous.SourceSnapshotIdentity.HasValue)
            {
                // Compatibility for estimators which provide a command tick but no
                // finer snapshot identity: one tick remains one immutable sample.
                return SourceSampleRelation.Same;
            }

            return SourceSampleRelation.RefreshWithinTick;
        }

        if (current.SourceSnapshotIdentity.HasValue || previous.SourceSnapshotIdentity.HasValue)
        {
            return current.SourceSnapshotIdentity.HasValue &&
                   previous.SourceSnapshotIdentity.HasValue &&
                   current.SourceSnapshotIdentity.Value == previous.SourceSnapshotIdentity.Value
                ? SourceSampleRelation.Same
                : SourceSampleRelation.New;
        }

        // Compatibility path for third-party estimators compiled against the original
        // model: identical observation timestamps retain the old duplicate semantics.
        return current.Timestamp == previous.Timestamp
            ? SourceSampleRelation.Same
            : SourceSampleRelation.New;
    }

    private enum SourceSampleRelation
    {
        Same,
        RefreshWithinTick,
        New,
    }

    private static bool HasCoherentPayload(
        in MapObstacleObservation current,
        in MapObstacleObservation previous) =>
        string.Equals(current.CurrentMapName, previous.CurrentMapName, StringComparison.OrdinalIgnoreCase) &&
        current.IsSupported == previous.IsSupported &&
        current.IsValid == previous.IsValid &&
        string.Equals(current.DiagnosticCode, previous.DiagnosticCode, StringComparison.Ordinal) &&
        current.LeftClearance.Equals(previous.LeftClearance) &&
        current.RightClearance.Equals(previous.RightClearance) &&
        current.ForwardClearance.Equals(previous.ForwardClearance) &&
        current.ForwardLeftClearance.Equals(previous.ForwardLeftClearance) &&
        current.ForwardRightClearance.Equals(previous.ForwardRightClearance) &&
        current.OverheadObstacleClearance.Equals(previous.OverheadObstacleClearance) &&
        current.LeftOverheadClearance.Equals(previous.LeftOverheadClearance) &&
        current.RightOverheadClearance.Equals(previous.RightOverheadClearance) &&
        Nullable.Equals(current.SourceOriginX, previous.SourceOriginX) &&
        Nullable.Equals(current.SourceOriginY, previous.SourceOriginY) &&
        Nullable.Equals(current.ProbeForwardX, previous.ProbeForwardX) &&
        Nullable.Equals(current.ProbeForwardY, previous.ProbeForwardY);

    private static bool TryResolveProbeFrame(
        in MapObstacleObservation observation,
        out double originX,
        out double originY,
        out double forwardX,
        out double forwardY)
    {
        originX = observation.SourceOriginX ?? 0d;
        originY = observation.SourceOriginY ?? 0d;
        forwardX = observation.ProbeForwardX ?? 0d;
        forwardY = observation.ProbeForwardY ?? 0d;
        if (!observation.SourceOriginX.HasValue ||
            !observation.SourceOriginY.HasValue ||
            !observation.ProbeForwardX.HasValue ||
            !observation.ProbeForwardY.HasValue)
        {
            return false;
        }

        var length = Math.Sqrt((forwardX * forwardX) + (forwardY * forwardY));
        if (!double.IsFinite(length) || length <= 1e-6d)
        {
            return false;
        }

        forwardX /= length;
        forwardY /= length;
        return true;
    }

    private static FilteredMapObstacleObservation Unready(
        MapObstacleFilterStatus status,
        in MapObstacleObservation observation,
        long nowTimestamp,
        bool isSupported,
        TimeSpan? age = null) =>
        new()
        {
            IsReady = false,
            IsSupported = isSupported,
            Status = status,
            CurrentMapName = observation.CurrentMapName,
            DiagnosticCode = observation.DiagnosticCode,
            SampleTimestamp = observation.Timestamp,
            SampleAge = age ?? (observation.Timestamp > 0 && nowTimestamp >= observation.Timestamp
                ? Elapsed(observation.Timestamp, nowTimestamp)
                : TimeSpan.Zero),
        };

    private static TimeSpan Elapsed(long start, long end) =>
        TimeSpan.FromSeconds((end - start) / (double)Stopwatch.Frequency);
}

internal readonly record struct MapObstacleAvoidanceDecision
{
    internal MomentumStrafeStep AdjustedStep { get; init; }

    internal SideObstacleAvoidanceState SideState { get; init; }

    internal LowHeadroomAvoidanceState LowHeadroomState { get; init; }

    internal bool SuppressJump { get; init; }

    /// <summary>
    /// Caller không được CommitNextStep khi controller đang phát một
    /// movement khác nominal step hoặc đang neutral để debounce.
    /// </summary>
    internal bool ShouldFreezePlanner { get; init; }

    internal bool WasAdjusted { get; init; }

    internal bool IsPhysicalOverride { get; init; }

    /// <summary>
    /// One-shot edge emitted after at least one avoidance-owned/frozen mouse step
    /// and before nominal planning resumes. Engine must rebase planner/synthetic
    /// offset on the current raw view, while keeping this decision neutral.
    /// </summary>
    internal bool RequiresPlannerRebase { get; init; }

    /// <summary>
    /// Geometry owns the emitted input whenever it changes the nominal step or
    /// deliberately freezes it. A rebase edge is included defensively so the
    /// engine can never feed the pre-rebase Peek step into adaptive correction.
    /// </summary>
    internal bool OwnsActuation =>
        WasAdjusted || ShouldFreezePlanner || RequiresPlannerRebase;

    /// <summary>
    /// The nominal planner step must remain unconsumed for avoidance and for
    /// the one neutral tick used to establish a new route baseline.
    /// </summary>
    internal bool PreventsPlannerConsumption =>
        ShouldFreezePlanner || RequiresPlannerRebase;

    internal double LookaheadDistance { get; init; }

    internal double SideClearanceThreshold { get; init; }
}

/// <summary>
/// Arbiter thuần túy giữa geometry và nominal MomentumStrafeStep. Chỉ khi
/// nominal path sắp va chạm nó mới đổi A/D + mouse; Clear và mọi
/// telemetry lỗi trả nguyên byte-for-byte step cũ. Direction latch, switch
/// debounce và exit hysteresis ngăn probe nằm sát mép cửa làm rung A/D.
/// </summary>
internal sealed class MapObstacleAvoidanceController
{
    private const double DefaultMinimumLookahead = 72d;
    private const double DefaultMaximumLookahead = 224d;
    private const double DefaultLookaheadSeconds = 0.45d;
    private const double DefaultMinimumSideClearance = 22d;
    private const double DefaultMaximumSideClearance = 48d;
    private const double DefaultSideLookaheadSeconds = 0.06d;
    private const double DefaultSideBaseClearance = 18d;
    private const double DefaultExitClearanceMargin = 20d;
    private const double DefaultSideExitClearanceMargin = 8d;
    private const double DefaultDirectionSwitchMargin = 16d;
    private const double DefaultCriticalClearanceScale = 0.45d;
    private const double DefaultOverheadExitMargin = 12d;
    private const double DefaultDoorwaySetupLeadSeconds = 0.09d;
    private const double DefaultMinimumDoorwaySetupLead = 24d;
    private const double DefaultMaximumDoorwaySetupLead = 40d;
    private const int DefaultDoorwayReturnConfirmationSamples = 2;
    private const int DefaultDoorwayMinimumOutboundSamples = 3;
    private const int DefaultDoorwayMaximumSetupSamples = 12;
    private const double DefaultDoorwayMinimumOutboundDistance = 12d;
    private const double DefaultDoorwayReturnLateralTolerance = 7d;
    private const int DefaultDirectionSwitchSamples = 2;
    private const int DefaultClearSamples = 3;

    private readonly double _minimumLookahead;
    private readonly double _maximumLookahead;
    private readonly double _lookaheadSeconds;
    private readonly double _minimumSideClearance;
    private readonly double _maximumSideClearance;
    private readonly double _sideLookaheadSeconds;
    private readonly double _sideBaseClearance;
    private readonly double _exitClearanceMargin;
    private readonly double _sideExitClearanceMargin;
    private readonly double _directionSwitchMargin;
    private readonly double _criticalClearanceScale;
    private readonly double _overheadExitMargin;
    private readonly int _directionSwitchSamples;
    private readonly int _clearSamples;

    private AvoidanceDirection _latchedDirection;
    private AvoidanceDirection _pendingDirection;
    private int _pendingDirectionSamples;
    private int _sideClearSamples;
    private int _headClearSamples;
    private bool _sideAvoidanceActive;
    private bool _sideBlocked;
    private bool _headroomAvoidanceActive;
    private bool _avoidanceActuationSeen;
    private DoorwayManeuverPhase _doorwayPhase;
    private AvoidanceDirection _doorwayOutboundDirection;
    private int _doorwayReturnConfirmationSamples;
    private int _doorwayReturnClearSamples;
    private int _doorwayOutboundFreshSamples;
    private bool _doorwayStartedAsSetup;
    private bool _doorwaySetupExhausted;
    private bool _doorwayHasAnchor;
    private double _doorwayAnchorOriginX;
    private double _doorwayAnchorOriginY;
    private double _doorwayAnchorForwardX;
    private double _doorwayAnchorForwardY;
    private double _doorwayRequiredForwardProgress;
    private string? _mapName;

    internal MapObstacleAvoidanceController(
        double minimumLookahead = DefaultMinimumLookahead,
        double maximumLookahead = DefaultMaximumLookahead,
        double lookaheadSeconds = DefaultLookaheadSeconds,
        double minimumSideClearance = DefaultMinimumSideClearance,
        double maximumSideClearance = DefaultMaximumSideClearance,
        double sideLookaheadSeconds = DefaultSideLookaheadSeconds,
        double sideBaseClearance = DefaultSideBaseClearance,
        double exitClearanceMargin = DefaultExitClearanceMargin,
        double sideExitClearanceMargin = DefaultSideExitClearanceMargin,
        double directionSwitchMargin = DefaultDirectionSwitchMargin,
        double criticalClearanceScale = DefaultCriticalClearanceScale,
        double overheadExitMargin = DefaultOverheadExitMargin,
        int directionSwitchSamples = DefaultDirectionSwitchSamples,
        int clearSamples = DefaultClearSamples)
    {
        ValidateFinitePositive(minimumLookahead, nameof(minimumLookahead));
        ValidateFinitePositive(maximumLookahead, nameof(maximumLookahead));
        ValidateFinitePositive(lookaheadSeconds, nameof(lookaheadSeconds));
        ValidateFinitePositive(minimumSideClearance, nameof(minimumSideClearance));
        ValidateFinitePositive(maximumSideClearance, nameof(maximumSideClearance));
        ValidateFinitePositive(sideLookaheadSeconds, nameof(sideLookaheadSeconds));
        ValidateFinitePositive(sideBaseClearance, nameof(sideBaseClearance));
        ValidateFinitePositive(exitClearanceMargin, nameof(exitClearanceMargin));
        ValidateFinitePositive(sideExitClearanceMargin, nameof(sideExitClearanceMargin));
        ValidateFinitePositive(directionSwitchMargin, nameof(directionSwitchMargin));
        ValidateFinitePositive(overheadExitMargin, nameof(overheadExitMargin));
        if (maximumLookahead < minimumLookahead)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumLookahead));
        }

        if (maximumSideClearance < minimumSideClearance)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumSideClearance));
        }

        if (!double.IsFinite(criticalClearanceScale) || criticalClearanceScale is <= 0d or >= 1d)
        {
            throw new ArgumentOutOfRangeException(nameof(criticalClearanceScale));
        }

        if (directionSwitchSamples is < 1 or > 16)
        {
            throw new ArgumentOutOfRangeException(nameof(directionSwitchSamples));
        }

        if (clearSamples is < 1 or > 16)
        {
            throw new ArgumentOutOfRangeException(nameof(clearSamples));
        }

        _minimumLookahead = minimumLookahead;
        _maximumLookahead = maximumLookahead;
        _lookaheadSeconds = lookaheadSeconds;
        _minimumSideClearance = minimumSideClearance;
        _maximumSideClearance = maximumSideClearance;
        _sideLookaheadSeconds = sideLookaheadSeconds;
        _sideBaseClearance = sideBaseClearance;
        _exitClearanceMargin = exitClearanceMargin;
        _sideExitClearanceMargin = sideExitClearanceMargin;
        _directionSwitchMargin = directionSwitchMargin;
        _criticalClearanceScale = criticalClearanceScale;
        _overheadExitMargin = overheadExitMargin;
        _directionSwitchSamples = directionSwitchSamples;
        _clearSamples = clearSamples;
    }

    internal MapObstacleAvoidanceDecision Decide(
        in MomentumStrafeStep planned,
        in FilteredMapObstacleObservation geometry,
        double horizontalSpeed,
        bool physicalOverride,
        bool useSideObstacleAvoidance,
        bool useLowHeadroomAvoidance)
    {
        if (!useSideObstacleAvoidance && !useLowHeadroomAvoidance)
        {
            var requiresPlannerRebase = _avoidanceActuationSeen;
            Reset();
            return requiresPlannerRebase
                ? PlannerRebase(
                    planned,
                    SideObstacleAvoidanceState.Disabled,
                    LowHeadroomAvoidanceState.Disabled)
                : Bypass(
                    planned,
                    SideObstacleAvoidanceState.Disabled,
                    LowHeadroomAvoidanceState.Disabled);
        }

        if (geometry.Status == MapObstacleFilterStatus.Unsupported)
        {
            var requiresPlannerRebase = _avoidanceActuationSeen;
            ResetTransient();
            var unsupportedSideState = useSideObstacleAvoidance
                ? SideObstacleAvoidanceState.Unsupported
                : SideObstacleAvoidanceState.Disabled;
            var unsupportedHeadroomState = useLowHeadroomAvoidance
                ? LowHeadroomAvoidanceState.Unsupported
                : LowHeadroomAvoidanceState.Disabled;
            return requiresPlannerRebase
                ? PlannerRebase(planned, unsupportedSideState, unsupportedHeadroomState)
                : Bypass(planned, unsupportedSideState, unsupportedHeadroomState);
        }

        if (!geometry.IsReady || !double.IsFinite(horizontalSpeed) || horizontalSpeed < 0d)
        {
            var isStale = geometry.Status is
                MapObstacleFilterStatus.Stale or
                MapObstacleFilterStatus.TimestampRegression or
                MapObstacleFilterStatus.IncoherentDuplicate;
            var requiresPlannerRebase = _avoidanceActuationSeen;
            ResetTransient();
            var unreadySideState = useSideObstacleAvoidance
                ? isStale ? SideObstacleAvoidanceState.Stale : SideObstacleAvoidanceState.WaitingForGeometry
                : SideObstacleAvoidanceState.Disabled;
            var unreadyHeadroomState = useLowHeadroomAvoidance
                ? isStale ? LowHeadroomAvoidanceState.Stale : LowHeadroomAvoidanceState.WaitingForGeometry
                : LowHeadroomAvoidanceState.Disabled;
            return requiresPlannerRebase
                ? PlannerRebase(planned, unreadySideState, unreadyHeadroomState)
                : Bypass(planned, unreadySideState, unreadyHeadroomState);
        }

        var lookahead = Math.Clamp(
            horizontalSpeed * _lookaheadSeconds,
            _minimumLookahead,
            _maximumLookahead);
        var sideClearanceThreshold = Math.Clamp(
            _sideBaseClearance + (horizontalSpeed * _sideLookaheadSeconds),
            _minimumSideClearance,
            _maximumSideClearance);
        var doorwaySetupLead = Math.Clamp(
            horizontalSpeed * DefaultDoorwaySetupLeadSeconds,
            DefaultMinimumDoorwaySetupLead,
            DefaultMaximumDoorwaySetupLead);
        if (!string.Equals(_mapName, geometry.CurrentMapName, StringComparison.OrdinalIgnoreCase))
        {
            var requiresPlannerRebase = _mapName is not null && _avoidanceActuationSeen;
            ResetTransient();
            _mapName = geometry.CurrentMapName;
            if (requiresPlannerRebase)
            {
                // A ready sample for a different map starts a new collision
                // coordinate space. Do not silently discard the fact that the
                // previous map had already steered the route.
                return PlannerRebase(
                    planned,
                    useSideObstacleAvoidance
                        ? SideObstacleAvoidanceState.Clear
                        : SideObstacleAvoidanceState.Disabled,
                    useLowHeadroomAvoidance
                        ? LowHeadroomAvoidanceState.Clear
                        : LowHeadroomAvoidanceState.Disabled,
                    lookaheadDistance: lookahead,
                    sideClearanceThreshold: sideClearanceThreshold);
            }
        }

        var sideAnalysis = AnalyzeSideThreat(
            planned,
            geometry,
            lookahead,
            sideClearanceThreshold,
            useSideObstacleAvoidance);
        var headAnalysis = AnalyzeHeadroom(
            planned,
            geometry,
            lookahead,
            sideClearanceThreshold,
            doorwaySetupLead,
            useLowHeadroomAvoidance);

        UpdateHeadroomLatch(headAnalysis, geometry, lookahead, geometry.IsNewSample);

        if (physicalOverride)
        {
            // Raw mouse của user luôn sở hữu A/D + mouse. Chỉ chặn Space khi
            // geometry không xác nhận được bất kỳ corridor cao nào; một lane
            // an toàn không được phép làm gián đoạn nhịp jump của user.
            // Do not discard an in-flight geometry route for a single raw
            // packet below the steering dead-zone. A real directional takeover
            // explicitly resets this controller after the engine rebases.
            var suppressDuringPhysical = useLowHeadroomAvoidance &&
                                         (headAnalysis.MustHoldJump || _doorwaySetupExhausted);
            return new MapObstacleAvoidanceDecision
            {
                AdjustedStep = planned,
                SideState = useSideObstacleAvoidance
                    ? SideObstacleAvoidanceState.Clear
                    : SideObstacleAvoidanceState.Disabled,
                LowHeadroomState = useLowHeadroomAvoidance
                    ? suppressDuringPhysical
                        ? LowHeadroomAvoidanceState.HoldingJump
                        : LowHeadroomAvoidanceState.Clear
                    : LowHeadroomAvoidanceState.Disabled,
                SuppressJump = suppressDuringPhysical,
                IsPhysicalOverride = true,
                LookaheadDistance = lookahead,
                SideClearanceThreshold = sideClearanceThreshold,
            };
        }

        UpdateSideLatch(sideAnalysis, geometry, lookahead, sideClearanceThreshold);

        var doorwayDirection = UpdateDoorwayManeuver(
            headAnalysis,
            geometry,
            DirectionFor(planned.Movement),
            lookahead,
            sideClearanceThreshold,
            useLowHeadroomAvoidance,
            geometry.IsNewSample);
        var doorwayOwnsDirection = _doorwayPhase != DoorwayManeuverPhase.None;
        AvoidanceDirection outputDirection;
        if (doorwayOwnsDirection)
        {
            outputDirection = doorwayDirection;
            if (outputDirection != AvoidanceDirection.None)
            {
                LatchDirectionImmediately(outputDirection);
            }
        }
        else
        {
            var requestedDirection = ResolveRequestedDirection(
                sideAnalysis,
                headAnalysis,
                geometry,
                lookahead,
                sideClearanceThreshold);
            outputDirection = UpdateDirectionLatch(
                requestedDirection,
                geometry,
                lookahead,
                sideClearanceThreshold,
                geometry.IsNewSample);
        }

        var sideState = ResolveSideState(useSideObstacleAvoidance, sideAnalysis, outputDirection);
        var lowState = ResolveHeadroomState(useLowHeadroomAvoidance, headAnalysis, outputDirection);
        var suppressJump = useLowHeadroomAvoidance &&
                           (headAnalysis.MustHoldJump || _doorwaySetupExhausted);
        var ownsMotionThisTick = _sideAvoidanceActive || _sideBlocked ||
                                 doorwayOwnsDirection ||
                                 outputDirection != AvoidanceDirection.None;

        if (!ownsMotionThisTick && _avoidanceActuationSeen)
        {
            _avoidanceActuationSeen = false;
            return PlannerRebase(
                planned,
                sideState,
                lowState,
                suppressJump,
                lookahead,
                sideClearanceThreshold);
        }

        if (_sideBlocked)
        {
            _avoidanceActuationSeen = true;
            var neutral = Neutralize(planned);
            return new MapObstacleAvoidanceDecision
            {
                AdjustedStep = neutral,
                SideState = SideObstacleAvoidanceState.Blocked,
                LowHeadroomState = lowState,
                SuppressJump = suppressJump,
                ShouldFreezePlanner = true,
                WasAdjusted = neutral != planned,
                LookaheadDistance = lookahead,
                SideClearanceThreshold = sideClearanceThreshold,
            };
        }

        if (doorwayOwnsDirection && outputDirection == AvoidanceDirection.None)
        {
            _avoidanceActuationSeen = true;
            var neutral = Neutralize(planned);
            return new MapObstacleAvoidanceDecision
            {
                AdjustedStep = neutral,
                SideState = sideState,
                LowHeadroomState = lowState,
                SuppressJump = suppressJump,
                ShouldFreezePlanner = true,
                WasAdjusted = neutral != planned,
                LookaheadDistance = lookahead,
                SideClearanceThreshold = sideClearanceThreshold,
            };
        }

        if (suppressJump && outputDirection == AvoidanceDirection.None)
        {
            // An immediate lintel with no body-safe setup has neither time nor
            // space for an S-turn. Pause the nominal arc together with Space so
            // it cannot keep carrying the player into the header.
            var neutral = Neutralize(planned);
            return new MapObstacleAvoidanceDecision
            {
                AdjustedStep = neutral,
                SideState = sideState,
                LowHeadroomState = lowState,
                SuppressJump = true,
                ShouldFreezePlanner = true,
                WasAdjusted = neutral != planned,
                LookaheadDistance = lookahead,
                SideClearanceThreshold = sideClearanceThreshold,
            };
        }

        if (outputDirection != AvoidanceDirection.None)
        {
            _avoidanceActuationSeen = true;
            var adjusted = Bias(planned, outputDirection);
            return new MapObstacleAvoidanceDecision
            {
                AdjustedStep = adjusted,
                SideState = sideState,
                LowHeadroomState = lowState,
                SuppressJump = suppressJump,
                ShouldFreezePlanner = true,
                WasAdjusted = adjusted != planned,
                LookaheadDistance = lookahead,
                SideClearanceThreshold = sideClearanceThreshold,
            };
        }

        if (_sideAvoidanceActive)
        {
            _avoidanceActuationSeen = true;
            // Neutral trong cửa sổ clear/switch debounce thay vì replay ngay
            // nominal side có thể vừa chạm mép cửa.
            var neutral = Neutralize(planned);
            return new MapObstacleAvoidanceDecision
            {
                AdjustedStep = neutral,
                SideState = sideState,
                LowHeadroomState = lowState,
                SuppressJump = suppressJump,
                ShouldFreezePlanner = true,
                WasAdjusted = neutral != planned,
                LookaheadDistance = lookahead,
                SideClearanceThreshold = sideClearanceThreshold,
            };
        }

        return new MapObstacleAvoidanceDecision
        {
            AdjustedStep = planned,
            SideState = useSideObstacleAvoidance
                ? SideObstacleAvoidanceState.Clear
                : SideObstacleAvoidanceState.Disabled,
            LowHeadroomState = lowState,
            SuppressJump = suppressJump,
            LookaheadDistance = lookahead,
            SideClearanceThreshold = sideClearanceThreshold,
        };
    }

    internal void Reset()
    {
        ResetTransient();
        _mapName = null;
    }

    private SideThreatAnalysis AnalyzeSideThreat(
        in MomentumStrafeStep planned,
        in FilteredMapObstacleObservation geometry,
        double lookahead,
        double sideClearanceThreshold,
        bool enabled)
    {
        if (!enabled)
        {
            return default;
        }

        var plannedDirection = DirectionFor(planned.Movement);
        var forwardThreat = geometry.ForwardClearance < lookahead;
        var leftThreat = geometry.LeftClearance < sideClearanceThreshold ||
                         geometry.ForwardLeftClearance < lookahead;
        var rightThreat = geometry.RightClearance < sideClearanceThreshold ||
                          geometry.ForwardRightClearance < lookahead;
        var plannedThreat = plannedDirection switch
        {
            AvoidanceDirection.Left => leftThreat,
            AvoidanceDirection.Right => rightThreat,
            _ => false,
        };

        if (!forwardThreat && !plannedThreat)
        {
            return new SideThreatAnalysis(IsClear: true);
        }

        var leftSafe = !leftThreat;
        var rightSafe = !rightThreat;
        if (!leftSafe && !rightSafe)
        {
            return new SideThreatAnalysis(IsThreat: true, IsBlocked: true);
        }

        var desired = SelectDirection(
            plannedDirection,
            leftSafe,
            rightSafe,
            Math.Min(geometry.LeftClearance, geometry.ForwardLeftClearance),
            Math.Min(geometry.RightClearance, geometry.ForwardRightClearance));
        return new SideThreatAnalysis(IsThreat: true, DesiredDirection: desired);
    }

    private HeadroomAnalysis AnalyzeHeadroom(
        in MomentumStrafeStep planned,
        in FilteredMapObstacleObservation geometry,
        double lookahead,
        double sideClearanceThreshold,
        double doorwaySetupLead,
        bool enabled)
    {
        if (!enabled)
        {
            return default;
        }

        if (geometry.OverheadClearance >= lookahead)
        {
            return new HeadroomAnalysis(IsClear: true);
        }

        var leftBodySafe = geometry.LeftClearance >= sideClearanceThreshold &&
                           geometry.ForwardLeftClearance >= lookahead;
        var rightBodySafe = geometry.RightClearance >= sideClearanceThreshold &&
                            geometry.ForwardRightClearance >= lookahead;
        var leftSafe = leftBodySafe && geometry.LeftOverheadClearance >= lookahead;
        var rightSafe = rightBodySafe && geometry.RightOverheadClearance >= lookahead;
        var preferred = DirectionFor(planned.Movement);
        var desired = SelectDirection(
            preferred,
            leftSafe,
            rightSafe,
            geometry.LeftClearance,
            geometry.RightClearance);
        var hasSetupLead = geometry.OverheadClearance >= doorwaySetupLead;
        var setupDirection = desired != AvoidanceDirection.None
            ? desired
            : hasSetupLead
                ? SelectDirection(
                preferred,
                leftBodySafe,
                rightBodySafe,
                Math.Min(geometry.LeftClearance, geometry.ForwardLeftClearance),
                Math.Min(geometry.RightClearance, geometry.ForwardRightClearance))
                : AvoidanceDirection.None;
        return new HeadroomAnalysis(
            IsThreat: true,
            DesiredDirection: desired,
            SetupDirection: setupDirection,
            MustHoldJump: setupDirection == AvoidanceDirection.None);
    }

    /// <summary>
    /// Lintel/doorway steering uses one S-shaped maneuver. The outbound half
    /// enters a confirmed raised lane. Only fresh source snapshots may advance
    /// the state to the opposite return half, and that direction is then locked
    /// until the center corridor is stably clear. Duplicate samples therefore
    /// cannot flip A/D and a noisy edge cannot restart the outbound half.
    /// </summary>
    private AvoidanceDirection UpdateDoorwayManeuver(
        in HeadroomAnalysis analysis,
        in FilteredMapObstacleObservation geometry,
        AvoidanceDirection nominalDirection,
        double lookahead,
        double sideClearanceThreshold,
        bool enabled,
        bool isNewSample)
    {
        if (!enabled)
        {
            ResetDoorwayManeuver();
            return AvoidanceDirection.None;
        }

        if (analysis.IsClear)
        {
            _doorwaySetupExhausted = false;
        }

        if (_doorwayPhase == DoorwayManeuverPhase.None)
        {
            var entryDirection = analysis.DesiredDirection != AvoidanceDirection.None
                ? analysis.DesiredDirection
                : analysis.SetupDirection;
            if (!isNewSample || !analysis.IsThreat ||
                entryDirection == AvoidanceDirection.None ||
                (_doorwaySetupExhausted && analysis.DesiredDirection == AvoidanceDirection.None))
            {
                return AvoidanceDirection.None;
            }

            // Keep the original side and world-space doorway frame for the entire
            // S-turn. A body-safe setup lane may begin even before its raised jump
            // arc is clear; it is bounded below and pauses Space if it cannot open.
            _doorwayPhase = DoorwayManeuverPhase.Outbound;
            _doorwayOutboundDirection = entryDirection is
                AvoidanceDirection.Left or AvoidanceDirection.Right
                ? entryDirection
                : nominalDirection;
            _doorwayReturnConfirmationSamples = 0;
            _doorwayReturnClearSamples = 0;
            _doorwayOutboundFreshSamples = 1;
            _doorwayStartedAsSetup = analysis.DesiredDirection == AvoidanceDirection.None;
            _doorwaySetupExhausted = false;
            CaptureDoorwayAnchor(geometry, lookahead);
            return _doorwayOutboundDirection;
        }

        if (analysis.MustHoldJump)
        {
            _doorwayReturnConfirmationSamples = 0;
            _doorwayReturnClearSamples = 0;
            return AvoidanceDirection.None;
        }

        if (analysis.DesiredDirection != AvoidanceDirection.None)
        {
            // The bounded setup has opened a genuinely raised lane.
            _doorwayStartedAsSetup = false;
            _doorwaySetupExhausted = false;
        }

        if (_doorwaySetupExhausted)
        {
            return AvoidanceDirection.None;
        }

        var returnDirection = Opposite(_doorwayOutboundDirection);
        var returnSideClearance = returnDirection == AvoidanceDirection.Left
            ? geometry.LeftClearance
            : geometry.RightClearance;
        var returnForwardClearance = returnDirection == AvoidanceDirection.Left
            ? geometry.ForwardLeftClearance
            : geometry.ForwardRightClearance;
        var centerReturnLaneSafe = geometry.ForwardClearance >= lookahead &&
                                   geometry.OverheadClearance >= lookahead &&
                                   returnForwardClearance >= lookahead &&
                                   returnSideClearance >= sideClearanceThreshold;

        if (_doorwayPhase == DoorwayManeuverPhase.Outbound)
        {
            if (isNewSample)
            {
                _doorwayOutboundFreshSamples++;
                var meaningfulOutbound = HasMeaningfulOutboundDisplacement(
                    geometry,
                    sideClearanceThreshold);
                _doorwayReturnConfirmationSamples = centerReturnLaneSafe && meaningfulOutbound
                    ? _doorwayReturnConfirmationSamples + 1
                    : 0;
            }

            if (_doorwayStartedAsSetup &&
                _doorwayOutboundFreshSamples >= DefaultDoorwayMaximumSetupSamples &&
                _doorwayReturnConfirmationSamples == 0)
            {
                _doorwaySetupExhausted = true;
                _doorwayReturnClearSamples = 0;
                return AvoidanceDirection.None;
            }

            if (_doorwayReturnConfirmationSamples < DefaultDoorwayReturnConfirmationSamples)
            {
                return _doorwayOutboundDirection;
            }

            _doorwayPhase = DoorwayManeuverPhase.Returning;
            _doorwayReturnClearSamples = 0;
            return returnDirection;
        }

        if (isNewSample)
        {
            _doorwayReturnClearSamples = centerReturnLaneSafe &&
                                               HasReturnedToAnchoredEntrance(geometry)
                ? _doorwayReturnClearSamples + 1
                : 0;
        }

        if (_doorwayReturnClearSamples >= _clearSamples)
        {
            ResetDoorwayManeuver();
            ResetDirectionLatch();
            return AvoidanceDirection.None;
        }

        // Never reverse back to Outbound. If a later sample becomes unsafe,
        // MustHoldJump above neutralizes motion; once safe it resumes this same
        // return side instead of oscillating around the frame edge.
        return returnDirection;
    }

    private void CaptureDoorwayAnchor(
        in FilteredMapObstacleObservation geometry,
        double lookahead)
    {
        _doorwayHasAnchor = geometry.HasProbeFrame;
        if (!_doorwayHasAnchor)
        {
            _doorwayRequiredForwardProgress = 0d;
            return;
        }

        _doorwayAnchorOriginX = geometry.SourceOriginX;
        _doorwayAnchorOriginY = geometry.SourceOriginY;
        _doorwayAnchorForwardX = geometry.ProbeForwardX;
        _doorwayAnchorForwardY = geometry.ProbeForwardY;
        _doorwayRequiredForwardProgress = Math.Clamp(
            geometry.OverheadClearance * 0.5d,
            8d,
            Math.Min(24d, lookahead));
    }

    private bool HasMeaningfulOutboundDisplacement(
        in FilteredMapObstacleObservation geometry,
        double sideClearanceThreshold)
    {
        if (!_doorwayHasAnchor || !geometry.HasProbeFrame)
        {
            // Compatibility for estimators that predate the optional world frame.
            return _doorwayOutboundFreshSamples >= DefaultDoorwayMinimumOutboundSamples;
        }

        var deltaX = geometry.SourceOriginX - _doorwayAnchorOriginX;
        var deltaY = geometry.SourceOriginY - _doorwayAnchorOriginY;
        var leftX = -_doorwayAnchorForwardY;
        var leftY = _doorwayAnchorForwardX;
        var lateral = (deltaX * leftX) + (deltaY * leftY);
        var signedOutbound = _doorwayOutboundDirection == AvoidanceDirection.Left
            ? lateral
            : -lateral;
        var required = Math.Clamp(
            sideClearanceThreshold * 0.3d,
            DefaultDoorwayMinimumOutboundDistance,
            18d);
        return _doorwayOutboundFreshSamples >= DefaultDoorwayMinimumOutboundSamples &&
               signedOutbound >= required;
    }

    private bool HasReturnedToAnchoredEntrance(in FilteredMapObstacleObservation geometry)
    {
        if (!_doorwayHasAnchor || !geometry.HasProbeFrame)
        {
            return true;
        }

        var deltaX = geometry.SourceOriginX - _doorwayAnchorOriginX;
        var deltaY = geometry.SourceOriginY - _doorwayAnchorOriginY;
        var forwardProgress = (deltaX * _doorwayAnchorForwardX) +
                              (deltaY * _doorwayAnchorForwardY);
        var leftX = -_doorwayAnchorForwardY;
        var leftY = _doorwayAnchorForwardX;
        var lateral = (deltaX * leftX) + (deltaY * leftY);
        var signedOutbound = _doorwayOutboundDirection == AvoidanceDirection.Left
            ? lateral
            : -lateral;
        return forwardProgress >= _doorwayRequiredForwardProgress &&
               signedOutbound <= DefaultDoorwayReturnLateralTolerance;
    }

    private void UpdateSideLatch(
        in SideThreatAnalysis analysis,
        in FilteredMapObstacleObservation geometry,
        double lookahead,
        double sideClearanceThreshold)
    {
        if (!analysis.IsThreat)
        {
            if (!_sideAvoidanceActive)
            {
                _sideBlocked = false;
                return;
            }

            var exitThreshold = lookahead + _exitClearanceMargin;
            var sideExitThreshold = sideClearanceThreshold + _sideExitClearanceMargin;
            var safelyClear = geometry.ForwardClearance >= exitThreshold &&
                              geometry.ForwardLeftClearance >= exitThreshold &&
                              geometry.ForwardRightClearance >= exitThreshold &&
                              geometry.LeftClearance >= sideExitThreshold &&
                              geometry.RightClearance >= sideExitThreshold;
            if (geometry.IsNewSample && safelyClear)
            {
                _sideClearSamples++;
            }
            else if (geometry.IsNewSample)
            {
                _sideClearSamples = 0;
            }

            if (_sideClearSamples >= _clearSamples)
            {
                _sideAvoidanceActive = false;
                _sideBlocked = false;
                _sideClearSamples = 0;
                ResetDirectionLatch();
            }
            return;
        }

        _sideAvoidanceActive = true;
        _sideBlocked = analysis.IsBlocked;
        _sideClearSamples = 0;
        if (_sideBlocked)
        {
            ResetDirectionLatch();
        }
    }

    private void UpdateHeadroomLatch(
        in HeadroomAnalysis analysis,
        in FilteredMapObstacleObservation geometry,
        double lookahead,
        bool isNewSample)
    {
        if (analysis.IsThreat)
        {
            _headroomAvoidanceActive = true;
            _headClearSamples = 0;
            return;
        }

        if (!_headroomAvoidanceActive)
        {
            return;
        }

        if (isNewSample && analysis.IsClear &&
            geometry.OverheadClearance >= lookahead + _overheadExitMargin)
        {
            _headClearSamples++;
        }
        else if (isNewSample)
        {
            _headClearSamples = 0;
        }

        if (_headClearSamples >= _clearSamples)
        {
            _headroomAvoidanceActive = false;
            _headClearSamples = 0;
        }
    }

    private AvoidanceDirection ResolveRequestedDirection(
        in SideThreatAnalysis side,
        in HeadroomAnalysis head,
        in FilteredMapObstacleObservation geometry,
        double lookahead,
        double sideClearanceThreshold)
    {
        if (_sideBlocked)
        {
            return AvoidanceDirection.None;
        }

        var requested = side.DesiredDirection;
        if (head.IsThreat && head.DesiredDirection != AvoidanceDirection.None)
        {
            if (requested == AvoidanceDirection.None)
            {
                requested = head.DesiredDirection;
            }
            else if (requested != head.DesiredDirection)
            {
                // Chỉ một candidate thỏa cả horizontal lẫn overhead. Nếu
                // hai analysis xung đột, kiểm tra lại candidate kết hợp;
                // không hard-code trái và tạo bias dài hạn.
                var leftCombinedSafe = geometry.LeftClearance >= sideClearanceThreshold &&
                                       geometry.ForwardLeftClearance >= lookahead &&
                                       geometry.LeftOverheadClearance >= lookahead;
                var rightCombinedSafe = geometry.RightClearance >= sideClearanceThreshold &&
                                        geometry.ForwardRightClearance >= lookahead &&
                                        geometry.RightOverheadClearance >= lookahead;
                requested = SelectDirection(
                    _latchedDirection,
                    leftCombinedSafe,
                    rightCombinedSafe,
                    Math.Min(geometry.LeftClearance, geometry.ForwardLeftClearance),
                    Math.Min(geometry.RightClearance, geometry.ForwardRightClearance));
            }
        }

        return requested;
    }

    private AvoidanceDirection UpdateDirectionLatch(
        AvoidanceDirection requested,
        in FilteredMapObstacleObservation geometry,
        double lookahead,
        double sideClearanceThreshold,
        bool isNewSample)
    {
        if (requested == AvoidanceDirection.None)
        {
            _pendingDirection = AvoidanceDirection.None;
            _pendingDirectionSamples = 0;
            return AvoidanceDirection.None;
        }

        if (_latchedDirection == AvoidanceDirection.None)
        {
            _latchedDirection = requested;
            return requested;
        }

        if (_latchedDirection == requested)
        {
            _pendingDirection = AvoidanceDirection.None;
            _pendingDirectionSamples = 0;
            return requested;
        }

        var latchedSideClearance = _latchedDirection == AvoidanceDirection.Left
            ? geometry.LeftClearance
            : geometry.RightClearance;
        var latchedForwardClearance = _latchedDirection == AvoidanceDirection.Left
            ? geometry.ForwardLeftClearance
            : geometry.ForwardRightClearance;
        var requestedSideClearance = requested == AvoidanceDirection.Left
            ? geometry.LeftClearance
            : geometry.RightClearance;
        var requestedForwardClearance = requested == AvoidanceDirection.Left
            ? geometry.ForwardLeftClearance
            : geometry.ForwardRightClearance;
        var latchedClearance = Math.Min(latchedSideClearance, latchedForwardClearance);
        var requestedClearance = Math.Min(requestedSideClearance, requestedForwardClearance);
        var isCritical = latchedSideClearance < sideClearanceThreshold * _criticalClearanceScale ||
                         latchedForwardClearance < lookahead * _criticalClearanceScale;
        if (isCritical && requestedClearance > latchedClearance)
        {
            _latchedDirection = requested;
            _pendingDirection = AvoidanceDirection.None;
            _pendingDirectionSamples = 0;
            return requested;
        }

        if (requestedClearance < latchedClearance + _directionSwitchMargin)
        {
            return _latchedDirection;
        }

        if (isNewSample)
        {
            if (_pendingDirection == requested)
            {
                _pendingDirectionSamples++;
            }
            else
            {
                _pendingDirection = requested;
                _pendingDirectionSamples = 1;
            }
        }

        if (_pendingDirectionSamples < _directionSwitchSamples)
        {
            return AvoidanceDirection.None;
        }

        _latchedDirection = requested;
        _pendingDirection = AvoidanceDirection.None;
        _pendingDirectionSamples = 0;
        return requested;
    }

    private SideObstacleAvoidanceState ResolveSideState(
        bool enabled,
        in SideThreatAnalysis analysis,
        AvoidanceDirection direction)
    {
        if (!enabled)
        {
            return SideObstacleAvoidanceState.Disabled;
        }

        if (_sideBlocked)
        {
            return SideObstacleAvoidanceState.Blocked;
        }

        if (!_sideAvoidanceActive && !analysis.IsThreat)
        {
            return SideObstacleAvoidanceState.Clear;
        }

        var effective = direction != AvoidanceDirection.None ? direction : _latchedDirection;
        return effective switch
        {
            AvoidanceDirection.Left => SideObstacleAvoidanceState.AvoidingLeft,
            AvoidanceDirection.Right => SideObstacleAvoidanceState.AvoidingRight,
            _ => SideObstacleAvoidanceState.Blocked,
        };
    }

    private LowHeadroomAvoidanceState ResolveHeadroomState(
        bool enabled,
        in HeadroomAnalysis analysis,
        AvoidanceDirection direction)
    {
        if (!enabled)
        {
            return LowHeadroomAvoidanceState.Disabled;
        }

        if (!_headroomAvoidanceActive && !analysis.IsThreat &&
            _doorwayPhase == DoorwayManeuverPhase.None)
        {
            return LowHeadroomAvoidanceState.Clear;
        }

        var effective = direction != AvoidanceDirection.None
            ? direction
            : analysis.DesiredDirection;
        return effective switch
        {
            AvoidanceDirection.Left => LowHeadroomAvoidanceState.AvoidingLeft,
            AvoidanceDirection.Right => LowHeadroomAvoidanceState.AvoidingRight,
            _ => LowHeadroomAvoidanceState.HoldingJump,
        };
    }

    private static AvoidanceDirection SelectDirection(
        AvoidanceDirection preferred,
        bool leftSafe,
        bool rightSafe,
        double leftClearance,
        double rightClearance)
    {
        if (leftSafe && !rightSafe)
        {
            return AvoidanceDirection.Left;
        }

        if (rightSafe && !leftSafe)
        {
            return AvoidanceDirection.Right;
        }

        if (!leftSafe && !rightSafe)
        {
            return AvoidanceDirection.None;
        }

        if (preferred is AvoidanceDirection.Left or AvoidanceDirection.Right)
        {
            return preferred;
        }

        const double tieTolerance = 0.000_001d;
        if (Math.Abs(leftClearance - rightClearance) <= tieTolerance)
        {
            // Exact tie không được bịa một handedness cố định.
            return AvoidanceDirection.None;
        }

        return leftClearance > rightClearance
            ? AvoidanceDirection.Left
            : AvoidanceDirection.Right;
    }

    private static MomentumStrafeStep Bias(
        in MomentumStrafeStep planned,
        AvoidanceDirection direction)
    {
        var movement = direction == AvoidanceDirection.Left
            ? MovementKeys.Left
            : MovementKeys.Right;
        var magnitude = Math.Abs(planned.MouseDeltaX);
        var mouseDelta = direction == AvoidanceDirection.Left ? -magnitude : magnitude;
        var offsetBefore = checked(planned.OffsetX - planned.MouseDeltaX);
        return planned with
        {
            Movement = movement,
            MouseDeltaX = mouseDelta,
            Phase = direction == AvoidanceDirection.Left
                ? StraightComboPhase.LeftArc
                : StraightComboPhase.RightArc,
            OffsetX = checked(offsetBefore + mouseDelta),
            CompletesCycle = false,
        };
    }

    private static MomentumStrafeStep Neutralize(in MomentumStrafeStep planned)
    {
        var offsetBefore = checked(planned.OffsetX - planned.MouseDeltaX);
        return planned with
        {
            Movement = MovementKeys.None,
            MouseDeltaX = 0,
            Phase = StraightComboPhase.RouteAligning,
            OffsetX = offsetBefore,
            CompletesCycle = false,
        };
    }

    private static AvoidanceDirection DirectionFor(MovementKeys movement) => movement switch
    {
        MovementKeys.Left => AvoidanceDirection.Left,
        MovementKeys.Right => AvoidanceDirection.Right,
        _ => AvoidanceDirection.None,
    };

    private static MapObstacleAvoidanceDecision Bypass(
        in MomentumStrafeStep planned,
        SideObstacleAvoidanceState sideState,
        LowHeadroomAvoidanceState headroomState) =>
        new()
        {
            AdjustedStep = planned,
            SideState = sideState,
            LowHeadroomState = headroomState,
        };

    /// <summary>
    /// Builds the only legal planner-rebase decision: exactly one neutral,
    /// planner-frozen tick. Every exit edge funnels through this method so a
    /// telemetry failure or map transition cannot accidentally replay the old
    /// nominal step while rebasing.
    /// </summary>
    private static MapObstacleAvoidanceDecision PlannerRebase(
        in MomentumStrafeStep planned,
        SideObstacleAvoidanceState sideState,
        LowHeadroomAvoidanceState headroomState,
        bool suppressJump = false,
        double lookaheadDistance = 0d,
        double sideClearanceThreshold = 0d)
    {
        var neutral = Neutralize(planned);
        return new MapObstacleAvoidanceDecision
        {
            AdjustedStep = neutral,
            SideState = sideState,
            LowHeadroomState = headroomState,
            SuppressJump = suppressJump,
            ShouldFreezePlanner = true,
            WasAdjusted = neutral != planned,
            RequiresPlannerRebase = true,
            LookaheadDistance = lookaheadDistance,
            SideClearanceThreshold = sideClearanceThreshold,
        };
    }

    private void ResetTransient()
    {
        _sideAvoidanceActive = false;
        _sideBlocked = false;
        _headroomAvoidanceActive = false;
        _avoidanceActuationSeen = false;
        _sideClearSamples = 0;
        _headClearSamples = 0;
        ResetDoorwayManeuver();
        ResetDirectionLatch();
    }

    private void ResetDoorwayManeuver()
    {
        _doorwayPhase = DoorwayManeuverPhase.None;
        _doorwayOutboundDirection = AvoidanceDirection.None;
        _doorwayReturnConfirmationSamples = 0;
        _doorwayReturnClearSamples = 0;
        _doorwayOutboundFreshSamples = 0;
        _doorwayStartedAsSetup = false;
        _doorwaySetupExhausted = false;
        _doorwayHasAnchor = false;
        _doorwayAnchorOriginX = 0d;
        _doorwayAnchorOriginY = 0d;
        _doorwayAnchorForwardX = 0d;
        _doorwayAnchorForwardY = 0d;
        _doorwayRequiredForwardProgress = 0d;
    }

    private void LatchDirectionImmediately(AvoidanceDirection direction)
    {
        _latchedDirection = direction;
        _pendingDirection = AvoidanceDirection.None;
        _pendingDirectionSamples = 0;
    }

    private void ResetDirectionLatch()
    {
        _latchedDirection = AvoidanceDirection.None;
        _pendingDirection = AvoidanceDirection.None;
        _pendingDirectionSamples = 0;
    }

    private static void ValidateFinitePositive(double value, string name)
    {
        if (!double.IsFinite(value) || value <= 0d)
        {
            throw new ArgumentOutOfRangeException(name);
        }
    }

    private enum AvoidanceDirection
    {
        None,
        Left,
        Right,
    }

    private enum DoorwayManeuverPhase
    {
        None,
        Outbound,
        Returning,
    }

    private static AvoidanceDirection Opposite(AvoidanceDirection direction) => direction switch
    {
        AvoidanceDirection.Left => AvoidanceDirection.Right,
        AvoidanceDirection.Right => AvoidanceDirection.Left,
        _ => AvoidanceDirection.None,
    };

    private readonly record struct SideThreatAnalysis(
        bool IsClear = false,
        bool IsThreat = false,
        bool IsBlocked = false,
        AvoidanceDirection DesiredDirection = AvoidanceDirection.None);

    private readonly record struct HeadroomAnalysis(
        bool IsClear = false,
        bool IsThreat = false,
        bool MustHoldJump = false,
        AvoidanceDirection DesiredDirection = AvoidanceDirection.None,
        AvoidanceDirection SetupDirection = AvoidanceDirection.None);
}
