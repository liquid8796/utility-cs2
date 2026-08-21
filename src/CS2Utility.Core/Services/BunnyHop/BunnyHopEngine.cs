using System.Diagnostics;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services.BunnyHop;

/// <summary>
/// Nhịp Space cố định luôn là nền. Auto-strafe ghép A/D theo raw mouse sau khi
/// người chơi tự thả W; ước lượng hình ảnh chỉ được kéo sớm một nhịp trong giới hạn.
/// </summary>
public sealed class BunnyHopEngine : IBunnyHopEngine
{
    private static readonly TimeSpan RawInputReadyTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan VisualSampleInterval = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan MinimumAdaptiveJumpSpacing = TimeSpan.FromMilliseconds(4);
    private static readonly TimeSpan MinimumLiveProgressInterval = TimeSpan.FromMilliseconds(20);

    private readonly IBunnyHopInputState _inputState;
    private readonly IJumpInputSender _jumpSender;
    private readonly IMovementInputSender _movementSender;
    private readonly IMouseDeltaSource _mouseDeltaSource;
    private readonly IVisualLandingEstimator _visualLandingEstimator;
    private int _sessionActive;

    public BunnyHopEngine(
        IBunnyHopInputState inputState,
        IJumpInputSender jumpSender,
        IMovementInputSender movementSender,
        IMouseDeltaSource mouseDeltaSource,
        IVisualLandingEstimator visualLandingEstimator)
    {
        _inputState = inputState;
        _jumpSender = jumpSender;
        _movementSender = movementSender;
        _mouseDeltaSource = mouseDeltaSource;
        _visualLandingEstimator = visualLandingEstimator;
    }

    /// <summary>Constructor tương thích cho consumer chỉ cần nhịp Space.</summary>
    public BunnyHopEngine(IBunnyHopInputState inputState, IJumpInputSender jumpSender)
        : this(
            inputState,
            jumpSender,
            NullMovementInputSender.Instance,
            NullMouseDeltaSource.Instance,
            NullVisualLandingEstimator.Instance)
    {
    }

