using System.Diagnostics;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services.BunnyHop;

/// <summary>
/// Arm nhiều Auto Combo nhưng chỉ cấp quyền cho đúng một leaf engine. Profile có
/// cạnh nhấn gần nhất thắng; leaf cũ luôn hoàn tất cleanup trước khi leaf mới chạy.
/// </summary>
public sealed class BunnyHopProfileEngine : IBunnyHopProfileEngine
{
    private static readonly TimeSpan IdleTelemetrySampleInterval = TimeSpan.FromMilliseconds(16);
    private static readonly TimeSpan MaximumIdleTelemetryAge = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan MaximumIdleReadCleanupWait = TimeSpan.FromMilliseconds(100);

    private readonly IBunnyHopEngine _engine;
    private readonly IBunnyHopInputState _inputState;
    private readonly IVisualLandingEstimator? _visualLandingEstimator;
    private int _sessionActive;

    public BunnyHopProfileEngine(IBunnyHopEngine engine, IBunnyHopInputState inputState)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _inputState = inputState ?? throw new ArgumentNullException(nameof(inputState));
    }

    public BunnyHopProfileEngine(
        IBunnyHopEngine engine,
        IBunnyHopInputState inputState,
        IVisualLandingEstimator visualLandingEstimator)
        : this(engine, inputState)
    {
        _visualLandingEstimator = visualLandingEstimator ??
                                  throw new ArgumentNullException(nameof(visualLandingEstimator));
    }

    public Task<BunnyHopOutcome> RunAsync(
        BunnyHopProfileSessionOptions options,
        IProgress<BunnyHopUpdate> progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(progress);

        if (Interlocked.CompareExchange(ref _sessionActive, 1, 0) != 0)
        {
            progress.Report(new BunnyHopUpdate
            {
                Phase = BunnyHopPhase.Failed,
                ConfiguredProfileCount = options.Profiles?.Count ?? 0,
                Message = "Bunny Hop profiles đã có một phiên đang chạy; hãy dừng phiên đó trước.",
            });
            return Task.FromResult(BunnyHopOutcome.Failed);
        }

        return RunWithLeaseAsync(options, progress, cancellationToken);
    }

    private async Task<BunnyHopOutcome> RunWithLeaseAsync(
        BunnyHopProfileSessionOptions options,
        IProgress<BunnyHopUpdate> progress,
        CancellationToken cancellationToken)
    {
        try
        {
            return await RunOwnedAsync(options, progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _sessionActive, 0);
        }
    }

    private async Task<BunnyHopOutcome> RunOwnedAsync(
        BunnyHopProfileSessionOptions options,
        IProgress<BunnyHopUpdate> progress,
        CancellationToken cancellationToken)
    {
        var profiles = options.ValidateAndSnapshot();
        var arbiter = new BunnyHopProfileArbiter(profiles);
        var idleTelemetryMonitor = new IdleMemoryTelemetryMonitor(
            _visualLandingEstimator,
            IdleTelemetrySampleInterval);
        var clock = Stopwatch.StartNew();
        var nextProgressAt = TimeSpan.Zero;
        var totalJumpCount = 0L;
        var totalAdaptiveJumpCount = 0L;
        var profileSwitchSequence = 0L;
        var hadActiveProfile = false;
        var outcome = BunnyHopOutcome.Stopped;
        int? activeProfileIndex = null;
        ChildSession? child = null;
        BunnyHopPhase? lastIdlePhase = null;
        bool? lastIdleForeground = null;
        bool? lastIdleRearm = null;
        var latestTelemetry = default(MemoryTelemetrySnapshot);

        (bool IsForeground, BunnyHopProfileArbitrationResult Arbitration) Reobserve()
        {
            var foreground = _inputState.IsCs2Foreground();
            return (
                foreground,
                arbiter.Observe(foreground, _inputState.IsActivationKeyDown));
        }

        async Task<(ChildCompletion Completion, bool IsForeground, BunnyHopProfileArbitrationResult Arbitration)>
            CompleteChildWhileObservingAsync(ChildSession activeChild, bool cancel)
        {
            var cleanupTask = CompleteChildAsync(activeChild, cancel);
            var observedDuringCleanup = Reobserve();
            while (!cleanupTask.IsCompleted)
            {
                _ = await Task.WhenAny(
                        cleanupTask,
                        Task.Delay(options.PollInterval))
                    .ConfigureAwait(false);
                // Không start leaf trong cửa sổ này; chỉ ghi nhận mọi cạnh/focus
                // transient để per-key latch không thể bị bypass.
                observedDuringCleanup = Reobserve();
            }

            var completion = await cleanupTask.ConfigureAwait(false);
            observedDuringCleanup = Reobserve();
            return (
                completion,
                observedDuringCleanup.IsForeground,
                observedDuringCleanup.Arbitration);
        }

        async Task<(bool IsForeground, BunnyHopProfileArbitrationResult Arbitration)>
            StopIdleMonitorWhileObservingAsync()
        {
            var cleanupTask = idleTelemetryMonitor.StopAsync();
            var observedDuringCleanup = Reobserve();
            while (!cleanupTask.IsCompleted)
            {
                _ = await Task.WhenAny(
                        cleanupTask,
                        Task.Delay(options.PollInterval))
                    .ConfigureAwait(false);
                observedDuringCleanup = Reobserve();
            }

            await cleanupTask.ConfigureAwait(false);
            return Reobserve();
        }

        idleTelemetryMonitor.Start(clock.Elapsed);

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var observed = Reobserve();
                var isCs2Foreground = observed.IsForeground;
                var arbitration = observed.Arbitration;
                var selectedProfileIndex = arbitration.ProfileIndex;
                var transitionFromLeaf = false;
                var idleTelemetryChanged = false;

                // Arbitration luôn đi trước sampling: một key vừa được nhận không
                // được phép khởi tạo thêm idle Analyze trong cùng poll.
                if (child is null &&
                    selectedProfileIndex is null &&
                    idleTelemetryMonitor.TryTakeCompleted(
                        clock.Elapsed,
                        out var idleObservation))
                {
                    latestTelemetry = MemoryTelemetrySnapshot.FromObservation(idleObservation);
                    idleTelemetryChanged = true;
                }

                if (child is null && selectedProfileIndex is null)
                {
                    idleTelemetryMonitor.TryStart(clock.Elapsed);
                }

                if (child is not null && child.Task.IsCompleted)
                {
                    var observedCompletion = await CompleteChildWhileObservingAsync(
                            child,
                            cancel: false)
                        .ConfigureAwait(false);
                    var completion = observedCompletion.Completion;
                    totalJumpCount += completion.JumpCount;
                    totalAdaptiveJumpCount += completion.AdaptiveJumpCount;
                    if (completion.Telemetry.HasValue)
                    {
                        latestTelemetry = completion.Telemetry;
                    }

                    child = null;
                    activeProfileIndex = null;
                    transitionFromLeaf = true;

                    if (completion.Outcome == BunnyHopOutcome.Failed)
                    {
                        outcome = BunnyHopOutcome.Failed;
                        break;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    // Input/focus có thể đổi trong lúc await cleanup. Quyết định cũ
                    // tuyệt đối không được dùng để start leaf kế tiếp.
                    isCs2Foreground = observedCompletion.IsForeground;
                    arbitration = observedCompletion.Arbitration;
                    selectedProfileIndex = arbitration.ProfileIndex;
                }

                if (child is not null && selectedProfileIndex != activeProfileIndex)
                {
                    var observedCompletion = await CompleteChildWhileObservingAsync(
                            child,
                            cancel: true)
                        .ConfigureAwait(false);
                    var completion = observedCompletion.Completion;
                    totalJumpCount += completion.JumpCount;
                    totalAdaptiveJumpCount += completion.AdaptiveJumpCount;
                    if (completion.Telemetry.HasValue)
                    {
                        latestTelemetry = completion.Telemetry;
                    }

                    child = null;
                    activeProfileIndex = null;
                    transitionFromLeaf = true;

                    if (completion.Outcome == BunnyHopOutcome.Failed)
                    {
                        outcome = BunnyHopOutcome.Failed;
                        break;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    // P1 fence: cleanup có thể chậm; re-observe cả foreground lẫn
                    // mọi key để cập nhật per-key rearm trước quyết định tiếp theo.
                    isCs2Foreground = observedCompletion.IsForeground;
                    arbitration = observedCompletion.Arbitration;
                    selectedProfileIndex = arbitration.ProfileIndex;
                }

                var shouldStartFromIdle = child is null &&
                                          !transitionFromLeaf &&
                                          selectedProfileIndex is not null;
                if (shouldStartFromIdle && idleTelemetryMonitor.IsActive)
                {
                    var observedAfterCleanup = await StopIdleMonitorWhileObservingAsync()
                        .ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();

                    // Analyze nền vừa được await có thể bao phủ một lần nhấn/thả hoặc
                    // focus loss. Không dùng selection đã capture trước await.
                    isCs2Foreground = observedAfterCleanup.IsForeground;
                    arbitration = observedAfterCleanup.Arbitration;
                    selectedProfileIndex = arbitration.ProfileIndex;
                    if (selectedProfileIndex is null)
                    {
                        idleTelemetryMonitor.Start(clock.Elapsed);
                        await Task.Delay(options.PollInterval, cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                }

                if (transitionFromLeaf || shouldStartFromIdle)
                {
                    profileSwitchSequence++;
                    activeProfileIndex = selectedProfileIndex;
                    var selectedProfile = selectedProfileIndex is int index
                        ? profiles[index]
                        : null;
                    hadActiveProfile |= selectedProfile is not null;

                    // Snapshot neutral được phát trước khi leaf mới khởi động để UI
                    // xóa telemetry/controller của profile cũ ngay tại switch.
                    progress.Report(CreateTransitionUpdate(
                        selectedProfile,
                        profiles.Count,
                        profileSwitchSequence,
                        totalJumpCount,
                        totalAdaptiveJumpCount,
                        isCs2Foreground,
                        arbitration,
                        latestTelemetry,
                        isMonitorActive: selectedProfile is not null || idleTelemetryMonitor.IsAvailable));

                    if (selectedProfile is not null)
                    {
                        var runtimeOptions = selectedProfile.MaterializeOptions(
                            options.PollInterval,
                            options.ProgressInterval,
                            options.RequireCs2Foreground);
                        var adapter = new ProfileProgressAdapter(
                            progress,
                            selectedProfile,
                            profiles.Count,
                            profileSwitchSequence,
                            totalJumpCount,
                            totalAdaptiveJumpCount);
                        var childCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        var task = _engine.RunAsync(runtimeOptions, adapter, childCancellation.Token);
                        child = new ChildSession(task, childCancellation, adapter);
                    }
                    else
                    {
                        idleTelemetryMonitor.Start(clock.Elapsed);
                    }

                    nextProgressAt = clock.Elapsed + options.ProgressInterval;
                    await Task.Delay(options.PollInterval, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (child is null)
                {
                    var telemetryChanged = idleTelemetryMonitor.TryTakeCompleted(
                        clock.Elapsed,
                        out var observation);
                    if (telemetryChanged)
                    {
                        latestTelemetry = MemoryTelemetrySnapshot.FromObservation(observation);
                    }

                    idleTelemetryMonitor.TryStart(clock.Elapsed);
                    var idlePhase = ResolveIdlePhase(
                        isCs2Foreground,
                        arbitration,
                        hadActiveProfile);
                    if (idlePhase != lastIdlePhase ||
                        isCs2Foreground != lastIdleForeground ||
                        arbitration.RequiresRearm != lastIdleRearm ||
                        idleTelemetryChanged || telemetryChanged ||
                        clock.Elapsed >= nextProgressAt)
                    {
                        progress.Report(CreateIdleUpdate(
                            idlePhase,
                            profiles.Count,
                            profileSwitchSequence,
                            totalJumpCount,
                            totalAdaptiveJumpCount,
                            isCs2Foreground,
                            arbitration,
                            latestTelemetry,
                            idleTelemetryMonitor.IsAvailable));
                        lastIdlePhase = idlePhase;
                        lastIdleForeground = isCs2Foreground;
                        lastIdleRearm = arbitration.RequiresRearm;
                        nextProgressAt = clock.Elapsed + options.ProgressInterval;
                    }
                }

                await Task.Delay(options.PollInterval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = BunnyHopOutcome.Stopped;
        }
        finally
        {
            if (child is not null)
            {
                var completion = await CompleteChildAsync(child, cancel: true).ConfigureAwait(false);
                totalJumpCount += completion.JumpCount;
                totalAdaptiveJumpCount += completion.AdaptiveJumpCount;
                if (outcome != BunnyHopOutcome.Stopped && completion.Outcome == BunnyHopOutcome.Failed)
                {
                    outcome = BunnyHopOutcome.Failed;
                }
            }

            await idleTelemetryMonitor.StopAsync().ConfigureAwait(false);
        }

        if (outcome == BunnyHopOutcome.Stopped)
        {
            progress.Report(new BunnyHopUpdate
            {
                Phase = BunnyHopPhase.Stopped,
                JumpCount = totalJumpCount,
                AdaptiveJumpCount = totalAdaptiveJumpCount,
                ConfiguredProfileCount = profiles.Count,
                ProfileSwitchSequence = profileSwitchSequence,
                MemoryFeedbackState = MemoryFeedbackState.Disabled,
                SideObstacleAvoidanceState = SideObstacleAvoidanceState.Disabled,
                LowHeadroomAvoidanceState = LowHeadroomAvoidanceState.Disabled,
                Message = $"Đã dừng phiên {profiles.Count} profile Auto Combo.",
            });
        }

        return outcome;
    }

    private static BunnyHopPhase ResolveIdlePhase(
        bool isCs2Foreground,
        in BunnyHopProfileArbitrationResult arbitration,
        bool hadActiveProfile)
    {
        if (!isCs2Foreground)
        {
            return hadActiveProfile ? BunnyHopPhase.Paused : BunnyHopPhase.WaitingForGame;
        }

        return arbitration.RequiresRearm ? BunnyHopPhase.Paused : BunnyHopPhase.Ready;
    }

    private static BunnyHopUpdate CreateTransitionUpdate(
        BunnyHopComboProfile? profile,
        int configuredProfileCount,
        long switchSequence,
        long jumpCount,
        long adaptiveJumpCount,
        bool isCs2Foreground,
        in BunnyHopProfileArbitrationResult arbitration,
        in MemoryTelemetrySnapshot telemetry,
        bool isMonitorActive) =>
        telemetry.ApplyTo(new BunnyHopUpdate
        {
            Phase = profile is null
                ? ResolveIdlePhase(isCs2Foreground, arbitration, hadActiveProfile: true)
                : BunnyHopPhase.Active,
            ActiveProfileId = profile?.Id,
            ActiveProfileName = profile?.Name,
            ActiveProfileActivationKey = profile?.ActivationKey,
            ConfiguredProfileCount = configuredProfileCount,
            ProfileSwitchSequence = switchSequence,
            JumpCount = jumpCount,
            AdaptiveJumpCount = adaptiveJumpCount,
            IsActivationKeyDown = profile is not null,
            IsCs2Foreground = isCs2Foreground,
            StrafeMode = profile is null
                ? BunnyHopStrafeMode.Off
                : BunnyHopStrafeMode.AutomaticStraightLine,
            StraightComboPhase = profile is null
                ? StraightComboPhase.Inactive
                : StraightComboPhase.Arming,
            StraightComboControlMode = profile?.StraightComboControlMode ??
                                       StraightComboControlMode.PredictedTrajectory,
            RequiresStraightComboRearm = arbitration.RequiresRearm,
            MemoryFeedbackState = MemoryFeedbackState.Disabled,
            SideObstacleAvoidanceState = SideObstacleAvoidanceState.Disabled,
            LowHeadroomAvoidanceState = LowHeadroomAvoidanceState.Disabled,
            IsVisualLandingSupported = true,
            Message = profile is null
                ? "Profiles đã được arm; giữ phím của một profile để chạy Auto Combo."
                : $"Đang chuyển sang profile {profile.Name}.",
        }, isMonitorActive);

    private static BunnyHopUpdate CreateIdleUpdate(
        BunnyHopPhase phase,
        int configuredProfileCount,
        long switchSequence,
        long jumpCount,
        long adaptiveJumpCount,
        bool isCs2Foreground,
        in BunnyHopProfileArbitrationResult arbitration,
        in MemoryTelemetrySnapshot telemetry,
        bool isMonitorActive) =>
        telemetry.ApplyTo(new BunnyHopUpdate
        {
            Phase = phase,
            ConfiguredProfileCount = configuredProfileCount,
            ProfileSwitchSequence = switchSequence,
            JumpCount = jumpCount,
            AdaptiveJumpCount = adaptiveJumpCount,
            IsActivationKeyDown = false,
            IsCs2Foreground = isCs2Foreground,
            RequiresStraightComboRearm = arbitration.RequiresRearm,
            StrafeMode = BunnyHopStrafeMode.Off,
            StraightComboPhase = StraightComboPhase.Inactive,
            StraightComboControlMode = StraightComboControlMode.PredictedTrajectory,
            MemoryFeedbackState = MemoryFeedbackState.Disabled,
            SideObstacleAvoidanceState = SideObstacleAvoidanceState.Disabled,
            LowHeadroomAvoidanceState = LowHeadroomAvoidanceState.Disabled,
            IsVisualLandingSupported = true,
            Message = phase switch
            {
                BunnyHopPhase.WaitingForGame => "Đang chờ CS2 foreground để arm profiles.",
                BunnyHopPhase.Paused when arbitration.RequiresRearm =>
                    "Phím profile giữ ngoài CS2 đã bị khóa; hãy nhả rồi giữ lại trong game.",
                BunnyHopPhase.Paused => "Profiles đang tạm dừng an toàn sau khi mất focus.",
                _ => $"{configuredProfileCount} profile Auto Combo đã sẵn sàng.",
            },
        }, isMonitorActive);

    private static async Task<ChildCompletion> CompleteChildAsync(
        ChildSession child,
        bool cancel)
    {
        try
        {
            if (cancel)
            {
                await child.Cancellation.CancelAsync().ConfigureAwait(false);
            }

            var outcome = await child.Task.ConfigureAwait(false);
            return new ChildCompletion(
                outcome,
                child.Progress.LastJumpCount,
                child.Progress.LastAdaptiveJumpCount,
                child.Progress.LastTelemetry);
        }
        catch (OperationCanceledException) when (child.Cancellation.IsCancellationRequested)
        {
            return new ChildCompletion(
                BunnyHopOutcome.Stopped,
                child.Progress.LastJumpCount,
                child.Progress.LastAdaptiveJumpCount,
                child.Progress.LastTelemetry);
        }
        finally
        {
            child.Cancellation.Dispose();
        }
    }

    private readonly record struct MemoryTelemetrySnapshot
    {
        internal bool HasValue { get; init; }
        internal long SampleTimestamp { get; init; }
        internal bool IsValid { get; init; }
        internal double HorizontalSpeed { get; init; }
        internal double VerticalVelocity { get; init; }
        internal double VelocityX { get; init; }
        internal double VelocityY { get; init; }
        internal double ViewYawDegrees { get; init; }
        internal double VelocityHeadingDegrees { get; init; }
        internal double HeadingErrorDegrees { get; init; }
        internal double TelemetryConfidence { get; init; }
        internal double TickConfidence { get; init; }
        internal bool IsTickSynchronized { get; init; }
        internal bool HasEnvironment { get; init; }
        internal bool HasTerrain { get; init; }
        internal bool HasStamina { get; init; }
        internal double? Stamina { get; init; }
        internal double? GroundSlopeDegrees { get; init; }
        internal double? SurfaceFriction { get; init; }
        internal int? CommandTick { get; init; }
        internal VisualLandingState VisualState { get; init; }
        internal double VisualConfidence { get; init; }
        internal bool IsVisualSupported { get; init; }
        internal bool IsVisualValid { get; init; }

        internal static MemoryTelemetrySnapshot FromObservation(VisualLandingObservation observation)
        {
            ArgumentNullException.ThrowIfNull(observation);
            var movement = observation.MovementTelemetry;
            var hasTerrain = movement?.GroundSlopeDegrees.HasValue == true &&
                             movement?.SurfaceFriction.HasValue == true;
            return new MemoryTelemetrySnapshot
            {
                HasValue = true,
                SampleTimestamp = observation.Timestamp,
                IsValid = observation.IsSupported &&
                          observation.IsValid &&
                          movement.HasValue,
                HorizontalSpeed = movement?.HorizontalSpeed ?? 0d,
                VerticalVelocity = movement?.VelocityZ ?? 0d,
                VelocityX = movement?.VelocityX ?? 0d,
                VelocityY = movement?.VelocityY ?? 0d,
                ViewYawDegrees = movement?.ViewYawDegrees ?? 0d,
                VelocityHeadingDegrees = movement?.VelocityHeadingDegrees ?? 0d,
                HeadingErrorDegrees = movement?.HeadingErrorDegrees ?? 0d,
                TelemetryConfidence = observation.IsSupported &&
                                      observation.IsValid &&
                                      movement.HasValue
                    ? 1d
                    : 0d,
                TickConfidence = movement?.CommandTick.HasValue == true ? 1d : 0d,
                IsTickSynchronized = movement?.CommandTick.HasValue == true,
                HasEnvironment = movement?.HasEnvironmentTelemetry == true,
                HasTerrain = hasTerrain,
                HasStamina = movement?.Stamina.HasValue == true,
                Stamina = movement?.Stamina,
                GroundSlopeDegrees = movement?.GroundSlopeDegrees,
                SurfaceFriction = movement?.SurfaceFriction,
                CommandTick = movement?.CommandTick,
                VisualState = observation.State,
                VisualConfidence = observation.Confidence,
                IsVisualSupported = observation.IsSupported,
                IsVisualValid = observation.IsValid,
            };
        }

        internal static MemoryTelemetrySnapshot FromUpdate(BunnyHopUpdate update) => new()
        {
            HasValue = true,
            SampleTimestamp = update.MemoryTelemetryTimestamp,
            IsValid = update.IsMemoryTelemetryValid,
            HorizontalSpeed = update.MemoryHorizontalSpeed,
            VerticalVelocity = update.MemoryVerticalVelocity,
            VelocityX = update.MemoryVelocityX,
            VelocityY = update.MemoryVelocityY,
            ViewYawDegrees = update.MemoryViewYawDegrees,
            VelocityHeadingDegrees = update.MemoryVelocityHeadingDegrees,
            HeadingErrorDegrees = update.MemoryHeadingErrorDegrees,
            TelemetryConfidence = update.MemoryTelemetryConfidence,
            TickConfidence = update.MemoryTickConfidence,
            IsTickSynchronized = update.IsMemoryTickSynchronized,
            HasEnvironment = update.HasMemoryEnvironmentTelemetry,
            HasTerrain = update.HasMemoryTerrainTelemetry,
            HasStamina = update.HasMemoryStaminaTelemetry,
            Stamina = update.MemoryStamina,
            GroundSlopeDegrees = update.MemoryGroundSlopeDegrees,
            SurfaceFriction = update.MemorySurfaceFriction,
            CommandTick = update.MemoryCommandTick,
            VisualState = update.VisualLandingState,
            VisualConfidence = update.VisualConfidence,
            IsVisualSupported = update.IsVisualLandingSupported,
            IsVisualValid = update.IsVisualLandingSignalValid,
        };

        internal BunnyHopUpdate ApplyTo(BunnyHopUpdate update, bool isMonitorActive)
        {
            var isFresh = HasValue && SampleTimestamp > 0;
            if (isFresh)
            {
                var age = Stopwatch.GetElapsedTime(SampleTimestamp, Stopwatch.GetTimestamp());
                isFresh = age >= TimeSpan.Zero && age <= MaximumIdleTelemetryAge;
            }

            var snapshot = isFresh ? this : default;
            return update with
            {
                IsMemoryTelemetryMonitorActive = isMonitorActive,
                MemoryTelemetryTimestamp = snapshot.SampleTimestamp,
                IsMemoryTelemetryValid = snapshot.HasValue && snapshot.IsValid,
                MemoryHorizontalSpeed = snapshot.HorizontalSpeed,
                MemoryVerticalVelocity = snapshot.VerticalVelocity,
                MemoryVelocityX = snapshot.VelocityX,
                MemoryVelocityY = snapshot.VelocityY,
                MemoryViewYawDegrees = snapshot.ViewYawDegrees,
                MemoryVelocityHeadingDegrees = snapshot.VelocityHeadingDegrees,
                MemoryHeadingErrorDegrees = snapshot.HeadingErrorDegrees,
                MemoryTelemetryConfidence = snapshot.TelemetryConfidence,
                MemoryTickConfidence = snapshot.TickConfidence,
                IsMemoryTickSynchronized = snapshot.IsTickSynchronized,
                HasMemoryEnvironmentTelemetry = snapshot.HasEnvironment,
                HasMemoryTerrainTelemetry = snapshot.HasTerrain,
                HasMemoryStaminaTelemetry = snapshot.HasStamina,
                MemoryStamina = snapshot.Stamina,
                MemoryGroundSlopeDegrees = snapshot.GroundSlopeDegrees,
                MemorySurfaceFriction = snapshot.SurfaceFriction,
                MemoryCommandTick = snapshot.CommandTick,
                VisualLandingState = snapshot.VisualState,
                VisualConfidence = snapshot.VisualConfidence,
                IsVisualLandingSupported = !snapshot.HasValue || snapshot.IsVisualSupported,
                IsVisualLandingSignalValid = snapshot.HasValue && snapshot.IsVisualValid,
            };
        }
    }

    private sealed class IdleMemoryTelemetryMonitor
    {
        private readonly IVisualLandingEstimator? _estimator;
        private readonly TimeSpan _sampleInterval;
        private Task<VisualLandingObservation>? _inFlight;
        private TimeSpan _nextSampleAt;
        private long _generation;

        internal IdleMemoryTelemetryMonitor(
            IVisualLandingEstimator? estimator,
            TimeSpan sampleInterval)
        {
            _estimator = estimator;
            _sampleInterval = sampleInterval;
        }

        internal bool IsAvailable => _estimator is not null;

        internal bool IsActive { get; private set; }

        internal void Start(TimeSpan now)
        {
            if (_estimator is null || IsActive)
            {
                return;
            }

            var generation = BunnyHopAnalysisGeneration.Next();
            _generation = generation;
            _estimator.Reset(generation);
            IsActive = true;
            _nextSampleAt = now;
        }

        internal void TryStart(TimeSpan now)
        {
            if (_estimator is null ||
                !IsActive ||
                _inFlight is not null ||
                now < _nextSampleAt)
            {
                return;
            }

            var generation = _generation;
            _inFlight = Task.Run(() => _estimator.Analyze(generation));
        }

        internal bool TryTakeCompleted(
            TimeSpan now,
            out VisualLandingObservation observation)
        {
            var task = _inFlight;
            if (task is null || !task.IsCompleted)
            {
                observation = null!;
                return false;
            }

            _inFlight = null;
            _nextSampleAt = now + _sampleInterval;
            observation = CompleteObservation(task);
            return true;
        }

        internal async Task StopAsync()
        {
            if (_estimator is null || (!IsActive && _inFlight is null))
            {
                return;
            }

            IsActive = false;
            var generation = BunnyHopAnalysisGeneration.Next();
            _generation = generation;
            _estimator.Reset(generation);
            var task = _inFlight;
            _inFlight = null;
            if (task is null)
            {
                return;
            }

            try
            {
                var completed = await Task.WhenAny(
                        task,
                        Task.Delay(MaximumIdleReadCleanupWait))
                    .ConfigureAwait(false);
                if (completed == task)
                {
                    _ = await task.ConfigureAwait(false);
                }
                else
                {
                    // Analyze API không có cancellation token. Generation đã được
                    // invalidated; detach bounded để một RPM/driver treo không khóa
                    // activation hoặc shutdown vô thời hạn.
                    _ = ObserveDetachedAsync(task);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // Reader nền là observer. Reset generation đã cô lập kết quả lỗi/cũ.
            }
        }

        private static async Task ObserveDetachedAsync(Task<VisualLandingObservation> task)
        {
            try
            {
                _ = await task.ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // Kết quả detached thuộc generation cũ và không được publish.
            }
        }

        private static VisualLandingObservation CompleteObservation(
            Task<VisualLandingObservation> task)
        {
            try
            {
                return task.GetAwaiter().GetResult();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return VisualLandingObservation.Unknown(
                    Stopwatch.GetTimestamp(),
                    isSupported: true,
                    isValid: false,
                    "idle-monitor-read-failed");
            }
        }
    }

    private sealed record ChildSession(
        Task<BunnyHopOutcome> Task,
        CancellationTokenSource Cancellation,
        ProfileProgressAdapter Progress);

    private readonly record struct ChildCompletion(
        BunnyHopOutcome Outcome,
        long JumpCount,
        long AdaptiveJumpCount,
        MemoryTelemetrySnapshot Telemetry);

    private sealed class ProfileProgressAdapter : IProgress<BunnyHopUpdate>
    {
        private readonly IProgress<BunnyHopUpdate> _progress;
        private readonly BunnyHopComboProfile _profile;
        private readonly int _configuredProfileCount;
        private readonly long _switchSequence;
        private readonly long _baseJumpCount;
        private readonly long _baseAdaptiveJumpCount;
        private long _lastJumpCount;
        private long _lastAdaptiveJumpCount;
        private BunnyHopUpdate? _lastTelemetryUpdate;

        internal ProfileProgressAdapter(
            IProgress<BunnyHopUpdate> progress,
            BunnyHopComboProfile profile,
            int configuredProfileCount,
            long switchSequence,
            long baseJumpCount,
            long baseAdaptiveJumpCount)
        {
            _progress = progress;
            _profile = profile;
            _configuredProfileCount = configuredProfileCount;
            _switchSequence = switchSequence;
            _baseJumpCount = baseJumpCount;
            _baseAdaptiveJumpCount = baseAdaptiveJumpCount;
        }

        internal long LastJumpCount => Volatile.Read(ref _lastJumpCount);

        internal long LastAdaptiveJumpCount => Volatile.Read(ref _lastAdaptiveJumpCount);

        internal MemoryTelemetrySnapshot LastTelemetry
        {
            get
            {
                var update = Volatile.Read(ref _lastTelemetryUpdate);
                return update is null
                    ? default
                    : MemoryTelemetrySnapshot.FromUpdate(update);
            }
        }

        public void Report(BunnyHopUpdate value)
        {
            ArgumentNullException.ThrowIfNull(value);
            SetMaximum(ref _lastJumpCount, Math.Max(0L, value.JumpCount));
            SetMaximum(ref _lastAdaptiveJumpCount, Math.Max(0L, value.AdaptiveJumpCount));
            var childJumpCount = LastJumpCount;
            var childAdaptiveJumpCount = LastAdaptiveJumpCount;

            // Stopped của leaf chỉ là chi tiết chuyển profile. Supervisor là nơi duy
            // nhất phát Stopped cho toàn phiên.
            if (value.Phase == BunnyHopPhase.Stopped)
            {
                return;
            }

            var stamped = value with
            {
                ActiveProfileId = _profile.Id,
                ActiveProfileName = _profile.Name,
                ActiveProfileActivationKey = _profile.ActivationKey,
                ConfiguredProfileCount = _configuredProfileCount,
                ProfileSwitchSequence = _switchSequence,
                JumpCount = _baseJumpCount + childJumpCount,
                AdaptiveJumpCount = _baseAdaptiveJumpCount + childAdaptiveJumpCount,
                IsMemoryTelemetryMonitorActive = value.Phase != BunnyHopPhase.Failed,
            };
            if (stamped.Phase != BunnyHopPhase.Failed)
            {
                Volatile.Write(ref _lastTelemetryUpdate, stamped);
            }

            _progress.Report(stamped);
        }

        private static void SetMaximum(ref long target, long value)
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
}
