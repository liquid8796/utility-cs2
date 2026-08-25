using System.Collections.Concurrent;
using System.Diagnostics;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;
using CS2Utility.Core.Services.BunnyHop;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class MapObstacleAvoidanceEngineIntegrationTests
{
    [Fact]
    public async Task ChildOptionsOff_PreserveLegacyPlannerTraceAndNeverReadMapGeometry()
    {
        var options = StraightComboOptions();
        var map = new MutableMapObstacleEstimator(MapGeometry.LeftWall);

        Assert.False(options.UseSideObstacleAvoidance);
        Assert.False(options.UseLowHeadroomAvoidance);

        var legacyTrace = await CapturePlannerTraceAsync(options, mapEstimator: null);
        var childOptionsOffTrace = await CapturePlannerTraceAsync(options, map);

        Assert.Equal(legacyTrace, childOptionsOffTrace);
        Assert.Equal(0, map.AnalyzeCount);
    }

    [Fact]
    public async Task SideObstacle_OverridesCurrentLeftArcAndPublishesEscapeDirection()
    {
        var input = new AlwaysActiveInputState();
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        var updates = new UpdateRecorder();
        var visual = new MovementVisualLandingEstimator();
        var map = new MutableMapObstacleEstimator(MapGeometry.Clear);
        var engine = new BunnyHopEngine(
            input,
            jump,
            movement,
            new IdleMouseDeltaSource(),
            visual,
            map);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var options = StraightComboOptions() with
        {
            UseVisualLandingEstimate = true,
            UseSideObstacleAvoidance = true,
        };

        var session = engine.RunAsync(options, updates, cancellation.Token);
        await WaitUntilAsync(() =>
            updates.Items.Any(static update =>
                update.SideObstacleAvoidanceState == SideObstacleAvoidanceState.Clear) &&
            movement.ComboSteps.Any(static step => step.Movement == MovementKeys.Left));

        var traceStart = movement.ComboSteps.Count;
        map.Set(MapGeometry.LeftWall);

        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.SideObstacleAvoidanceState == SideObstacleAvoidanceState.AvoidingRight &&
            update.MovementKeys == MovementKeys.Right &&
            update.IsMapGeometrySupported &&
            update.IsMapGeometryValid));

        var avoidanceUpdate = updates.Items.Last(static update =>
            update.SideObstacleAvoidanceState == SideObstacleAvoidanceState.AvoidingRight);
        Assert.Contains(
            movement.ComboSteps.Skip(traceStart),
            static step => step.Movement == MovementKeys.Right && step.DeltaX > 0);
        Assert.InRange(avoidanceUpdate.LeftObstacleClearance, 0d, 5.01d);
        Assert.True(avoidanceUpdate.RightObstacleClearance >= 299d);
        Assert.Equal("de_integration", avoidanceUpdate.CurrentMapName);
        Assert.True(map.LastTelemetry?.Environment is { HasOldOrigin: true } environment &&
                    environment.OldOriginX == 1_024d &&
                    environment.OldOriginY == 512d);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task LowHeadroom_SafeDoorwayKeepsJumpingReversesThenRebasesOnce()
    {
        var input = new AlwaysActiveInputState();
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        var updates = new UpdateRecorder();
        var map = new MutableMapObstacleEstimator(MapGeometry.Clear);
        var engine = new BunnyHopEngine(
            input,
            jump,
            movement,
            new IdleMouseDeltaSource(),
            new MovementVisualLandingEstimator(),
            map);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var options = StraightComboOptions() with
        {
            UseVisualLandingEstimate = true,
            UseLowHeadroomAvoidance = true,
        };

        var session = engine.RunAsync(options, updates, cancellation.Token);
        await WaitUntilAsync(() =>
            jump.PulseCount >= 2 &&
            updates.Items.Any(static update =>
                update.LowHeadroomAvoidanceState == LowHeadroomAvoidanceState.Clear));

        map.Set(MapGeometry.LowDoorwayWithLeftEscape);
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.LowHeadroomAvoidanceState == LowHeadroomAvoidanceState.AvoidingLeft &&
            update.MovementKeys == MovementKeys.Left));

        var pulsesDuringOutbound = jump.PulseCount;
        await Task.Delay(32);
        Assert.True(jump.PulseCount > pulsesDuringOutbound);

        var updateMarker = updates.Items.Count;
        var actuationMarker = movement.Actuations.Count;
        map.Set(MapGeometry.Clear);

        await WaitUntilAsync(() => updates.Items
            .Skip(updateMarker)
            .Any(static update =>
                update.LowHeadroomAvoidanceState == LowHeadroomAvoidanceState.AvoidingRight &&
                update.MovementKeys == MovementKeys.Right));
        var pulsesDuringReturn = jump.PulseCount;
        await Task.Delay(24);
        Assert.True(jump.PulseCount > pulsesDuringReturn);

        await WaitUntilAsync(() => HasNeutralThenCombo(movement.Actuations.Skip(actuationMarker)));
        await WaitUntilAsync(() => updates.Items
            .Skip(updateMarker)
            .Any(static update =>
                update.LowHeadroomAvoidanceState == LowHeadroomAvoidanceState.Clear));

        var resumedActuations = movement.Actuations.Skip(actuationMarker).ToArray();
        var neutralIndex = Array.FindIndex(
            resumedActuations,
            static actuation => !actuation.IsCombo && actuation.Movement == MovementKeys.None);
        var resumedComboIndex = Array.FindIndex(
            resumedActuations,
            neutralIndex + 1,
            static actuation => actuation.IsCombo);

        Assert.True(neutralIndex >= 0);
        Assert.True(resumedComboIndex == neutralIndex + 1);
        Assert.Single(
            resumedActuations.Take(resumedComboIndex),
            static actuation => !actuation.IsCombo && actuation.Movement == MovementKeys.None);
        Assert.Contains(
            updates.Items.Skip(updateMarker),
            static update =>
                update.LowHeadroomAvoidanceState == LowHeadroomAvoidanceState.Clear &&
                update.MovementKeys == MovementKeys.None &&
                update.SyntheticMouseOffsetX == 0);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task LowHeadroom_BlockedDoorStillPausesJumpPulses()
    {
        var jump = new RecordingJumpSender();
        var updates = new UpdateRecorder();
        var map = new MutableMapObstacleEstimator(MapGeometry.Clear);
        var engine = new BunnyHopEngine(
            new AlwaysActiveInputState(),
            jump,
            new RecordingMovementSender(),
            new IdleMouseDeltaSource(),
            new MovementVisualLandingEstimator(),
            map);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var options = StraightComboOptions() with
        {
            UseVisualLandingEstimate = true,
            UseLowHeadroomAvoidance = true,
        };

        var session = engine.RunAsync(options, updates, cancellation.Token);
        await WaitUntilAsync(() => jump.PulseCount >= 2);

        map.Set(MapGeometry.BlockedLowDoorway);
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.LowHeadroomAvoidanceState == LowHeadroomAvoidanceState.HoldingJump));

        var heldPulseCount = jump.PulseCount;
        await Task.Delay(32);
        Assert.Equal(heldPulseCount, jump.PulseCount);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task FirstPhysicalTakeoverTickPreservesLowHeadroomJumpSuppression()
    {
        var jump = new RecordingJumpSender();
        var mouse = new PacketMouseDeltaSource();
        var updates = new UpdateRecorder();
        var map = new MutableMapObstacleEstimator(MapGeometry.NoFeasibleLowDoorway);
        var engine = new BunnyHopEngine(
            new AlwaysActiveInputState(),
            jump,
            new RecordingMovementSender(),
            mouse,
            new MovementVisualLandingEstimator(),
            map);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var options = StraightComboOptions() with
        {
            UseVisualLandingEstimate = true,
            UseLowHeadroomAvoidance = true,
            StraightComboMouseSteeringEnabled = true,
            StrafeDeadZone = 4,
            StrafeReleaseDelay = TimeSpan.FromMilliseconds(40),
        };

        var session = engine.RunAsync(options, updates, cancellation.Token);
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.LowHeadroomAvoidanceState == LowHeadroomAvoidanceState.HoldingJump));
        var heldPulses = jump.PulseCount;
        await Task.Delay(16);
        Assert.Equal(heldPulses, jump.PulseCount);

        mouse.Add(x: 20);
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.PhysicalSteeringRight));

        Assert.Equal(heldPulses, jump.PulseCount);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task FreshSubThresholdHardwarePacket_BypassesGeometryActuationForThatTick()
    {
        var movement = new RecordingMovementSender();
        var mouse = new PacketMouseDeltaSource();
        var updates = new UpdateRecorder();
        var map = new MutableMapObstacleEstimator(MapGeometry.Clear);
        var engine = new BunnyHopEngine(
            new AlwaysActiveInputState(),
            new RecordingJumpSender(),
            movement,
            mouse,
            new MovementVisualLandingEstimator(),
            map);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var options = StraightComboOptions() with
        {
            UseVisualLandingEstimate = true,
            UseSideObstacleAvoidance = true,
            StraightComboMouseSteeringEnabled = true,
            StrafeDeadZone = 8,
            StrafeReleaseDelay = TimeSpan.FromMilliseconds(40),
        };

        var session = engine.RunAsync(options, updates, cancellation.Token);
        await WaitUntilAsync(() =>
            movement.ComboSteps.Any(static step =>
                step.Movement == MovementKeys.Left && step.DeltaX < 0));

        map.Set(MapGeometry.LeftWall);
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.SideObstacleAvoidanceState == SideObstacleAvoidanceState.AvoidingRight));

        var packetDrainedAtTraceIndex = new TaskCompletionSource<int>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        mouse.OnPacketDrained = () =>
            packetDrainedAtTraceIndex.TrySetResult(movement.ComboSteps.Count);
        var packetOverride = new TaskCompletionSource<(
            BunnyHopUpdate Update,
            (MovementKeys Movement, int DeltaX)[] NewSteps)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        updates.OnReport = update =>
        {
            if (update.SideObstacleAvoidanceState == SideObstacleAvoidanceState.Clear)
            {
                var traceStart = packetDrainedAtTraceIndex.Task.GetAwaiter().GetResult();
                packetOverride.TrySetResult((
                    update,
                    movement.ComboSteps.Skip(traceStart).ToArray()));
            }
        };

        mouse.Add(x: 1); // real packet, deliberately below the A/D dead zone
        var overrideSnapshot = await packetOverride.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(SideObstacleAvoidanceState.Clear, overrideSnapshot.Update.SideObstacleAvoidanceState);
        // The input sender may still be holding the last Right step because the raw
        // packet arrived before nextMouseAt. What matters is that this packet cannot
        // emit another geometry-owned Right/+DX step; zero steps or the frozen nominal
        // Left/-DX planner step are both valid for that engine tick.
        Assert.DoesNotContain(
            overrideSnapshot.NewSteps,
            static step => step.Movement == MovementKeys.Right && step.DeltaX > 0);
        Assert.All(
            overrideSnapshot.NewSteps,
            static step =>
            {
                Assert.Equal(MovementKeys.Left, step.Movement);
                Assert.True(step.DeltaX < 0);
            });

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task PendingAdaptivePhysicalHandoff_DoesNotLetGeometryShiftYawBeforeAnchor()
    {
        var movement = new RecordingMovementSender();
        var mouse = new PacketMouseDeltaSource();
        var visual = new MovementVisualLandingEstimator();
        var updates = new UpdateRecorder();
        var map = new MutableMapObstacleEstimator(MapGeometry.Clear);
        var engine = new BunnyHopEngine(
            new AlwaysActiveInputState(),
            new RecordingJumpSender(),
            movement,
            mouse,
            visual,
            map);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var options = StraightComboOptions() with
        {
            UseVisualLandingEstimate = true,
            UseSideObstacleAvoidance = true,
            StraightComboMouseSteeringEnabled = true,
            StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
            StrafeDeadZone = 4,
            StrafeReleaseDelay = TimeSpan.FromMilliseconds(30),
            StraightComboResumeDelay = TimeSpan.FromMilliseconds(2),
        };

        var comboCountAtResume = -1;
        updates.OnReport = update =>
        {
            if (update.StraightComboPhase == StraightComboPhase.ResumingAutomatic)
            {
                Interlocked.CompareExchange(
                    ref comboCountAtResume,
                    movement.ComboSteps.Count,
                    comparand: -1);
            }
        };

        var session = engine.RunAsync(options, updates, cancellation.Token);
        await WaitUntilAsync(() => movement.ComboSteps.Count >= 3);

        // Hold the memory sample behind the final hardware packet. Geometry keeps
        // receiving fresh collision observations, but no valid route anchor exists.
        visual.Freeze();
        await Task.Delay(16);
        mouse.Add(x: 20);
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.PhysicalSteeringRight));
        map.Set(MapGeometry.LeftWall);
        await WaitUntilAsync(() => Volatile.Read(ref comboCountAtResume) >= 0);

        var frozenComboCount = Volatile.Read(ref comboCountAtResume);
        await Task.Delay(60);

        Assert.Equal(frozenComboCount, movement.ComboSteps.Count);
        Assert.DoesNotContain(
            updates.Items,
            static update =>
                update.StraightComboPhase == StraightComboPhase.ResumingAutomatic &&
                update.SideObstacleAvoidanceState == SideObstacleAvoidanceState.AvoidingRight);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    private static async Task<(MovementKeys Movement, int DeltaX)[]> CapturePlannerTraceAsync(
        BunnyHopOptions options,
        IMapObstacleEstimator? mapEstimator)
    {
        const int traceLength = 20;
        var movement = new RecordingMovementSender();
        var engine = mapEstimator is null
            ? new BunnyHopEngine(
                new AlwaysActiveInputState(),
                new RecordingJumpSender(),
                movement,
                new IdleMouseDeltaSource(),
                new MovementVisualLandingEstimator())
            : new BunnyHopEngine(
                new AlwaysActiveInputState(),
                new RecordingJumpSender(),
                movement,
                new IdleMouseDeltaSource(),
                new MovementVisualLandingEstimator(),
                mapEstimator);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(options, new UpdateRecorder(), cancellation.Token);
        await WaitUntilAsync(() => movement.ComboSteps.Count >= traceLength);
        var trace = movement.ComboSteps.Take(traceLength).ToArray();
        await cancellation.CancelAsync();

        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        return trace;
    }

    private static bool HasNeutralThenCombo(IEnumerable<Actuation> actuations)
    {
        var foundNeutral = false;
        foreach (var actuation in actuations)
        {
            if (!foundNeutral)
            {
                foundNeutral = !actuation.IsCombo && actuation.Movement == MovementKeys.None;
                continue;
            }

            if (actuation.IsCombo)
            {
                return true;
            }
        }

        return false;
    }

    private static BunnyHopOptions StraightComboOptions() => new()
    {
        ActivationKey = BunnyHopActivationKey.Mouse4,
        JumpInterval = TimeSpan.FromMilliseconds(8),
        PollInterval = TimeSpan.FromMilliseconds(1),
        ProgressInterval = TimeSpan.FromMilliseconds(50),
        RequireCs2Foreground = true,
        StrafeMode = BunnyHopStrafeMode.AutomaticStraightLine,
        StraightComboSensitivity = 1d,
        StraightComboDirectionHold = TimeSpan.FromMilliseconds(32),
        StraightComboMouseStepInterval = TimeSpan.FromMilliseconds(2),
        StraightComboMaximumMouseStep = 24,
        StraightComboResumeDelay = TimeSpan.FromMilliseconds(4),
    };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!condition())
        {
            await Task.Delay(5, timeout.Token);
        }
    }

    private sealed class AlwaysActiveInputState : IBunnyHopInputState
    {
        public bool IsActivationKeyDown(BunnyHopActivationKey key) => true;

        public bool IsCs2Foreground() => true;

        public bool IsForwardKeyDown() => false;
    }

    private sealed class RecordingJumpSender : IJumpInputSender
    {
        private int _pulseCount;

        public int PulseCount => Volatile.Read(ref _pulseCount);

        public bool TryPulseJump()
        {
            Interlocked.Increment(ref _pulseCount);
            return true;
        }

        public void ReleaseJump()
        {
        }
    }

    private sealed class RecordingMovementSender : IStraightComboInputSender
    {
        private readonly object _gate = new();
        private readonly ConcurrentQueue<(MovementKeys Movement, int DeltaX)> _comboSteps = new();
        private readonly ConcurrentQueue<Actuation> _actuations = new();
        private MovementKeys _current;

        public IReadOnlyCollection<(MovementKeys Movement, int DeltaX)> ComboSteps =>
            _comboSteps.ToArray();

        public IReadOnlyCollection<Actuation> Actuations => _actuations.ToArray();

        public bool TrySet(MovementKeys desired)
        {
            lock (_gate)
            {
                _current = desired;
                _actuations.Enqueue(new Actuation(IsCombo: false, desired, DeltaX: 0));
                return true;
            }
        }

        public bool TryApplyStep(MovementKeys desired, int horizontalMouseDelta)
        {
            if (horizontalMouseDelta == 0 || Math.Abs((long)horizontalMouseDelta) > 64L)
            {
                throw new ArgumentOutOfRangeException(nameof(horizontalMouseDelta));
            }

            lock (_gate)
            {
                _current = desired;
                var step = (desired, horizontalMouseDelta);
                _comboSteps.Enqueue(step);
                _actuations.Enqueue(new Actuation(IsCombo: true, desired, horizontalMouseDelta));
                return true;
            }
        }

        public void ReleaseAll()
        {
            lock (_gate)
            {
                _current = MovementKeys.None;
            }
        }
    }

    private sealed class IdleMouseDeltaSource : IMouseDeltaSource
    {
        public Task Ready => Task.CompletedTask;

        public bool IsHealthy => true;

        public MouseDelta Drain() => default;

        public void Clear()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class PacketMouseDeltaSource : IMouseDeltaSource
    {
        private readonly object _gate = new();
        private long _x;
        private long _sampleCount;
        private long _lastTimestamp;

        public Action? OnPacketDrained { get; set; }

        public Task Ready => Task.CompletedTask;

        public bool IsHealthy => true;

        public void Add(long x)
        {
            lock (_gate)
            {
                _x += x;
                _sampleCount++;
                _lastTimestamp = Stopwatch.GetTimestamp();
            }
        }

        public MouseDelta Drain()
        {
            lock (_gate)
            {
                if (_sampleCount == 0)
                {
                    return default;
                }

                var result = new MouseDelta(
                    _x,
                    0,
                    _sampleCount,
                    _lastTimestamp,
                    LatestSignedX: _x);
                _x = 0;
                _sampleCount = 0;
                _lastTimestamp = 0;
                OnPacketDrained?.Invoke();
                return result;
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _x = 0;
                _sampleCount = 0;
                _lastTimestamp = 0;
            }
        }

        public void Dispose()
        {
        }
    }

    private sealed class MovementVisualLandingEstimator : IVisualLandingEstimator
    {
        private readonly object _gate = new();
        private int _commandTick = 10_000;
        private VisualLandingObservation? _frozenObservation;

        public VisualLandingObservation Analyze()
        {
            lock (_gate)
            {
                return _frozenObservation ?? CreateObservation();
            }
        }

        public void Freeze()
        {
            lock (_gate)
            {
                _frozenObservation ??= CreateObservation();
            }
        }

        private VisualLandingObservation CreateObservation()
        {
            var timestamp = Stopwatch.GetTimestamp();
            var environment = new GameMovementEnvironmentTelemetry(
                fallVelocity: -100d,
                groundNormalX: 0d,
                groundNormalY: 0d,
                groundNormalZ: 1d,
                surfaceFriction: 1d,
                stamina: 0d,
                oldOriginZ: 64d,
                commandTick: Interlocked.Increment(ref _commandTick),
                lastLandedTick: 9_900,
                lastLandedFraction: 0d,
                lastJumpTick: 9_950,
                lastJumpFraction: 0d,
                maxJumpHeightLastJump: 58d,
                velocityMultiplierAtJumpStart: 1d,
                wasSurfing: false,
                oldOriginX: 1_024d,
                oldOriginY: 512d);
            return VisualLandingObservation.Unknown(
                timestamp,
                isSupported: true,
                isValid: true,
                diagnosticCode: "integration-movement",
                movementTelemetry: new GameMovementTelemetry(
                    velocityX: 250d,
                    velocityY: 0d,
                    velocityZ: -100d,
                    viewYawDegrees: 0d,
                    isOnGround: false,
                    environment));
        }

        public void Reset()
        {
        }
    }

    private sealed class MutableMapObstacleEstimator : IMapObstacleEstimator
    {
        private readonly object _gate = new();
        private MapGeometry _geometry;
        private GameMovementTelemetry? _lastTelemetry;
        private long _lastTimestamp;
        private int _analyzeCount;

        public MutableMapObstacleEstimator(MapGeometry geometry)
        {
            _geometry = geometry;
        }

        public int AnalyzeCount => Volatile.Read(ref _analyzeCount);

        public GameMovementTelemetry? LastTelemetry
        {
            get
            {
                lock (_gate)
                {
                    return _lastTelemetry;
                }
            }
        }

        public void Set(MapGeometry geometry)
        {
            lock (_gate)
            {
                _geometry = geometry;
            }
        }

        public MapObstacleObservation Analyze(
            GameMovementTelemetry telemetry,
            long sessionGeneration)
        {
            MapGeometry geometry;
            lock (_gate)
            {
                _lastTelemetry = telemetry;
                geometry = _geometry;
            }

            Interlocked.Increment(ref _analyzeCount);
            var timestamp = NextTimestamp();
            return new MapObstacleObservation(
                currentMapName: "de_integration",
                isSupported: true,
                isValid: true,
                diagnosticCode: "integration-ok",
                timestamp,
                geometry.Left,
                geometry.Right,
                geometry.Forward,
                geometry.Overhead,
                geometry.LeftOverhead,
                geometry.RightOverhead);
        }

        public void Reset(long sessionGeneration)
        {
        }

        private long NextTimestamp()
        {
            while (true)
            {
                var previous = Volatile.Read(ref _lastTimestamp);
                var next = Math.Max(Stopwatch.GetTimestamp(), previous + 1);
                if (Interlocked.CompareExchange(ref _lastTimestamp, next, previous) == previous)
                {
                    return next;
                }
            }
        }
    }

    private readonly record struct Actuation(
        bool IsCombo,
        MovementKeys Movement,
        int DeltaX);

    private readonly record struct MapGeometry(
        double Left,
        double Right,
        double Forward,
        double Overhead,
        double LeftOverhead,
        double RightOverhead)
    {
        internal static MapGeometry Clear => new(300d, 300d, 300d, 300d, 300d, 300d);

        internal static MapGeometry LeftWall => new(5d, 300d, 300d, 300d, 300d, 300d);

        internal static MapGeometry LowDoorwayWithLeftEscape =>
            new(300d, 300d, 300d, 8d, 300d, 8d);

        internal static MapGeometry BlockedLowDoorway =>
            new(300d, 300d, 300d, 8d, 8d, 8d);

        internal static MapGeometry NoFeasibleLowDoorway =>
            new(5d, 5d, 300d, 8d, 8d, 8d);
    }

    private sealed class UpdateRecorder : IProgress<BunnyHopUpdate>
    {
        private readonly ConcurrentQueue<BunnyHopUpdate> _items = new();

        public IReadOnlyCollection<BunnyHopUpdate> Items => _items.ToArray();

        public Action<BunnyHopUpdate>? OnReport { get; set; }

        public void Report(BunnyHopUpdate value)
        {
            _items.Enqueue(value);
            OnReport?.Invoke(value);
        }
    }
}