    public Task<BunnyHopOutcome> RunAsync(
        BunnyHopOptions options,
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
                Message = "Bunny Hop đã có một phiên đang chạy; hãy dừng phiên đó trước.",
            });
            return Task.FromResult(BunnyHopOutcome.Failed);
        }

        return RunWithSessionLeaseAsync(options, progress, cancellationToken);
    }

    private async Task<BunnyHopOutcome> RunWithSessionLeaseAsync(
        BunnyHopOptions options,
        IProgress<BunnyHopUpdate> progress,
        CancellationToken cancellationToken)
    {
        try
        {
            return await RunOwnedSessionAsync(options, progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _sessionActive, 0);
        }
    }

    private async Task<BunnyHopOutcome> RunOwnedSessionAsync(
        BunnyHopOptions options,
        IProgress<BunnyHopUpdate> progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(progress);
        options.Validate();

        var clock = Stopwatch.StartNew();
        var nextJumpAt = TimeSpan.Zero;
        var lastJumpAt = TimeSpan.MinValue;
        var nextProgressAt = TimeSpan.Zero;
        var nextLiveProgressAt = TimeSpan.Zero;
        var nextVisualSampleAt = TimeSpan.Zero;
        var nextVisualAdjustmentAt = TimeSpan.Zero;
        var lastStrafeMotionAt = TimeSpan.Zero;
        var jumpCount = 0L;
        var adaptiveJumpCount = 0L;
        var outcome = BunnyHopOutcome.Stopped;
        BunnyHopPhase? lastPhase = null;
        var wasActive = false;
        var wasForwardBlocked = false;
        var movementKeys = MovementKeys.None;
        var visualGeneration = 0;
        Task<(int Generation, VisualLandingObservation Observation)>? visualAnalysisTask = null;
        var visualObservation = VisualLandingObservation.Unknown(
            Stopwatch.GetTimestamp(),
            isSupported: true,
            isValid: false,
            "disabled");
        var lastReportedMovementKeys = MovementKeys.None;
        var lastReportedForwardKeyDown = false;
        var lastReportedVisualState = VisualLandingState.Unknown;
        var lastReportedVisualSupported = true;
        var lastReportedVisualValid = false;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (options.AutoStrafeEnabled)
            {
                try
                {
                    await _mouseDeltaSource.Ready
                        .WaitAsync(RawInputReadyTimeout, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception)
                {
                    outcome = BunnyHopOutcome.Failed;
                    Report(
                        progress,
                        BunnyHopPhase.Failed,
                        jumpCount,
                        adaptiveJumpCount,
                        isActivationKeyDown: false,
                        isCs2Foreground: false,
                        isForwardKeyDown: false,
                        MovementKeys.None,
                        visualObservation,
                        "Không khởi tạo được Raw Input cho auto-strafe. Hãy tắt tùy chọn hoặc khởi động lại tool.");
                    return outcome;
                }
            }

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (options.AutoStrafeEnabled && !_mouseDeltaSource.IsHealthy)
                {
                    outcome = BunnyHopOutcome.Failed;
                    Report(
                        progress,
                        BunnyHopPhase.Failed,
                        jumpCount,
                        adaptiveJumpCount,
                        isActivationKeyDown: false,
                        isCs2Foreground: false,
                        isForwardKeyDown: false,
                        MovementKeys.None,
                        visualObservation,
                        "Raw Input đã dừng ngoài dự kiến; auto-strafe được dừng để tránh trạng thái sai.");
                    break;
                }

                var isCs2Foreground = _inputState.IsCs2Foreground();
                var isActivationKeyDown = _inputState.IsActivationKeyDown(options.ActivationKey);
                var isForwardKeyDown = options.AutoStrafeEnabled && _inputState.IsForwardKeyDown();
                var now = clock.Elapsed;
                var isActive = (!options.RequireCs2Foreground || isCs2Foreground) && isActivationKeyDown;

                BunnyHopPhase phase;
                if (options.RequireCs2Foreground && !isCs2Foreground)
                {
                    phase = wasActive || lastPhase is BunnyHopPhase.Active or BunnyHopPhase.Paused
                        ? BunnyHopPhase.Paused
                        : BunnyHopPhase.WaitingForGame;
                }
                else if (!isActivationKeyDown)
                {
                    phase = BunnyHopPhase.Ready;
                }
                else
                {
                    phase = BunnyHopPhase.Active;
                }

                if (!isActive)
                {
                    if (wasActive && !TrySetMovement(MovementKeys.None, ref movementKeys))
                    {
                        outcome = BunnyHopOutcome.Failed;
                        ReportFailure(progress, jumpCount, adaptiveJumpCount, isActivationKeyDown, isCs2Foreground, isForwardKeyDown, visualObservation);
                        break;
                    }

                    _mouseDeltaSource.Clear();
                    if (wasActive)
                    {
                        visualGeneration++;
                        _visualLandingEstimator.Reset();
                    }

                    movementKeys = MovementKeys.None;
                    visualObservation = VisualLandingObservation.Unknown(
                        Stopwatch.GetTimestamp(),
                        isSupported: visualObservation.IsSupported,
                        isValid: false,
                        "inactive");
                    nextJumpAt = now;
                    nextVisualSampleAt = now;
                    lastStrafeMotionAt = now;
                    wasForwardBlocked = false;
                }
                else
                {
                    if (!wasActive)
                    {
                        // Không dùng delta/cảnh từ desktop hoặc menu trước lúc activation có hiệu lực.
                        _mouseDeltaSource.Clear();
                        visualGeneration++;
                        _visualLandingEstimator.Reset();
                        nextJumpAt = now;
                        nextVisualSampleAt = now;
                        lastStrafeMotionAt = now;
                    }

                    if (options.AutoStrafeEnabled &&
                        !UpdateAutoStrafe(
                            options,
                            now,
                            isForwardKeyDown,
                            !wasActive,
                            ref wasForwardBlocked,
                            ref lastStrafeMotionAt,
                            ref movementKeys))
                    {
                        outcome = BunnyHopOutcome.Failed;
                        ReportFailure(progress, jumpCount, adaptiveJumpCount, isActivationKeyDown, isCs2Foreground, isForwardKeyDown, visualObservation);
                        break;
                    }

                    if (options.UseVisualLandingEstimate && visualAnalysisTask is { IsCompleted: true })
                    {
                        var completed = await CompleteVisualAnalysisAsync(visualAnalysisTask).ConfigureAwait(false);
                        visualAnalysisTask = null;

                        if (completed.Generation == visualGeneration)
                        {
                            visualObservation = completed.Observation;
                            if (CanUseVisualObservation(options, visualObservation, now, nextJumpAt, nextVisualAdjustmentAt))
                            {
                                var earliestAllowed = lastJumpAt == TimeSpan.MinValue
                                    ? now
                                    : lastJumpAt + MinimumAdaptiveJumpSpacing;
                                var advancedTarget = nextJumpAt - options.MaximumAdaptiveAdvance;
                                var adjustedTarget = Max(now, Max(earliestAllowed, advancedTarget));

                                if (adjustedTarget < nextJumpAt)
                                {
                                    nextJumpAt = adjustedTarget;
                                    nextVisualAdjustmentAt = now + options.VisualAdjustmentCooldown;
                                    adaptiveJumpCount++;
                                }
                            }
                        }
                    }

                    if (options.UseVisualLandingEstimate &&
                        visualAnalysisTask is null &&
                        now >= nextVisualSampleAt)
                    {
                        var scheduledGeneration = visualGeneration;
                        visualAnalysisTask = Task.Run(
                            () => (scheduledGeneration, _visualLandingEstimator.Analyze()),
                            CancellationToken.None);
                        nextVisualSampleAt = now + VisualSampleInterval;
                    }

                    if (options.UseVisualLandingEstimate && IsVisualObservationStale(visualObservation, options.MaximumVisualAge))
                    {
                        visualObservation = VisualLandingObservation.Unknown(
                            Stopwatch.GetTimestamp(),
                            isSupported: visualObservation.IsSupported,
                            isValid: false,
                            "stale-observation");
                    }

                    if (now >= nextJumpAt)
                    {
                        if (!_jumpSender.TryPulseJump())
                        {
                            outcome = BunnyHopOutcome.Failed;
                            ReportFailure(progress, jumpCount, adaptiveJumpCount, isActivationKeyDown, isCs2Foreground, isForwardKeyDown, visualObservation);
                            break;
                        }

                        jumpCount++;
                        lastJumpAt = now;
                        nextJumpAt += options.JumpInterval;
                        if (nextJumpAt <= now)
                        {
                            // Không bắn dồn một cụm để bù khi thread vừa bị scheduler giữ lại.
                            nextJumpAt = now + options.JumpInterval;
                        }
                    }
                }

                var movementStateChanged = movementKeys != lastReportedMovementKeys;
                var urgentLiveStateChanged = isForwardKeyDown != lastReportedForwardKeyDown ||
                                             visualObservation.State != lastReportedVisualState ||
                                             visualObservation.IsSupported != lastReportedVisualSupported ||
                                             visualObservation.IsValid != lastReportedVisualValid;
                var movementUpdateDue = movementStateChanged && now >= nextLiveProgressAt;
                if (phase != lastPhase || urgentLiveStateChanged || movementUpdateDue || now >= nextProgressAt)
                {
                    Report(
                        progress,
                        phase,
                        jumpCount,
                        adaptiveJumpCount,
                        isActivationKeyDown,
                        isCs2Foreground,
                        isForwardKeyDown,
                        movementKeys,
                        visualObservation,
                        MessageFor(phase, options, isForwardKeyDown));
                    lastPhase = phase;
                    lastReportedMovementKeys = movementKeys;
                    lastReportedForwardKeyDown = isForwardKeyDown;
                    lastReportedVisualState = visualObservation.State;
                    lastReportedVisualSupported = visualObservation.IsSupported;
                    lastReportedVisualValid = visualObservation.IsValid;
                    nextProgressAt = now + options.ProgressInterval;
                    nextLiveProgressAt = now + MinimumLiveProgressInterval;
                }

                wasActive = isActive;
                await Task.Delay(options.PollInterval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = BunnyHopOutcome.Stopped;
        }
        finally
        {
            _mouseDeltaSource.Clear();
            _movementSender.ReleaseAll();
            _jumpSender.ReleaseJump();

            if (visualAnalysisTask is not null)
            {
                try
                {
                    _ = await visualAnalysisTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Input đã được nhả ở trên; capture phụ có thể bị bỏ khi app đóng.
                }
            }

            _visualLandingEstimator.Reset();
        }

        if (outcome == BunnyHopOutcome.Stopped)
        {
            Report(
                progress,
                BunnyHopPhase.Stopped,
                jumpCount,
                adaptiveJumpCount,
                isActivationKeyDown: false,
                isCs2Foreground: false,
                isForwardKeyDown: false,
                MovementKeys.None,
                VisualLandingObservation.Unknown(
                    Stopwatch.GetTimestamp(),
                    isSupported: visualObservation.IsSupported,
                    isValid: false,
                    "stopped"),
                "Đã dừng và nhả Space/A/D an toàn.");
        }

        return outcome;
    }

    private bool UpdateAutoStrafe(
        BunnyHopOptions options,
        TimeSpan now,
        bool isForwardKeyDown,
        bool justActivated,
        ref bool wasForwardBlocked,
        ref TimeSpan lastStrafeMotionAt,
        ref MovementKeys movementKeys)
    {
        if (isForwardKeyDown)
        {
            _mouseDeltaSource.Clear();
            wasForwardBlocked = true;
            lastStrafeMotionAt = now;
            return TrySetMovement(MovementKeys.None, ref movementKeys);
        }

        if (justActivated || wasForwardBlocked)
        {
            _mouseDeltaSource.Clear();
            wasForwardBlocked = false;
            lastStrafeMotionAt = now;
            return TrySetMovement(MovementKeys.None, ref movementKeys);
        }

        var delta = _mouseDeltaSource.Drain();
        var hasFreshDelta = IsFreshMouseDelta(delta, options.StrafeReleaseDelay);
        MovementKeys desired;
        if (hasFreshDelta && delta.X <= -options.StrafeDeadZone)
        {
            desired = MovementKeys.Left;
            lastStrafeMotionAt = now;
        }
        else if (hasFreshDelta && delta.X >= options.StrafeDeadZone)
        {
            desired = MovementKeys.Right;
            lastStrafeMotionAt = now;
        }
        else if (now - lastStrafeMotionAt >= options.StrafeReleaseDelay)
        {
            desired = MovementKeys.None;
        }
        else
        {
            desired = movementKeys;
        }

        return TrySetMovement(desired, ref movementKeys);
    }

    private static bool IsFreshMouseDelta(MouseDelta delta, TimeSpan maximumAge)
    {
        if (!delta.HasMovement || delta.LastTimestamp <= 0)
        {
            return false;
        }

        var age = Stopwatch.GetElapsedTime(delta.LastTimestamp, Stopwatch.GetTimestamp());
        return age >= TimeSpan.Zero && age <= maximumAge;
    }

    private bool TrySetMovement(MovementKeys desired, ref MovementKeys movementKeys)
    {
        if (desired == movementKeys)
        {
            return true;
        }

        if (!_movementSender.TrySet(desired))
        {
            return false;
        }

        movementKeys = desired;
        return true;
    }

    private static bool CanUseVisualObservation(
        BunnyHopOptions options,
        VisualLandingObservation observation,
        TimeSpan now,
        TimeSpan nextJumpAt,
        TimeSpan nextAdjustmentAt)
    {
        if (!observation.IsSupported ||
            !observation.IsValid ||
            !observation.IsContactLikely ||
            observation.Confidence < options.MinimumVisualConfidence ||
            now < nextAdjustmentAt ||
            nextJumpAt <= now ||
            observation.Timestamp <= 0)
        {
            return false;
        }

        var age = Stopwatch.GetElapsedTime(observation.Timestamp, Stopwatch.GetTimestamp());
        return age >= TimeSpan.Zero && age <= options.MaximumVisualAge;
    }

    private static bool IsVisualObservationStale(
        VisualLandingObservation observation,
        TimeSpan maximumAge)
    {
        if (!observation.IsValid || observation.Timestamp <= 0)
        {
            return false;
        }

        var age = Stopwatch.GetElapsedTime(observation.Timestamp, Stopwatch.GetTimestamp());
        return age < TimeSpan.Zero || age > maximumAge;
    }

    private static async Task<(int Generation, VisualLandingObservation Observation)> CompleteVisualAnalysisAsync(
        Task<(int Generation, VisualLandingObservation Observation)> analysisTask)
    {
        try
        {
            return await analysisTask.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return (
                Generation: -1,
                VisualLandingObservation.Unknown(
                    Stopwatch.GetTimestamp(),
                    isSupported: true,
                    isValid: false,
                    "analysis-exception"));
        }
    }

    private static TimeSpan Max(TimeSpan left, TimeSpan right) => left >= right ? left : right;

    private static string MessageFor(BunnyHopPhase phase, BunnyHopOptions options, bool isForwardKeyDown) => phase switch
    {
        BunnyHopPhase.WaitingForGame => "Đang chờ cửa sổ Counter-Strike 2 ở foreground.",
        BunnyHopPhase.Ready => "Sẵn sàng — giữ phím kích hoạt để bunny hop.",
        BunnyHopPhase.Active when options.AutoStrafeEnabled && isForwardKeyDown =>
            "Đang phát Space — hãy thả W để auto-strafe ghép A/D theo chuột.",
        BunnyHopPhase.Active when options.AutoStrafeEnabled && options.UseVisualLandingEstimate =>
            "Đang phát Space, ghép A/D theo chuột và ước lượng tiếp đất bằng hình ảnh.",
        BunnyHopPhase.Active when options.AutoStrafeEnabled => "Đang phát Space và ghép A/D theo hướng chuột.",
        BunnyHopPhase.Active when options.UseVisualLandingEstimate => "Đang phát Space và ước lượng nhịp tiếp đất bằng hình ảnh.",
        BunnyHopPhase.Active => "Đang phát nhịp Space.",
        BunnyHopPhase.Paused => "Đã mất focus CS2 — toàn bộ input mô phỏng được tạm dừng.",
        _ => string.Empty,
    };

    private static void ReportFailure(
        IProgress<BunnyHopUpdate> progress,
        long jumpCount,
        long adaptiveJumpCount,
        bool isActivationKeyDown,
        bool isCs2Foreground,
        bool isForwardKeyDown,
        VisualLandingObservation visualObservation) =>
        Report(
            progress,
            BunnyHopPhase.Failed,
            jumpCount,
            adaptiveJumpCount,
            isActivationKeyDown,
            isCs2Foreground,
            isForwardKeyDown,
            MovementKeys.None,
            visualObservation,
            "Windows đã từ chối mô phỏng input. Nếu CS2 chạy bằng quyền quản trị, hãy mở tool cùng quyền rồi thử lại.");

    private static void Report(
        IProgress<BunnyHopUpdate> progress,
        BunnyHopPhase phase,
        long jumpCount,
        long adaptiveJumpCount,
        bool isActivationKeyDown,
        bool isCs2Foreground,
        bool isForwardKeyDown,
        MovementKeys movementKeys,
        VisualLandingObservation visualObservation,
        string? message) =>
        progress.Report(new BunnyHopUpdate
        {
            Phase = phase,
            JumpCount = jumpCount,
            AdaptiveJumpCount = adaptiveJumpCount,
            IsActivationKeyDown = isActivationKeyDown,
            IsCs2Foreground = isCs2Foreground,
            IsForwardKeyDown = isForwardKeyDown,
            MovementKeys = movementKeys,
            VisualLandingState = visualObservation.State,
            VisualConfidence = visualObservation.Confidence,
            IsVisualLandingSupported = visualObservation.IsSupported,
            IsVisualLandingSignalValid = visualObservation.IsValid,
            Message = message,
        });

    private sealed class NullMovementInputSender : IMovementInputSender
    {
        public static NullMovementInputSender Instance { get; } = new();

        public bool TrySet(MovementKeys desired) => true;

        public void ReleaseAll()
        {
        }
    }

    private sealed class NullMouseDeltaSource : IMouseDeltaSource
    {
        public static NullMouseDeltaSource Instance { get; } = new();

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

    private sealed class NullVisualLandingEstimator : IVisualLandingEstimator
    {
        public static NullVisualLandingEstimator Instance { get; } = new();

        public VisualLandingObservation Analyze() =>
            VisualLandingObservation.Unknown(Stopwatch.GetTimestamp(), isSupported: false, isValid: false, "disabled");

        public void Reset()
        {
        }
    }
}
