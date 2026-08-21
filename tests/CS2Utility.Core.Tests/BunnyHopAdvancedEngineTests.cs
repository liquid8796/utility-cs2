using System.Collections.Concurrent;
using System.Diagnostics;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;
using CS2Utility.Core.Services.BunnyHop;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class BunnyHopAdvancedEngineTests
{
    [Fact]
    public async Task AutoStrafe_MapsFreshMouseDirectionAndWaitsForPhysicalWRelease()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
            ForwardKeyDown = true,
        };
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var engine = CreateEngine(input, jump, movement, mouse);
        using var cancellation = new CancellationTokenSource();

        mouse.Add(-20);
        var session = engine.RunAsync(AutoStrafeOptions(), updates, cancellation.Token);
        await WaitUntilAsync(() => jump.PulseCount >= 1);
        Assert.Equal(MovementKeys.None, movement.Current);

        input.ForwardKeyDown = false;
        // Progress được phát sau UpdateAutoStrafe, nên đây là acknowledgement rằng
        // poll W-up đầu tiên đã xóa delta cũ và gỡ forward gate.
        await WaitUntilAsync(() => updates.Items.Any(update =>
            update.Phase == BunnyHopPhase.Active && !update.IsForwardKeyDown));
        mouse.Add(-12);
        await WaitUntilAsync(() => movement.Current == MovementKeys.Left);

        mouse.Add(18);
        await WaitUntilAsync(() => movement.Current == MovementKeys.Right);

        input.ForwardKeyDown = true;
        await WaitUntilAsync(() => movement.Current == MovementKeys.None);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        Assert.True(movement.ReleaseAllCount >= 1);
        Assert.Equal(1, jump.ReleaseCount);
    }

    [Fact]
    public async Task AutoStrafe_DropsDesktopDeltaAndReleasesImmediatelyOnFocusLoss()
    {
        var input = new FakeInputState { Cs2Foreground = true };
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var engine = CreateEngine(input, jump, movement, mouse);
        using var cancellation = new CancellationTokenSource();

        mouse.Add(-50);
        var session = engine.RunAsync(
            AutoStrafeOptions() with { ProgressInterval = TimeSpan.FromSeconds(5) },
            updates,
            cancellation.Token);
        input.ActivationKeyDown = true;
        await WaitUntilAsync(() => jump.PulseCount >= 1);
        await Task.Delay(12);
        Assert.Equal(MovementKeys.None, movement.Current);

        mouse.Add(20);
        await WaitUntilAsync(() => movement.Current == MovementKeys.Right);
        await WaitUntilAsync(() => updates.Items.Any(update => update.MovementKeys == MovementKeys.Right));

        input.ActivationKeyDown = false;
        await WaitUntilAsync(() => movement.Current == MovementKeys.None);
        Assert.Equal(MovementKeys.None, movement.Current);

        mouse.Add(-40);
        var pulseCountBeforeReactivation = jump.PulseCount;
        input.ActivationKeyDown = true;
        await WaitUntilAsync(() => jump.PulseCount > pulseCountBeforeReactivation);
        await Task.Delay(15);
        Assert.Equal(MovementKeys.None, movement.Current);

        mouse.Add(20);
        await WaitUntilAsync(() => movement.Current == MovementKeys.Right);
        input.Cs2Foreground = false;
        await updates.WaitForPhaseAsync(BunnyHopPhase.Paused);
        Assert.Equal(MovementKeys.None, movement.Current);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task AutoStrafe_RawInputStartupFailureIsTerminalAndReleasesEverything()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        using var mouse = new FakeMouseDeltaSource(
            Task.FromException(new InvalidOperationException("raw input unavailable")));
        var updates = new UpdateRecorder();
        var engine = CreateEngine(input, jump, movement, mouse);

        var outcome = await engine.RunAsync(AutoStrafeOptions(), updates, CancellationToken.None);

        Assert.Equal(BunnyHopOutcome.Failed, outcome);
        Assert.Equal(0, jump.PulseCount);
        Assert.Equal(1, jump.ReleaseCount);
        Assert.Equal(1, movement.ReleaseAllCount);
        Assert.Contains(updates.Items, update => update.Phase == BunnyHopPhase.Failed);
    }

    [Fact]
    public async Task AutoStrafe_MovementSendFailureIsTerminalAndReleasesEverything()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var engine = CreateEngine(input, jump, movement, mouse);

        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var session = engine.RunAsync(AutoStrafeOptions(), updates, cancellation.Token);
        await WaitUntilAsync(() => jump.PulseCount >= 1);

        movement.FailTrySet = true;
        mouse.Add(20);

        Assert.Equal(BunnyHopOutcome.Failed, await session);
        Assert.Equal(1, jump.ReleaseCount);
        Assert.Equal(1, movement.ReleaseAllCount);
        Assert.Contains(updates.Items, update => update.Phase == BunnyHopPhase.Failed);
    }

    [Fact]
    public async Task VisualEstimate_CanAdvanceButNeverReplacesBaselinePulses()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var updates = new UpdateRecorder();
        var visual = new FakeVisualLandingEstimator(
            () => new VisualLandingObservation(
                VisualLandingState.ContactLikely,
                confidence: 0.96,
                Stopwatch.GetTimestamp(),
                isSupported: true,
                isValid: true,
                "test-contact"));
        var engine = CreateEngine(
            input,
            jump,
            new RecordingMovementSender(),
            new FakeMouseDeltaSource(),
            visual);
        using var cancellation = new CancellationTokenSource();

        var options = AutoStrafeOptions() with
        {
            AutoStrafeEnabled = false,
            UseVisualLandingEstimate = true,
            JumpInterval = TimeSpan.FromMilliseconds(50),
            ProgressInterval = TimeSpan.FromMilliseconds(50),
        };
        var session = engine.RunAsync(options, updates, cancellation.Token);

        await WaitUntilAsync(() => jump.PulseCount >= 5);
        await WaitUntilAsync(() => updates.Items.Any(update => update.AdaptiveJumpCount >= 1));
        await cancellation.CancelAsync();

        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        Assert.True(jump.PulseCount >= 5);
        Assert.Contains(updates.Items, update => update.VisualLandingState == VisualLandingState.ContactLikely);
        var pulseTimes = jump.PulseTimestamps;
        for (var index = 1; index < pulseTimes.Count; index++)
        {
            var interval = Stopwatch.GetElapsedTime(pulseTimes[index - 1], pulseTimes[index]);
            Assert.True(interval >= TimeSpan.FromMilliseconds(4));
            Assert.True(interval < TimeSpan.FromMilliseconds(80));
        }
    }

    [Fact]
    public async Task VisualEstimate_ExceptionFallsBackWithoutStoppingBaseline()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var visual = new FakeVisualLandingEstimator(() => throw new InvalidOperationException("capture failed"));
        var engine = CreateEngine(
            input,
            jump,
            new RecordingMovementSender(),
            new FakeMouseDeltaSource(),
            visual);
        using var cancellation = new CancellationTokenSource();
        var options = AutoStrafeOptions() with
        {
            AutoStrafeEnabled = false,
            UseVisualLandingEstimate = true,
        };

        var session = engine.RunAsync(options, new UpdateRecorder(), cancellation.Token);
        await WaitUntilAsync(() => jump.PulseCount >= 3);
        await cancellation.CancelAsync();

        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        Assert.True(visual.AnalyzeCount >= 1);
        Assert.Equal(1, jump.ReleaseCount);
    }

    [Theory]
    [InlineData(0.80, 0)]
    [InlineData(0.96, 500)]
    public async Task VisualEstimate_LowConfidenceOrStaleObservationNeverAdjusts(
        double confidence,
        int ageMilliseconds)
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var updates = new UpdateRecorder();
        var visual = new FakeVisualLandingEstimator(
            () => new VisualLandingObservation(
                VisualLandingState.ContactLikely,
                confidence,
                Stopwatch.GetTimestamp() - FrameTicks(ageMilliseconds),
                isSupported: true,
                isValid: true,
                "test-contact"));
        var engine = CreateEngine(
            input,
            jump,
            new RecordingMovementSender(),
            new FakeMouseDeltaSource(),
            visual);
        using var cancellation = new CancellationTokenSource();
        var options = AutoStrafeOptions() with
        {
            AutoStrafeEnabled = false,
            UseVisualLandingEstimate = true,
            JumpInterval = TimeSpan.FromMilliseconds(50),
            ProgressInterval = TimeSpan.FromMilliseconds(50),
        };

        var session = engine.RunAsync(options, updates, cancellation.Token);
        await WaitUntilAsync(() => jump.PulseCount >= 2);
        await cancellation.CancelAsync();

        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        Assert.All(updates.Items, update => Assert.Equal(0, update.AdaptiveJumpCount));
    }

    [Fact]
    public async Task VisualEstimate_HungAnalysisCannotDelayInputReleaseOrShutdownIndefinitely()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        using var visual = new BlockingVisualLandingEstimator();
        var engine = CreateEngine(input, jump, movement, new FakeMouseDeltaSource(), visual);
        using var cancellation = new CancellationTokenSource();
        var options = AutoStrafeOptions() with
        {
            AutoStrafeEnabled = false,
            UseVisualLandingEstimate = true,
        };
        var session = engine.RunAsync(options, new UpdateRecorder(), cancellation.Token);

        await visual.Started.WaitAsync(TimeSpan.FromSeconds(3));
        var shutdownClock = Stopwatch.StartNew();
        await cancellation.CancelAsync();

        try
        {
            Assert.Equal(BunnyHopOutcome.Stopped, await session.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.True(shutdownClock.Elapsed < TimeSpan.FromSeconds(1.5));
            Assert.Equal(1, jump.ReleaseCount);
            Assert.Equal(1, movement.ReleaseAllCount);
        }
        finally
        {
            visual.Release();
            await visual.Completed.WaitAsync(TimeSpan.FromSeconds(2));
        }
    }

    [Fact]
    public async Task RunAsync_RejectsConcurrentSessionWithoutReleasingTheOwnerInputs()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        var engine = CreateEngine(input, jump, movement, new FakeMouseDeltaSource());
        using var firstCancellation = new CancellationTokenSource();

        var first = engine.RunAsync(AutoStrafeOptions(), new UpdateRecorder(), firstCancellation.Token);
        await WaitUntilAsync(() => jump.PulseCount >= 1);

        var secondUpdates = new UpdateRecorder();
        var second = await engine.RunAsync(AutoStrafeOptions(), secondUpdates, CancellationToken.None);

        Assert.Equal(BunnyHopOutcome.Failed, second);
        Assert.Equal(0, jump.ReleaseCount);
        Assert.Equal(0, movement.ReleaseAllCount);
        Assert.Contains(secondUpdates.Items, update => update.Message?.Contains("một phiên đang chạy") == true);

        await firstCancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await first);
        Assert.Equal(1, jump.ReleaseCount);
        Assert.Equal(1, movement.ReleaseAllCount);
    }

    [Fact]
    public async Task AutoStrafe_RejectsStaleDeltaAndReleasesAfterMotionTimeout()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var engine = CreateEngine(input, new RecordingJumpSender(), movement, mouse);
        using var cancellation = new CancellationTokenSource();

        var session = engine.RunAsync(AutoStrafeOptions(), new UpdateRecorder(), cancellation.Token);
        await Task.Delay(15);
        mouse.Add(-20, Stopwatch.GetTimestamp() - FrameTicks(500));
        await Task.Delay(15);
        Assert.Equal(MovementKeys.None, movement.Current);

        mouse.Add(20);
        await WaitUntilAsync(() => movement.Current == MovementKeys.Right);
        await WaitUntilAsync(() => movement.Current == MovementKeys.None);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task AutoStrafe_MessagePumpHealthFailureStopsAndReleases()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var engine = CreateEngine(input, jump, movement, mouse);

        var session = engine.RunAsync(AutoStrafeOptions(), updates, CancellationToken.None);
        await WaitUntilAsync(() => jump.PulseCount >= 1);
        mouse.IsHealthy = false;

        Assert.Equal(BunnyHopOutcome.Failed, await session);
        Assert.Contains(updates.Items, update => update.Message?.Contains("Raw Input đã dừng") == true);
        Assert.Equal(1, jump.ReleaseCount);
        Assert.Equal(1, movement.ReleaseAllCount);
    }

    [Fact]
    public async Task AutoStrafeDisabled_DoesNotObserveFaultedRawInputSource()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        using var mouse = new FakeMouseDeltaSource(
            Task.FromException(new InvalidOperationException("must stay unobserved")))
        {
            IsHealthy = false,
        };
        var engine = CreateEngine(input, jump, new RecordingMovementSender(), mouse);
        using var cancellation = new CancellationTokenSource();
        var options = AutoStrafeOptions() with { AutoStrafeEnabled = false };

        var session = engine.RunAsync(options, new UpdateRecorder(), cancellation.Token);
        await WaitUntilAsync(() => jump.PulseCount >= 2);
        await cancellation.CancelAsync();

        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        await Assert.ThrowsAsync<InvalidOperationException>(() => mouse.Ready);
    }

    [Fact]
    public async Task Options_RejectNonFiniteVisualConfidenceAndReleaseSessionGate()
    {
        var engine = CreateEngine(
            new FakeInputState(),
            new RecordingJumpSender(),
            new RecordingMovementSender(),
            new FakeMouseDeltaSource());
        var invalid = AutoStrafeOptions() with { MinimumVisualConfidence = double.NaN };

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => engine.RunAsync(invalid, new UpdateRecorder(), CancellationToken.None));

        using var cancellation = new CancellationTokenSource();
        var validSession = engine.RunAsync(
            AutoStrafeOptions() with { AutoStrafeEnabled = false },
            new UpdateRecorder(),
            cancellation.Token);
        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await validSession);
    }

    private static BunnyHopEngine CreateEngine(
        IBunnyHopInputState input,
        IJumpInputSender jump,
        IMovementInputSender movement,
        IMouseDeltaSource mouse,
        IVisualLandingEstimator? visual = null) =>
        new(input, jump, movement, mouse, visual ?? new FakeVisualLandingEstimator());

    private static BunnyHopOptions AutoStrafeOptions() => new()
    {
        ActivationKey = BunnyHopActivationKey.Mouse4,
        JumpInterval = TimeSpan.FromMilliseconds(8),
        PollInterval = TimeSpan.FromMilliseconds(1),
        ProgressInterval = TimeSpan.FromMilliseconds(50),
        RequireCs2Foreground = true,
        AutoStrafeEnabled = true,
        StrafeDeadZone = 1,
        StrafeReleaseDelay = TimeSpan.FromMilliseconds(120),
    };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!condition())
        {
            await Task.Delay(5, timeout.Token);
        }
    }

    private static long FrameTicks(int milliseconds) =>
        checked((long)Math.Ceiling(Stopwatch.Frequency * milliseconds / 1000d));

    private sealed class FakeInputState : IBunnyHopInputState
    {
        private int _activationKeyDown;
        private int _cs2Foreground;
        private int _forwardKeyDown;

        public bool ActivationKeyDown
        {
            get => Volatile.Read(ref _activationKeyDown) != 0;
            set => Volatile.Write(ref _activationKeyDown, value ? 1 : 0);
        }

        public bool Cs2Foreground
        {
            get => Volatile.Read(ref _cs2Foreground) != 0;
            set => Volatile.Write(ref _cs2Foreground, value ? 1 : 0);
        }

        public bool ForwardKeyDown
        {
            get => Volatile.Read(ref _forwardKeyDown) != 0;
            set => Volatile.Write(ref _forwardKeyDown, value ? 1 : 0);
        }

        public bool IsActivationKeyDown(BunnyHopActivationKey key) => ActivationKeyDown;

        public bool IsCs2Foreground() => Cs2Foreground;

        public bool IsForwardKeyDown() => ForwardKeyDown;
    }

    private sealed class RecordingJumpSender : IJumpInputSender
    {
        private readonly ConcurrentQueue<long> _pulseTimestamps = new();
        private int _pulseCount;
        private int _releaseCount;

        public int PulseCount => Volatile.Read(ref _pulseCount);

        public int ReleaseCount => Volatile.Read(ref _releaseCount);

        public IReadOnlyList<long> PulseTimestamps => _pulseTimestamps.ToArray();

        public bool TryPulseJump()
        {
            _pulseTimestamps.Enqueue(Stopwatch.GetTimestamp());
            Interlocked.Increment(ref _pulseCount);
            return true;
        }

        public void ReleaseJump() => Interlocked.Increment(ref _releaseCount);
    }

    private sealed class RecordingMovementSender : IMovementInputSender
    {
        private readonly object _gate = new();
        private MovementKeys _current;
        private int _releaseAllCount;

        public MovementKeys Current
        {
            get
            {
                lock (_gate)
                {
                    return _current;
                }
            }
        }

        public int ReleaseAllCount => Volatile.Read(ref _releaseAllCount);

        public bool FailTrySet { get; set; }

        public bool TrySet(MovementKeys desired)
        {
            lock (_gate)
            {
                if (FailTrySet)
                {
                    return false;
                }

                _current = desired;
                return true;
            }
        }

        public void ReleaseAll()
        {
            lock (_gate)
            {
                _current = MovementKeys.None;
            }

            Interlocked.Increment(ref _releaseAllCount);
        }
    }

    private sealed class FakeMouseDeltaSource : IMouseDeltaSource
    {
        private readonly object _gate = new();
        private long _x;
        private long _lastTimestamp;

        public FakeMouseDeltaSource(Task? ready = null)
        {
            Ready = ready ?? Task.CompletedTask;
        }

        public Task Ready { get; }

        public bool IsHealthy { get; set; } = true;

        public void Add(long x, long timestamp = 0)
        {
            lock (_gate)
            {
                _x += x;
                _lastTimestamp = timestamp;
            }
        }

        public MouseDelta Drain()
        {
            lock (_gate)
            {
                var x = _x;
                var timestamp = _lastTimestamp == 0 ? Stopwatch.GetTimestamp() : _lastTimestamp;
                _x = 0;
                _lastTimestamp = 0;
                return x == 0 ? default : new MouseDelta(x, 0, 1, timestamp);
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _x = 0;
                _lastTimestamp = 0;
            }
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeVisualLandingEstimator : IVisualLandingEstimator
    {
        private readonly Func<VisualLandingObservation> _factory;
        private int _analyzeCount;

        public FakeVisualLandingEstimator(Func<VisualLandingObservation>? factory = null)
        {
            _factory = factory ?? (() => VisualLandingObservation.Unknown(
                Stopwatch.GetTimestamp(),
                isSupported: true,
                isValid: true,
                "test-unknown"));
        }

        public int AnalyzeCount => Volatile.Read(ref _analyzeCount);

        public VisualLandingObservation Analyze()
        {
            Interlocked.Increment(ref _analyzeCount);
            return _factory();
        }

        public void Reset()
        {
        }
    }

    private sealed class BlockingVisualLandingEstimator : IVisualLandingEstimator, IDisposable
    {
        private readonly ManualResetEventSlim _release = new(initialState: false);
        private readonly TaskCompletionSource _started =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _completed =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public Task Completed => _completed.Task;

        public VisualLandingObservation Analyze()
        {
            _started.TrySetResult();
            try
            {
                _release.Wait();
                return VisualLandingObservation.Unknown(
                    Stopwatch.GetTimestamp(),
                    isSupported: true,
                    isValid: false,
                    "released-test-analysis");
            }
            finally
            {
                _completed.TrySetResult();
            }
        }

        public void Reset()
        {
        }

        public void Release() => _release.Set();

        public void Dispose()
        {
            _release.Set();
            _release.Dispose();
        }
    }

    private sealed class UpdateRecorder : IProgress<BunnyHopUpdate>
    {
        private readonly ConcurrentQueue<BunnyHopUpdate> _items = new();

        public IReadOnlyCollection<BunnyHopUpdate> Items => _items.ToArray();

        public void Report(BunnyHopUpdate value) => _items.Enqueue(value);

        public Task WaitForPhaseAsync(BunnyHopPhase phase) =>
            WaitUntilAsync(() => _items.Any(update => update.Phase == phase));
    }
}
