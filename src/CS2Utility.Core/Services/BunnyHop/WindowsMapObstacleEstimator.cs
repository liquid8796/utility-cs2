using System.Diagnostics;
using System.Numerics;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services.BunnyHop;

/// <summary>
/// Hybrid read-only observer: map identity comes from an existing console.log, player
/// origin comes from the coherent memory telemetry supplied by the caller, and static
/// collision comes from the installed Source 2 VPK. Geometry loads in the background;
/// Analyze never blocks the input loop on VPK/resource parsing.
/// </summary>
public sealed class WindowsMapObstacleEstimator : IMapObstacleEstimator, IDisposable
{
    private static readonly TimeSpan FailedLoadRetryDelay = TimeSpan.FromSeconds(5);
    private const float PreviousOriginLeadSeconds = 1f / 64f;
    private const float MaximumOriginLeadDistance = 128f;

    private readonly object _gate = new();
    private readonly IRuntimeMapIdentitySource? _identitySource;
    private readonly ISource2MapCollisionLoader? _loader;
    private readonly bool _isSupported;

    private PendingLoad? _pending;
    private RuntimeMapIdentity? _loadedIdentity;
    private IMapCollisionWorld? _loadedWorld;
    private RuntimeMapIdentity? _failedIdentity;
    private long _nextFailedLoadRetryTimestamp;
    private GeometrySnapshotCache? _lastGeometrySnapshot;
    private long _acceptedSessionGeneration;
    private int _disposed;

    public WindowsMapObstacleEstimator()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var installation = new CS2Utility.Core.Services.SteamCs2Locator().Locate();
            if (installation is null)
            {
                return;
            }

