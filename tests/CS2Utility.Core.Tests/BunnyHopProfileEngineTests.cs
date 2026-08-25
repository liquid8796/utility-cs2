using System.Collections.Concurrent;
using System.Diagnostics;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;
using CS2Utility.Core.Services.BunnyHop;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class BunnyHopProfileEngineTests
{
    [Fact]
    public void Profile_MaterializesAutomaticStraightLineAndValidatesAllRuntimeFields()
    {
        var profile = Profile(BunnyHopActivationKey.V) with
        {
            StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
            StraightComboSensitivity = 1.25d,
            UseVisualLandingEstimate = true,
            UseSideObstacleAvoidance = true,
        };

        var options = profile.MaterializeOptions(
            TimeSpan.FromMilliseconds(2),
            TimeSpan.FromMilliseconds(100),
            requireCs2Foreground: true);

        Assert.Equal(BunnyHopStrafeMode.AutomaticStraightLine, options.StrafeMode);
        Assert.Equal(BunnyHopActivationKey.V, options.ActivationKey);
        Assert.Equal(StraightComboControlMode.MemoryFeedback, options.StraightComboControlMode);
        Assert.Equal(1.25d, options.StraightComboSensitivity);
        Assert.True(options.UseSideObstacleAvoidance);
        Assert.True(options.ReadMemoryTelemetryContinuously);

        var invalid = profile with { StraightComboMaximumMouseStep = 0 };
        Assert.Throws<ArgumentOutOfRangeException>(invalid.Validate);
    }

    [Fact]
    public void SessionValidation_RejectsDuplicateIdsAndActivationKeys()
    {
        var id = Guid.NewGuid();
        var first = Profile(BunnyHopActivationKey.Mouse4) with { Id = id };
        var duplicateId = Profile(BunnyHopActivationKey.Mouse5) with { Id = id };
        var duplicateKey = Profile(BunnyHopActivationKey.Mouse4);

        Assert.Throws<ArgumentException>(() => Session(first, duplicateId).ValidateAndSnapshot());
        Assert.Throws<ArgumentException>(() => Session(first, duplicateKey).ValidateAndSnapshot());
    }

    [Fact]
    public void ProfileValidation_RejectsEmptyIdUntrimmedNameAndUnknownKey()
    {
        Assert.Throws<ArgumentException>(() =>
            (Profile(BunnyHopActivationKey.C) with { Id = Guid.Empty }).Validate());
        Assert.Throws<ArgumentException>(() =>
            (Profile(BunnyHopActivationKey.C) with { Name = " profile " }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            (Profile(BunnyHopActivationKey.C) with
            {
                ActivationKey = (BunnyHopActivationKey)0x7FFF,
            }).Validate());
    }

    [Fact]
    public async Task RunAsync_NoHeldProfileNeverStartsLeafAndOuterStoppedAppearsOnce()
    {
        var input = new KeyedInputState { Cs2Foreground = true };
        var leaf = new RecordingLeafEngine();
        var progress = new UpdateRecorder();
        var engine = new BunnyHopProfileEngine(leaf, input);
        using var cancellation = new CancellationTokenSource();

        var session = engine.RunAsync(
            Session(Profile(BunnyHopActivationKey.Mouse4), Profile(BunnyHopActivationKey.Mouse5)),
            progress,
            cancellation.Token);
        await progress.WaitForAsync(static update => update.Phase == BunnyHopPhase.Ready);
        await Task.Delay(30);

        Assert.Empty(leaf.StartedKeys);
        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        Assert.Single(progress.Snapshot(), static update => update.Phase == BunnyHopPhase.Stopped);
    }

    [Fact]
    public async Task RunAsync_LatestPressSwitchesSequentiallyAndReleaseFallsBackAfterCleanup()
    {
        var input = new KeyedInputState { Cs2Foreground = true };
        var leaf = new RecordingLeafEngine();
        var progress = new UpdateRecorder();
        var engine = new BunnyHopProfileEngine(leaf, input);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var mouse4 = Profile(BunnyHopActivationKey.Mouse4) with { Name = "Legacy" };
        var mouse5 = Profile(BunnyHopActivationKey.Mouse5) with
        {
            Name = "Memory",
            StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
        };

        var session = engine.RunAsync(Session(mouse4, mouse5), progress, cancellation.Token);
        input.SetDown(BunnyHopActivationKey.Mouse4, true);
        await leaf.WaitForStartCountAsync(1);

        input.SetDown(BunnyHopActivationKey.Mouse5, true);
        await leaf.WaitForStartCountAsync(2);

        input.SetDown(BunnyHopActivationKey.Mouse5, false);
        await leaf.WaitForStartCountAsync(3);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        Assert.Equal(
            new[]
            {
                "start:Mouse4", "cleanup:Mouse4",
                "start:Mouse5", "cleanup:Mouse5",
                "start:Mouse4", "cleanup:Mouse4",
            },
            leaf.Events.ToArray());
        Assert.Equal(1, leaf.MaximumConcurrentSessions);

        var stopped = Assert.Single(
            progress.Snapshot(),
            static update => update.Phase == BunnyHopPhase.Stopped);
        Assert.Equal(9, stopped.JumpCount);
        Assert.Equal(6, stopped.AdaptiveJumpCount);
    }

    [Fact]
    public async Task RunAsync_FocusLossLatchesHeldKeyUntilForegroundReleaseAndRepress()
    {
        var input = new KeyedInputState { Cs2Foreground = true };
        var leaf = new RecordingLeafEngine();
        var progress = new UpdateRecorder();
        var engine = new BunnyHopProfileEngine(leaf, input);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(
            Session(Profile(BunnyHopActivationKey.Mouse4)),
            progress,
            cancellation.Token);
        input.SetDown(BunnyHopActivationKey.Mouse4, true);
        await leaf.WaitForStartCountAsync(1);

        input.Cs2Foreground = false;
        await leaf.WaitForCleanupCountAsync(1);
        input.Cs2Foreground = true;
        await Task.Delay(30);
        Assert.Single(leaf.StartedKeys);
        await progress.WaitForAsync(static update =>
            update.Phase == BunnyHopPhase.Paused && update.RequiresStraightComboRearm);

        var beforeRelease = progress.Snapshot().Length;
        input.SetDown(BunnyHopActivationKey.Mouse4, false);
        await progress.WaitForAfterAsync(beforeRelease, static update =>
            update.Phase == BunnyHopPhase.Ready && !update.RequiresStraightComboRearm);
        input.SetDown(BunnyHopActivationKey.Mouse4, true);
        await leaf.WaitForStartCountAsync(2);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task RunAsync_StampsActiveMetadataKeepsMetricsAndClearsControllerBeforeLegacyLeafStarts()
    {
        var input = new KeyedInputState { Cs2Foreground = true };
        var leaf = new RecordingLeafEngine();
        var progress = new UpdateRecorder();
        var engine = new BunnyHopProfileEngine(leaf, input);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var memory = Profile(BunnyHopActivationKey.Mouse4) with
        {
            Name = "Memory",
            StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
        };
        var legacy = Profile(BunnyHopActivationKey.Mouse5) with { Name = "Legacy" };

        var session = engine.RunAsync(Session(memory, legacy), progress, cancellation.Token);
        input.SetDown(BunnyHopActivationKey.Mouse4, true);
        await progress.WaitForAsync(update =>
            update.ActiveProfileId == memory.Id && update.IsMemoryTelemetryValid);

        input.SetDown(BunnyHopActivationKey.Mouse5, true);
        await leaf.WaitForStartCountAsync(2);

        var legacyTransition = Assert.Single(
            progress.Snapshot(),
            update => update.ActiveProfileId == legacy.Id &&
                      update.ProfileSwitchSequence == 2 &&
                      update.StraightComboPhase == StraightComboPhase.Arming);
        Assert.Equal("Legacy", legacyTransition.ActiveProfileName);
        Assert.Equal(BunnyHopActivationKey.Mouse5, legacyTransition.ActiveProfileActivationKey);
        Assert.Equal(2, legacyTransition.ConfiguredProfileCount);
        Assert.True(legacyTransition.IsMemoryTelemetryValid);
        Assert.True(legacyTransition.IsMemoryTelemetryMonitorActive);
        Assert.False(legacyTransition.IsMemoryFeedbackActive);
        Assert.Equal(321d, legacyTransition.MemoryHorizontalSpeed);
        Assert.Equal(MemoryFeedbackState.Disabled, legacyTransition.MemoryFeedbackState);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task RunAsync_NoHeldProfileContinuouslyPublishesRawMemoryWithoutStartingLeaf()
    {
        var input = new KeyedInputState { Cs2Foreground = true };
        var leaf = new RecordingLeafEngine();
        var estimator = new RecordingTelemetryEstimator();
        var progress = new UpdateRecorder();
        var engine = new BunnyHopProfileEngine(leaf, input, estimator);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(
            Session(Profile(BunnyHopActivationKey.Mouse4)),
            progress,
            cancellation.Token);
        await WaitUntilAsync(() => estimator.AnalyzeCount >= 2);
        var update = await progress.WaitForValueAsync(static candidate =>
            candidate.Phase == BunnyHopPhase.Ready &&
            candidate.IsMemoryTelemetryMonitorActive &&
            candidate.IsMemoryTelemetryValid &&
            candidate.MemoryCommandTick == 1234);

        Assert.Empty(leaf.StartedKeys);
        Assert.Equal(260d, update.MemoryHorizontalSpeed, 6);
        Assert.Equal(240d, update.MemoryVelocityX);
        Assert.Equal(100d, update.MemoryVelocityY);
        Assert.Equal(-18d, update.MemoryVerticalVelocity);
        Assert.Equal(15d, update.MemoryViewYawDegrees);
        Assert.Equal(12.5d, update.MemoryStamina);
        Assert.Equal(0.8d, update.MemorySurfaceFriction);
        Assert.Equal(1d, update.MemoryTelemetryConfidence);
        Assert.Equal(1d, update.MemoryTickConfidence);
        Assert.True(update.IsMemoryTickSynchronized);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        Assert.True(estimator.ResetCount >= 2);
        Assert.Equal(1, estimator.MaximumConcurrentAnalyze);
    }

    [Fact]
    public async Task RunAsync_ActiveLegacyProfileStillReadsAndReportsMemoryMetrics()
    {
        var input = new KeyedInputState { Cs2Foreground = true };
        var estimator = new RecordingTelemetryEstimator();
        var jump = new RecordingJumpSender();
        var movement = new RecordingStraightComboSender();
        using var mouse = new HealthyMouseDeltaSource();
        var leaf = new BunnyHopEngine(input, jump, movement, mouse, estimator);
        var progress = new UpdateRecorder();
        var engine = new BunnyHopProfileEngine(leaf, input, estimator);
        var profile = Profile(BunnyHopActivationKey.Mouse4) with
        {
            StraightComboControlMode = StraightComboControlMode.PredictedTrajectory,
        };
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(Session(profile), progress, cancellation.Token);
        await WaitUntilAsync(() => estimator.AnalyzeCount >= 1);
        var beforeActivationReads = estimator.AnalyzeCount;
        input.SetDown(BunnyHopActivationKey.Mouse4, true);
        await WaitUntilAsync(() => jump.PulseCount >= 2);
        await WaitUntilAsync(() => estimator.AnalyzeCount >= beforeActivationReads + 2);
        var update = await progress.WaitForValueAsync(candidate =>
            candidate.ActiveProfileId == profile.Id &&
            candidate.Phase == BunnyHopPhase.Active &&
            candidate.IsMemoryTelemetryMonitorActive &&
            candidate.IsMemoryTelemetryValid &&
            candidate.MemoryCommandTick == 1234);

        Assert.Equal(StraightComboControlMode.PredictedTrajectory, update.StraightComboControlMode);
        Assert.Equal(260d, update.MemoryHorizontalSpeed, 6);
        Assert.Equal(15d, update.MemoryViewYawDegrees);
        Assert.Equal(1d, update.MemoryTelemetryConfidence);
        Assert.Equal(1d, update.MemoryTickConfidence);
        Assert.True(update.IsMemoryTickSynchronized);
        Assert.Equal(1, estimator.MaximumConcurrentAnalyze);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task RunAsync_WaitsForIdleAnalyzeCleanupBeforeStartingLeaf()
    {
        var input = new KeyedInputState { Cs2Foreground = true };
        var estimator = new RecordingTelemetryEstimator(blockFirstAnalyze: true);
        var jump = new RecordingJumpSender();
        var movement = new RecordingStraightComboSender();
        using var mouse = new HealthyMouseDeltaSource();
        var leaf = new BunnyHopEngine(input, jump, movement, mouse, estimator);
        var engine = new BunnyHopProfileEngine(leaf, input, estimator);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(
            Session(Profile(BunnyHopActivationKey.Mouse4)),
            new UpdateRecorder(),
            cancellation.Token);
        await estimator.FirstAnalyzeStarted;
        input.SetDown(BunnyHopActivationKey.Mouse4, true);
        await Task.Delay(30);
        Assert.Equal(0, jump.PulseCount);

        estimator.ReleaseFirstAnalyze();
        await WaitUntilAsync(() => jump.PulseCount >= 1);
        Assert.Equal(1, estimator.MaximumConcurrentAnalyze);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task RunAsync_HungIdleAnalyzeIsDetachedAndCannotBlockActivationOrShutdown()
    {
        var input = new KeyedInputState { Cs2Foreground = true };
        var estimator = new RecordingTelemetryEstimator(blockFirstAnalyze: true);
        var leaf = new RecordingLeafEngine();
        var engine = new BunnyHopProfileEngine(leaf, input, estimator);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(
            Session(Profile(BunnyHopActivationKey.Mouse4)),
            new UpdateRecorder(),
            cancellation.Token);
        try
        {
            await estimator.FirstAnalyzeStarted;

            var activationWait = Stopwatch.StartNew();
            input.SetDown(BunnyHopActivationKey.Mouse4, true);
            await leaf.WaitForStartCountAsync(1);
            Assert.True(
                activationWait.Elapsed < TimeSpan.FromMilliseconds(750),
                $"Hung idle read delayed activation by {activationWait.Elapsed.TotalMilliseconds:0} ms.");

            var shutdownWait = Stopwatch.StartNew();
            await cancellation.CancelAsync();
            Assert.Equal(BunnyHopOutcome.Stopped, await session);
            Assert.True(
                shutdownWait.Elapsed < TimeSpan.FromMilliseconds(750),
                $"Detached idle read delayed shutdown by {shutdownWait.Elapsed.TotalMilliseconds:0} ms.");
        }
        finally
        {
            estimator.ReleaseFirstAnalyze();
            await cancellation.CancelAsync();
        }
    }

    [Fact]
    public async Task RunAsync_IdleTelemetryExpiresWhileTheNextReadIsHung()
    {
        var input = new KeyedInputState { Cs2Foreground = true };
        var estimator = new RecordingTelemetryEstimator(blockAnalyzeOrdinal: 2);
        var progress = new UpdateRecorder();
        var engine = new BunnyHopProfileEngine(new RecordingLeafEngine(), input, estimator);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(
            Session(Profile(BunnyHopActivationKey.Mouse4)),
            progress,
            cancellation.Token);
        try
        {
            _ = await progress.WaitForValueAsync(static update =>
                update.Phase == BunnyHopPhase.Ready &&
                update.IsMemoryTelemetryValid &&
                update.MemoryCommandTick == 1234);
            await estimator.BlockedAnalyzeStarted;
            var afterValidSample = progress.Snapshot().Length;

            await progress.WaitForAfterAsync(afterValidSample, static update =>
                update.Phase == BunnyHopPhase.Ready &&
                update.IsMemoryTelemetryMonitorActive &&
                !update.IsMemoryTelemetryValid &&
                update.MemoryTelemetryTimestamp == 0 &&
                update.MemoryHorizontalSpeed == 0d);

            await cancellation.CancelAsync();
            Assert.Equal(BunnyHopOutcome.Stopped, await session);
        }
        finally
        {
            estimator.ReleaseBlockedAnalyze();
            await cancellation.CancelAsync();
        }
    }

    [Fact]
    public async Task RunAsync_DetachedOldGenerationCannotRollbackNewIdleTelemetry()
    {
        var input = new KeyedInputState { Cs2Foreground = true };
        var estimator = new GenerationHandoffEstimator();
        var leaf = new RecordingLeafEngine();
        var progress = new UpdateRecorder();
        var engine = new BunnyHopProfileEngine(leaf, input, estimator);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(
            Session(Profile(BunnyHopActivationKey.Mouse4)),
            progress,
            cancellation.Token);
        try
        {
            await estimator.FirstAnalyzeStarted;
            input.SetDown(BunnyHopActivationKey.Mouse4, true);
            await leaf.WaitForStartCountAsync(1);

            input.SetDown(BunnyHopActivationKey.Mouse4, false);
            var newGenerationUpdate = await progress.WaitForValueAsync(static update =>
                update.Phase == BunnyHopPhase.Ready &&
                update.IsMemoryTelemetryValid &&
                update.MemoryHorizontalSpeed == 222d);
            Assert.Equal(222d, newGenerationUpdate.MemoryVelocityX);
            await WaitUntilAsync(() => estimator.AnalyzeGenerations.Count >= 2);
            Assert.NotEqual(
                estimator.AnalyzeGenerations.First(),
                estimator.AnalyzeGenerations.Last());

            var beforeOldCompletion = progress.Snapshot().Length;
            estimator.ReleaseFirstAnalyze();
            await Task.Delay(150);
            Assert.DoesNotContain(
                progress.Snapshot().Skip(beforeOldCompletion),
                static update => update.MemoryHorizontalSpeed == 111d ||
                                 update.MemoryVelocityX == 111d);

            await cancellation.CancelAsync();
            Assert.Equal(BunnyHopOutcome.Stopped, await session);
        }
        finally
        {
            estimator.ReleaseFirstAnalyze();
            await cancellation.CancelAsync();
        }
    }

    [Fact]
    public async Task RunAsync_TransientFocusLossDuringDelayedChildCleanupCannotStartStaleSelection()
    {
        var input = new KeyedInputState { Cs2Foreground = true };
        var leaf = new RecordingLeafEngine { DelayFirstCleanup = true };
        var progress = new UpdateRecorder();
        var engine = new BunnyHopProfileEngine(leaf, input);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var session = engine.RunAsync(
            Session(Profile(BunnyHopActivationKey.Mouse4), Profile(BunnyHopActivationKey.Mouse5)),
            progress,
            cancellation.Token);

        input.SetDown(BunnyHopActivationKey.Mouse4, true);
        await leaf.WaitForStartCountAsync(1);
        input.SetDown(BunnyHopActivationKey.Mouse5, true);
        await leaf.FirstCleanupBlocked;

        // Focus-out rồi quay lại hoàn toàn trong cleanup window vẫn phải được arbiter
        // thấy và latch cả hai phím đang giữ.
        var foregroundReadsBeforeLoss = input.ForegroundReadCount;
        input.Cs2Foreground = false;
        await WaitUntilAsync(() => input.ForegroundReadCount > foregroundReadsBeforeLoss);
        input.Cs2Foreground = true;
        leaf.ReleaseFirstCleanup();
        await leaf.WaitForCleanupCountAsync(1);
        await Task.Delay(30);

        Assert.Single(leaf.StartedKeys);
        await progress.WaitForAsync(static update =>
            update.Phase == BunnyHopPhase.Paused && update.RequiresStraightComboRearm);

        var beforeRelease = progress.Snapshot().Length;
        input.SetDown(BunnyHopActivationKey.Mouse4, false);
        input.SetDown(BunnyHopActivationKey.Mouse5, false);
        await progress.WaitForAfterAsync(beforeRelease, static update =>
            update.Phase == BunnyHopPhase.Ready && !update.RequiresStraightComboRearm);
        input.SetDown(BunnyHopActivationKey.Mouse5, true);
        await leaf.WaitForStartCountAsync(2);
        Assert.Equal(BunnyHopActivationKey.Mouse5, leaf.StartedKeys.Last());

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task RunAsync_ChildFailurePropagatesWithoutOuterStopped()
    {
        var input = new KeyedInputState { Cs2Foreground = true };
        var leaf = new RecordingLeafEngine { FailureKey = BunnyHopActivationKey.X };
        var progress = new UpdateRecorder();
        var engine = new BunnyHopProfileEngine(leaf, input);
        input.SetDown(BunnyHopActivationKey.X, true);

        var outcome = await engine.RunAsync(
            Session(Profile(BunnyHopActivationKey.X)),
            progress,
            CancellationToken.None);

        Assert.Equal(BunnyHopOutcome.Failed, outcome);
        Assert.Contains(progress.Snapshot(), static update => update.Phase == BunnyHopPhase.Failed);
        Assert.DoesNotContain(progress.Snapshot(), static update => update.Phase == BunnyHopPhase.Stopped);
    }

    private static BunnyHopComboProfile Profile(BunnyHopActivationKey key) => new()
    {
        Id = Guid.NewGuid(),
        Name = key.ToString(),
        ActivationKey = key,
    };

    private static BunnyHopProfileSessionOptions Session(params BunnyHopComboProfile[] profiles) => new()
    {
        Profiles = profiles,
        PollInterval = TimeSpan.FromMilliseconds(1),
        ProgressInterval = TimeSpan.FromMilliseconds(50),
        RequireCs2Foreground = true,
    };

    private sealed class KeyedInputState : IBunnyHopInputState
    {
        private readonly ConcurrentDictionary<BunnyHopActivationKey, bool> _down = new();
        private int _foreground;
        private int _foregroundReadCount;

        public bool Cs2Foreground
        {
            get => Volatile.Read(ref _foreground) != 0;
            set => Volatile.Write(ref _foreground, value ? 1 : 0);
        }

        public int ForegroundReadCount => Volatile.Read(ref _foregroundReadCount);

        public void SetDown(BunnyHopActivationKey key, bool value) => _down[key] = value;

        public bool IsActivationKeyDown(BunnyHopActivationKey key) =>
            _down.TryGetValue(key, out var value) && value;

        public bool IsCs2Foreground()
        {
            Interlocked.Increment(ref _foregroundReadCount);
            return Cs2Foreground;
        }

        public bool IsForwardKeyDown() => false;
    }

    private sealed class RecordingLeafEngine : IBunnyHopEngine
    {
        private readonly ConcurrentQueue<string> _events = new();
        private readonly ConcurrentQueue<BunnyHopActivationKey> _startedKeys = new();
        private readonly TaskCompletionSource _firstCleanupBlocked =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseFirstCleanup =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _activeSessions;
        private int _maximumConcurrentSessions;
        private int _cleanupCount;
        private int _startCount;

        public BunnyHopActivationKey? FailureKey { get; init; }

        public bool DelayFirstCleanup { get; init; }

        public Task FirstCleanupBlocked => _firstCleanupBlocked.Task;

        public IReadOnlyCollection<string> Events => _events;

        public IReadOnlyCollection<BunnyHopActivationKey> StartedKeys => _startedKeys;

        public int MaximumConcurrentSessions => Volatile.Read(ref _maximumConcurrentSessions);

        public async Task<BunnyHopOutcome> RunAsync(
            BunnyHopOptions options,
            IProgress<BunnyHopUpdate> progress,
            CancellationToken cancellationToken)
        {
            var active = Interlocked.Increment(ref _activeSessions);
            var startOrdinal = Interlocked.Increment(ref _startCount);
            SetMaximum(ref _maximumConcurrentSessions, active);
            _startedKeys.Enqueue(options.ActivationKey);
            _events.Enqueue($"start:{options.ActivationKey}");

            try
            {
                if (FailureKey == options.ActivationKey)
                {
                    progress.Report(new BunnyHopUpdate
                    {
                        Phase = BunnyHopPhase.Failed,
                        Message = "synthetic child failure",
                    });
                    return BunnyHopOutcome.Failed;
                }

                progress.Report(new BunnyHopUpdate
                {
                    Phase = BunnyHopPhase.Active,
                    JumpCount = 1,
                    AdaptiveJumpCount = 1,
                    IsActivationKeyDown = true,
                    IsCs2Foreground = true,
                    StrafeMode = BunnyHopStrafeMode.AutomaticStraightLine,
                    StraightComboPhase = StraightComboPhase.LeftArc,
                    StraightComboControlMode = options.StraightComboControlMode,
                    IsMemoryTelemetryValid = options.StraightComboControlMode ==
                                             StraightComboControlMode.MemoryFeedback,
                    IsMemoryFeedbackActive = options.StraightComboControlMode ==
                                             StraightComboControlMode.MemoryFeedback,
                    MemoryTelemetryTimestamp = Stopwatch.GetTimestamp(),
                    MemoryFeedbackState = options.StraightComboControlMode ==
                                          StraightComboControlMode.MemoryFeedback
                        ? MemoryFeedbackState.Active
                        : MemoryFeedbackState.Disabled,
                    MemoryHorizontalSpeed = options.StraightComboControlMode ==
                                            StraightComboControlMode.MemoryFeedback
                        ? 321d
                        : 0d,
                });

                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // Leaf contract trả Stopped sau cleanup.
                }

                if (DelayFirstCleanup && startOrdinal == 1)
                {
                    _firstCleanupBlocked.TrySetResult();
                    await _releaseFirstCleanup.Task;
                }

                progress.Report(new BunnyHopUpdate
                {
                    Phase = BunnyHopPhase.Stopped,
                    JumpCount = 3,
                    AdaptiveJumpCount = 2,
                });
                return BunnyHopOutcome.Stopped;
            }
            finally
            {
                _events.Enqueue($"cleanup:{options.ActivationKey}");
                Interlocked.Increment(ref _cleanupCount);
                Interlocked.Decrement(ref _activeSessions);
            }
        }

        public Task WaitForStartCountAsync(int count) =>
            WaitUntilAsync(() => _startedKeys.Count >= count);

        public Task WaitForCleanupCountAsync(int count) =>
            WaitUntilAsync(() => Volatile.Read(ref _cleanupCount) >= count);

        public void ReleaseFirstCleanup() => _releaseFirstCleanup.TrySetResult();

        private static void SetMaximum(ref int target, int value)
        {
            while (true)
            {
                var current = Volatile.Read(ref target);
                if (value <= current || Interlocked.CompareExchange(ref target, value, current) == current)
                {
                    return;
                }
            }
        }
    }

    private sealed class UpdateRecorder : IProgress<BunnyHopUpdate>
    {
        private readonly object _gate = new();
        private readonly List<BunnyHopUpdate> _updates = [];

        public void Report(BunnyHopUpdate value)
        {
            lock (_gate)
            {
                _updates.Add(value);
            }
        }

        public BunnyHopUpdate[] Snapshot()
        {
            lock (_gate)
            {
                return [.. _updates];
            }
        }

        public Task WaitForAsync(Func<BunnyHopUpdate, bool> predicate) =>
            WaitUntilAsync(() => Snapshot().Any(predicate));

        public async Task<BunnyHopUpdate> WaitForValueAsync(Func<BunnyHopUpdate, bool> predicate)
        {
            await WaitForAsync(predicate);
            return Snapshot().Last(predicate);
        }

        public Task WaitForAfterAsync(int startIndex, Func<BunnyHopUpdate, bool> predicate) =>
            WaitUntilAsync(() => Snapshot().Skip(startIndex).Any(predicate));
    }

    private sealed class RecordingTelemetryEstimator : IVisualLandingEstimator
    {
        private readonly int _blockAnalyzeOrdinal;
        private readonly TaskCompletionSource _blockedAnalyzeStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseBlockedAnalyze =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _analyzeCount;
        private int _activeAnalyze;
        private int _maximumConcurrentAnalyze;
        private int _resetCount;

        internal RecordingTelemetryEstimator(
            bool blockFirstAnalyze = false,
            int blockAnalyzeOrdinal = 0)
        {
            _blockAnalyzeOrdinal = blockFirstAnalyze ? 1 : blockAnalyzeOrdinal;
        }

        internal int AnalyzeCount => Volatile.Read(ref _analyzeCount);

        internal int MaximumConcurrentAnalyze => Volatile.Read(ref _maximumConcurrentAnalyze);

        internal int ResetCount => Volatile.Read(ref _resetCount);

        internal Task FirstAnalyzeStarted => _blockedAnalyzeStarted.Task;

        internal Task BlockedAnalyzeStarted => _blockedAnalyzeStarted.Task;

        public VisualLandingObservation Analyze() => Analyze(0);

        public VisualLandingObservation Analyze(long sessionGeneration)
        {
            var active = Interlocked.Increment(ref _activeAnalyze);
            SetMaximum(ref _maximumConcurrentAnalyze, active);
            var ordinal = Interlocked.Increment(ref _analyzeCount);
            try
            {
                if (_blockAnalyzeOrdinal > 0 && ordinal == _blockAnalyzeOrdinal)
                {
                    _blockedAnalyzeStarted.TrySetResult();
                    _releaseBlockedAnalyze.Task.GetAwaiter().GetResult();
                }

                var environment = new GameMovementEnvironmentTelemetry(
                    fallVelocity: 18d,
                    groundNormalX: 0d,
                    groundNormalY: 0d,
                    groundNormalZ: 1d,
                    surfaceFriction: 0.8d,
                    stamina: 12.5d,
                    oldOriginZ: 64d,
                    commandTick: 1234,
                    lastLandedTick: 1200,
                    lastLandedFraction: 0.25d,
                    lastJumpTick: 1201,
                    lastJumpFraction: 0.5d,
                    maxJumpHeightLastJump: 58d,
                    velocityMultiplierAtJumpStart: 1d,
                    wasSurfing: false);
                var movement = new GameMovementTelemetry(
                    velocityX: 240d,
                    velocityY: 100d,
                    velocityZ: -18d,
                    viewYawDegrees: 15d,
                    isOnGround: false,
                    environment);
                return new VisualLandingObservation(
                    VisualLandingState.Unknown,
                    confidence: 0.75d,
                    Stopwatch.GetTimestamp(),
                    isSupported: true,
                    isValid: true,
                    "telemetry-ready",
                    movement);
            }
            finally
            {
                Interlocked.Decrement(ref _activeAnalyze);
            }
        }

        public void Reset() => Interlocked.Increment(ref _resetCount);

        public void Reset(long sessionGeneration) => Interlocked.Increment(ref _resetCount);

        internal void ReleaseFirstAnalyze() => ReleaseBlockedAnalyze();

        internal void ReleaseBlockedAnalyze() => _releaseBlockedAnalyze.TrySetResult();

        private static void SetMaximum(ref int target, int value)
        {
            while (true)
            {
                var current = Volatile.Read(ref target);
                if (value <= current ||
                    Interlocked.CompareExchange(ref target, value, current) == current)
                {
                    return;
                }
            }
        }
    }

    private sealed class GenerationHandoffEstimator : IVisualLandingEstimator
    {
        private readonly ConcurrentQueue<long> _analyzeGenerations = new();
        private readonly TaskCompletionSource _firstAnalyzeStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseFirstAnalyze =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _analyzeCount;

        internal IReadOnlyCollection<long> AnalyzeGenerations => _analyzeGenerations;

        internal Task FirstAnalyzeStarted => _firstAnalyzeStarted.Task;

        public VisualLandingObservation Analyze() => Analyze(0);

        public VisualLandingObservation Analyze(long sessionGeneration)
        {
            _analyzeGenerations.Enqueue(sessionGeneration);
            var ordinal = Interlocked.Increment(ref _analyzeCount);
            if (ordinal == 1)
            {
                _firstAnalyzeStarted.TrySetResult();
                _releaseFirstAnalyze.Task.GetAwaiter().GetResult();
            }

            var velocityX = ordinal == 1 ? 111d : 222d;
            return new VisualLandingObservation(
                VisualLandingState.Unknown,
                confidence: 0.75d,
                Stopwatch.GetTimestamp(),
                isSupported: true,
                isValid: true,
                ordinal == 1 ? "old-generation" : "new-generation",
                new GameMovementTelemetry(velocityX, 0d, viewYawDegrees: 0d));
        }

        public void Reset()
        {
        }

        public void Reset(long sessionGeneration)
        {
        }

        internal void ReleaseFirstAnalyze() => _releaseFirstAnalyze.TrySetResult();
    }

    private sealed class RecordingJumpSender : IJumpInputSender
    {
        private int _pulseCount;

        internal int PulseCount => Volatile.Read(ref _pulseCount);

        public bool TryPulseJump()
        {
            Interlocked.Increment(ref _pulseCount);
            return true;
        }

        public void ReleaseJump()
        {
        }
    }

    private sealed class RecordingStraightComboSender : IStraightComboInputSender
    {
        public bool TrySet(MovementKeys desired) => true;

        public bool TryApplyStep(MovementKeys desired, int horizontalMouseDelta) => true;

        public void ReleaseAll()
        {
        }
    }

    private sealed class HealthyMouseDeltaSource : IMouseDeltaSource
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

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (!condition())
        {
            await Task.Delay(5, timeout.Token);
        }
    }
}