            var consoleLog = Path.Combine(installation.GameRoot, "game", "csgo", "console.log");
            _identitySource = new ConsoleLogMapIdentitySource(consoleLog);
            _loader = new Source2MapCollisionLoader(installation.GameRoot, installation.SteamRoot);
            _isSupported = true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _isSupported = false;
        }
    }

    internal WindowsMapObstacleEstimator(
        IRuntimeMapIdentitySource identitySource,
        ISource2MapCollisionLoader loader)
    {
        _identitySource = identitySource ?? throw new ArgumentNullException(nameof(identitySource));
        _loader = loader ?? throw new ArgumentNullException(nameof(loader));
        _isSupported = true;
    }

    public MapObstacleObservation Analyze(GameMovementTelemetry telemetry, long sessionGeneration)
    {
        var timestamp = Stopwatch.GetTimestamp();
        if (Volatile.Read(ref _disposed) != 0)
        {
            return MapObstacleObservation.Unknown(timestamp, _isSupported, "disposed");
        }

        if (!_isSupported || _identitySource is null || _loader is null)
        {
            return MapObstacleObservation.Unknown(timestamp, isSupported: false, "map-observer-unsupported");
        }

        if (sessionGeneration != Volatile.Read(ref _acceptedSessionGeneration))
        {
            return UnknownAndClearGeometryCache(
                timestamp,
                isSupported: true,
                "stale-session-generation");
        }

        if (!_identitySource.TryGetCurrent(out var identity, out var identityDiagnostic))
        {
            return UnknownAndClearGeometryCache(
                timestamp,
                isSupported: true,
                identityDiagnostic);
        }

        var world = ResolveWorld(identity, sessionGeneration, timestamp, out var worldDiagnostic);
        if (world is null)
        {
            return UnknownAndClearGeometryCache(
                timestamp,
                isSupported: true,
                worldDiagnostic,
                identity.MapName);
        }

        if (telemetry.Environment is not { HasOldOrigin: true } environment ||
            !double.IsFinite(environment.OldOriginX) ||
            !double.IsFinite(environment.OldOriginY) ||
            !double.IsFinite(environment.OldOriginZ))
        {
            return UnknownAndClearGeometryCache(
                timestamp,
                isSupported: true,
                "map-origin-unavailable",
                identity.MapName);
        }

        var oldOrigin = new Vector3(
            (float)environment.OldOriginX,
            (float)environment.OldOriginY,
            (float)environment.OldOriginZ);
        var originLead = new Vector3(
            (float)telemetry.VelocityX,
            (float)telemetry.VelocityY,
            (float)telemetry.VelocityZ) * PreviousOriginLeadSeconds;
        var leadLength = originLead.Length();
        if (!float.IsFinite(leadLength))
        {
            return UnknownAndClearGeometryCache(
                timestamp,
                isSupported: true,
                "map-origin-invalid",
                identity.MapName);
        }

        if (leadLength > MaximumOriginLeadDistance)
        {
            originLead *= MaximumOriginLeadDistance / leadLength;
        }

        // m_vOldOrigin is the previous coherent simulation anchor rather than the
        // current position. Advance it by one 64 Hz simulation step so the sweep
        // does not start roughly one tick behind a fast-moving player.
        var origin = oldOrigin + originLead;
        if (!double.IsFinite(telemetry.VelocityX) ||
            !double.IsFinite(telemetry.VelocityY) ||
            !double.IsFinite(telemetry.VelocityZ) ||
            !double.IsFinite(telemetry.ViewYawDegrees))
        {
            return UnknownAndClearGeometryCache(
                timestamp,
                isSupported: true,
                "map-sweep-invalid",
                identity.MapName);
        }

        var sourceSnapshotIdentity = ComputeSnapshotIdentity(telemetry, environment);
        var geometryCacheIdentity = ComputeGeometryCacheIdentity(telemetry, origin);
        int? sourceCommandTick = telemetry.Environment is { HasTickTelemetry: true } tickEnvironment
            ? tickEnvironment.CommandTick
            : null;
        if (TryGetCachedClearances(
                identity,
                world,
                geometryCacheIdentity,
                out var clearances))
        {
            return CreateObservation(
                identity.MapName,
                timestamp,
                clearances,
                sourceCommandTick,
                sourceSnapshotIdentity);
        }

        if (!MapObstacleGeometryAnalyzer.TryAnalyze(world, telemetry, origin, out clearances))
        {
            return UnknownAndClearGeometryCache(
                timestamp,
                isSupported: true,
                "map-sweep-invalid",
                identity.MapName);
        }

        CacheClearances(identity, world, geometryCacheIdentity, clearances, sessionGeneration);
        return CreateObservation(
            identity.MapName,
            timestamp,
            clearances,
            sourceCommandTick,
            sourceSnapshotIdentity);
    }

    public void Reset(long sessionGeneration)
    {
        Volatile.Write(ref _acceptedSessionGeneration, sessionGeneration);
        lock (_gate)
        {
            CancelPending();
            ClearGeometryCache();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        lock (_gate)
        {
            CancelPending();
            _loadedIdentity = null;
            _loadedWorld = null;
            _failedIdentity = null;
            ClearGeometryCache();
        }
    }

    private IMapCollisionWorld? ResolveWorld(
        RuntimeMapIdentity identity,
        long sessionGeneration,
        long timestamp,
        out string diagnosticCode)
    {
        lock (_gate)
        {
            CompletePendingIfReady();
            if (_loadedIdentity is RuntimeMapIdentity loaded &&
                SameIdentity(loaded, identity) &&
                _loadedWorld is not null)
            {
                diagnosticCode = "ok";
                return _loadedWorld;
            }

            if (_pending is not null && !SameIdentity(_pending.Identity, identity))
            {
                CancelPending();
                ClearGeometryCache();
            }

            if (_loadedIdentity is RuntimeMapIdentity wrongMap && !SameIdentity(wrongMap, identity))
            {
                _loadedIdentity = null;
                _loadedWorld = null;
                ClearGeometryCache();
            }

            var failedAndCoolingDown = _failedIdentity is RuntimeMapIdentity failed &&
                                       SameIdentity(failed, identity) &&
                                       timestamp < _nextFailedLoadRetryTimestamp;
            if (_pending is null && !failedAndCoolingDown)
            {
                var cancellation = new CancellationTokenSource();
                var task = Task.Run(
                    () => _loader!.Load(identity, cancellation.Token),
                    cancellation.Token);
                _pending = new PendingLoad(sessionGeneration, identity, task, cancellation);
            }

            if (failedAndCoolingDown)
            {
                ClearGeometryCache();
                diagnosticCode = "map-geometry-unavailable";
                return null;
            }

            diagnosticCode = "map-geometry-loading";
            return null;
        }
    }

    private void CompletePendingIfReady()
    {
        if (_pending is not { Task: { IsCompleted: true } } pending)
        {
            return;
        }

        _pending = null;
        try
        {
            var result = pending.Task.GetAwaiter().GetResult();
            if (pending.Generation == Volatile.Read(ref _acceptedSessionGeneration) && result.Succeeded)
            {
                ClearGeometryCache();
                _loadedIdentity = pending.Identity;
                _loadedWorld = result.World;
                _failedIdentity = null;
                _nextFailedLoadRetryTimestamp = 0;
            }
            else if (pending.Generation == Volatile.Read(ref _acceptedSessionGeneration))
            {
                ClearGeometryCache();
                _failedIdentity = pending.Identity;
                _nextFailedLoadRetryTimestamp = Stopwatch.GetTimestamp() + ToStopwatchTicks(FailedLoadRetryDelay);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (pending.Generation == Volatile.Read(ref _acceptedSessionGeneration))
            {
                ClearGeometryCache();
                _failedIdentity = pending.Identity;
                _nextFailedLoadRetryTimestamp = Stopwatch.GetTimestamp() + ToStopwatchTicks(FailedLoadRetryDelay);
            }
        }
        finally
        {
            pending.Cancellation.Dispose();
        }
    }

    private void CancelPending()
    {
        var pending = _pending;
        _pending = null;
        if (pending is null)
        {
            return;
        }

        try
        {
            pending.Cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _ = pending.Task.ContinueWith(
            static (_, state) => ((CancellationTokenSource)state!).Dispose(),
            pending.Cancellation,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static bool SameIdentity(RuntimeMapIdentity left, RuntimeMapIdentity right) =>
        left.MapName.Equals(right.MapName, StringComparison.OrdinalIgnoreCase) &&
        left.AddonIds.SequenceEqual(right.AddonIds);

    private static long ToStopwatchTicks(TimeSpan duration) => checked((long)Math.Ceiling(
        duration.TotalSeconds * Stopwatch.Frequency));

    private bool TryGetCachedClearances(
        RuntimeMapIdentity identity,
        IMapCollisionWorld world,
        ulong geometryCacheIdentity,
        out MapObstacleClearances clearances)
    {
        lock (_gate)
        {
            if (_lastGeometrySnapshot is { } cached &&
                SameIdentity(cached.Identity, identity) &&
                ReferenceEquals(cached.World, world) &&
                cached.GeometryCacheIdentity == geometryCacheIdentity)
            {
                clearances = cached.Clearances;
                return true;
            }
        }

        clearances = default;
        return false;
    }

    private void CacheClearances(
        RuntimeMapIdentity identity,
        IMapCollisionWorld world,
        ulong geometryCacheIdentity,
        in MapObstacleClearances clearances,
        long sessionGeneration)
    {
        lock (_gate)
        {
            // A map transition can race the sweep because Rubikon work deliberately
            // runs outside the loader lock. Do not let that old world seed the cache.
            if (sessionGeneration != Volatile.Read(ref _acceptedSessionGeneration) ||
                _loadedIdentity is not RuntimeMapIdentity loadedIdentity ||
                !SameIdentity(loadedIdentity, identity) ||
                !ReferenceEquals(_loadedWorld, world))
            {
                ClearGeometryCache();
                return;
            }

            _lastGeometrySnapshot = new GeometrySnapshotCache(
                identity,
                world,
                geometryCacheIdentity,
                clearances);
        }
    }

    private MapObstacleObservation UnknownAndClearGeometryCache(
        long timestamp,
        bool isSupported,
        string diagnosticCode,
        string? currentMapName = null)
    {
        lock (_gate)
        {
            ClearGeometryCache();
        }

        return MapObstacleObservation.Unknown(
            timestamp,
            isSupported,
            diagnosticCode,
            currentMapName);
    }

    private static MapObstacleObservation CreateObservation(
        string mapName,
        long timestamp,
        in MapObstacleClearances clearances,
        int? sourceCommandTick,
        ulong sourceSnapshotIdentity) =>
        new(
            mapName,
            isSupported: true,
            isValid: true,
            "ok",
            timestamp,
            clearances.Left,
            clearances.Right,
            clearances.Forward,
            clearances.Overhead,
            clearances.LeftOverhead,
            clearances.RightOverhead,
            sourceCommandTick,
            // Command tick alone is too coarse: view/raw origin can legitimately
            // change inside the same tick. Always include the exact source-snapshot
            // hash so the filter can refresh without double-counting debounce samples.
            sourceSnapshotIdentity,
            clearances.ForwardLeft,
            clearances.ForwardRight,
            clearances.SourceOriginX,
            clearances.SourceOriginY,
            clearances.ProbeForwardX,
            clearances.ProbeForwardY);

    private void ClearGeometryCache() => _lastGeometrySnapshot = null;

    private static ulong ComputeSnapshotIdentity(
        in GameMovementTelemetry telemetry,
        in GameMovementEnvironmentTelemetry environment)
    {
        const ulong offsetBasis = 14_695_981_039_346_656_037UL;
        var hash = offsetBasis;
        AddDouble(ref hash, environment.OldOriginX);
        AddDouble(ref hash, environment.OldOriginY);
        AddDouble(ref hash, environment.OldOriginZ);
        AddDouble(ref hash, telemetry.VelocityX);
        AddDouble(ref hash, telemetry.VelocityY);
        AddDouble(ref hash, telemetry.VelocityZ);
        AddDouble(ref hash, telemetry.ViewYawDegrees);
        AddHashValue(ref hash, telemetry.IsOnGround switch
        {
            true => 1UL,
            false => 2UL,
            null => 0UL,
        });
        return hash;
    }

    private static ulong ComputeGeometryCacheIdentity(
        in GameMovementTelemetry telemetry,
        in Vector3 origin)
    {
        const ulong offsetBasis = 14_695_981_039_346_656_037UL;
        var hash = offsetBasis;
        AddSingle(ref hash, origin.X);
        AddSingle(ref hash, origin.Y);
        AddSingle(ref hash, origin.Z);
        AddDouble(ref hash, telemetry.VelocityX);
        AddDouble(ref hash, telemetry.VelocityY);
        AddDouble(ref hash, telemetry.VelocityZ);

        // Above the analyzer's direction threshold, velocity owns the forward
        // probe axis. Synthetic mouse yaw can change every 4 ms without changing
        // a single Rubikon sweep, so keep it in SourceSnapshotIdentity for filter
        // coherence but deliberately exclude it from the geometry-cache key.
        var horizontalSpeed = new Vector2(
            checked((float)telemetry.VelocityX),
            checked((float)telemetry.VelocityY)).Length();
        if (horizontalSpeed < MapObstacleGeometryAnalyzer.MinimumDirectionSpeed)
        {
            AddDouble(ref hash, telemetry.ViewYawDegrees);
        }

        AddHashValue(ref hash, telemetry.IsOnGround switch
        {
            true => 1UL,
            false => 2UL,
            null => 0UL,
        });
        return hash;
    }

    private static void AddSingle(ref ulong hash, float value) =>
        AddHashValue(
            ref hash,
            value == 0f
                ? 0UL
                : unchecked((uint)BitConverter.SingleToInt32Bits(value)));

    private static void AddDouble(ref ulong hash, double value) =>
        AddHashValue(
            ref hash,
            value == 0d
                ? 0UL
                : unchecked((ulong)BitConverter.DoubleToInt64Bits(value)));

    private static void AddHashValue(ref ulong hash, ulong value)
    {
        const ulong prime = 1_099_511_628_211UL;
        for (var byteIndex = 0; byteIndex < sizeof(ulong); byteIndex++)
        {
            hash ^= (byte)(value >> (byteIndex * 8));
            hash *= prime;
        }
    }

    private sealed record PendingLoad(
        long Generation,
        RuntimeMapIdentity Identity,
        Task<MapCollisionLoadResult> Task,
        CancellationTokenSource Cancellation);

    private sealed record GeometrySnapshotCache(
        RuntimeMapIdentity Identity,
        IMapCollisionWorld World,
        ulong GeometryCacheIdentity,
        MapObstacleClearances Clearances);
}
