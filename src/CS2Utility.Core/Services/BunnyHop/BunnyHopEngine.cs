using System.Diagnostics;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services.BunnyHop;

/// <summary>
/// Nhịp Space cố định luôn là nền. Strafe có thể theo raw mouse vật lý hoặc tự
/// phát cặp A/D + mouse ngang đối xứng. Memory read-only có thể kéo sớm một nhịp
/// khi tiếp đất và, chỉ ở control mode opt-in, đóng vòng cả A/D + mouse bằng
/// telemetry chuyển động đã lọc. Planner cũ luôn là fallback bất biến.
/// </summary>
public sealed class BunnyHopEngine : IBunnyHopEngine
{
    private static readonly TimeSpan RawInputReadyTimeout = TimeSpan.FromSeconds(3);
    // On-ground có thể chỉ tồn tại trong một phần rất ngắn giữa hai lần nhảy. Nguồn
    // memory nhẹ hơn GDI cũ nên lấy mẫu gần poll loop, vẫn chỉ cho phép một task cùng lúc.
    private static readonly TimeSpan LandingSampleInterval = TimeSpan.FromMilliseconds(4);
    private static readonly TimeSpan MinimumAdaptiveJumpSpacing = TimeSpan.FromMilliseconds(4);
    private static readonly TimeSpan MinimumLiveProgressInterval = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan MinimumPhysicalHandoffQuietPeriod = TimeSpan.FromMilliseconds(40);
    private static readonly TimeSpan MaximumPhysicalHandoffWait = TimeSpan.FromMilliseconds(250);

    private readonly IBunnyHopInputState _inputState;
    private readonly IJumpInputSender _jumpSender;
    private readonly IMovementInputSender _movementSender;
    private readonly IStraightComboInputSender _straightComboSender;
    private readonly IMouseDeltaSource _mouseDeltaSource;
    private readonly IVisualLandingEstimator _visualLandingEstimator;
    private readonly IMapObstacleEstimator _mapObstacleEstimator;
    private int _sessionActive;

    public BunnyHopEngine(
        IBunnyHopInputState inputState,
        IJumpInputSender jumpSender,
        IMovementInputSender movementSender,
        IMouseDeltaSource mouseDeltaSource,
        IVisualLandingEstimator visualLandingEstimator,
        IMapObstacleEstimator mapObstacleEstimator)
    {
        _inputState = inputState;
        _jumpSender = jumpSender;
        _movementSender = movementSender;
        _straightComboSender = movementSender as IStraightComboInputSender ??
                               new UnsupportedStraightComboInputSender(movementSender);
        _mouseDeltaSource = mouseDeltaSource;
        _visualLandingEstimator = visualLandingEstimator;
        _mapObstacleEstimator = mapObstacleEstimator;
    }

    /// <summary>Constructor tương thích cho consumer chưa dùng geometry map.</summary>
    public BunnyHopEngine(
        IBunnyHopInputState inputState,
        IJumpInputSender jumpSender,
        IMovementInputSender movementSender,
        IMouseDeltaSource mouseDeltaSource,
        IVisualLandingEstimator visualLandingEstimator)
        : this(
            inputState,
            jumpSender,
            movementSender,
            mouseDeltaSource,
            visualLandingEstimator,
            NullMapObstacleEstimator.Instance)
    {
    }

    /// <summary>Constructor tương thích cho consumer chỉ cần nhịp Space.</summary>
    public BunnyHopEngine(IBunnyHopInputState inputState, IJumpInputSender jumpSender)
        : this(
            inputState,
            jumpSender,
            NullMovementInputSender.Instance,
            NullMouseDeltaSource.Instance,
            NullVisualLandingEstimator.Instance,
            NullMapObstacleEstimator.Instance)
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

        if (options.ReadMemoryTelemetryContinuously)
        {
            progress = new ContinuousMemoryProgress(progress);
        }

        var usesRawMouse = options.StrafeMode == BunnyHopStrafeMode.FollowPhysicalMouse ||
                           options.StraightComboMouseSteeringEnabled;
        var usesGameMemory = options.ReadMemoryTelemetryContinuously ||
                             options.UseVisualLandingEstimate ||
                             (options.StrafeMode == BunnyHopStrafeMode.AutomaticStraightLine &&
                              options.StraightComboControlMode == StraightComboControlMode.MemoryFeedback);
        var usesMapGeometry = options.UseSideObstacleAvoidance || options.UseLowHeadroomAvoidance;

        using IInputTickScheduler tickScheduler = new WindowsHighResolutionTickScheduler();
        var clock = Stopwatch.StartNew();
        var nextJumpAt = TimeSpan.Zero;
        var lastJumpAt = TimeSpan.MinValue;
        var nextProgressAt = TimeSpan.Zero;
        var nextLiveProgressAt = TimeSpan.Zero;
        var nextVisualSampleAt = TimeSpan.Zero;
        var nextVisualAdjustmentAt = TimeSpan.Zero;
        var lastStrafeMotionAt = TimeSpan.Zero;
        var nextStraightMouseAt = TimeSpan.Zero;
        var jumpCount = 0L;
        var adaptiveJumpCount = 0L;
        var straightComboCycleCount = 0L;
        var outcome = BunnyHopOutcome.Stopped;
        BunnyHopPhase? lastPhase = null;
        var wasActive = false;
        var wasForwardBlocked = false;
        var requiresStraightComboRearm = false;
        var movementKeys = MovementKeys.None;
        var straightComboPhase = StraightComboPhase.Inactive;
        var straightComboPlanner = new MomentumStrafePlanner(
            options.StraightComboSensitivity,
            options.StraightComboDirectionHold,
            options.StraightComboMouseStepInterval,
            options.StraightComboMaximumMouseStep,
            maximumYawDegreesPerSecond: options.StraightComboMaximumYawDegreesPerSecond);
        var memoryTelemetryFilter = new GameMovementTelemetryFilter(
            options.MaximumVisualAge,
            maximumSampleGap: TimeSpan.FromTicks(Math.Max(
                TimeSpan.FromMilliseconds(80).Ticks,
                checked(options.MaximumVisualAge.Ticks * 4))),
            actuationLead: options.StraightComboMouseStepInterval);
        var adaptiveMemoryController = new AdaptiveMemoryStrafeController(
            options.StraightComboSensitivity,
            options.StraightComboMouseStepInterval,
            options.StraightComboMaximumMouseStep,
            options.StraightComboMaximumYawDegreesPerSecond,
            options.MaximumVisualAge);
        var mapObstacleFilter = new MapObstacleObservationFilter(options.MaximumVisualAge);
        var mapObstacleController = new MapObstacleAvoidanceController();
        var physicalSteeringIntent = new PhysicalSteeringIntentFilter();
        var filteredMemoryTelemetry = default(FilteredGameMovementTelemetry);
        var adaptiveMemoryDecision = default(AdaptiveMemoryStrafeDecision);
        var filteredMapObstacleObservation = default(FilteredMapObstacleObservation);
        var mapObstacleDecision = default(MapObstacleAvoidanceDecision);
        var syntheticMouseOffsetX = 0;
        var isMemoryFeedbackActive = false;
        var lastProcessedMemoryObservationTimestamp = 0L;
        var lastPhysicalMouseTimestamp = 0L;
        var pendingPhysicalHandoffAfterTimestamp = 0L;
        var pendingPhysicalHandoffAfterCommandTick = -1;
        var lastLandingSyncTimestamp = 0L;
        var visualGeneration = BunnyHopAnalysisGeneration.Next();
        Task<MemoryAnalysisResult>? visualAnalysisTask = null;
        CancellationTokenSource? visualAnalysisCancellation = null;
        var visualObservation = VisualLandingObservation.Unknown(
            Stopwatch.GetTimestamp(),
            isSupported: true,
            isValid: false,
            "disabled");
        var mapObstacleObservation = MapObstacleObservation.Unknown(
            Stopwatch.GetTimestamp(),
            isSupported: true,
            diagnosticCode: usesMapGeometry ? "geometry-wait" : "disabled");
        var lastReportedMovementKeys = MovementKeys.None;
        var lastReportedForwardKeyDown = false;
        var lastReportedVisualState = VisualLandingState.Unknown;
        var lastReportedVisualSupported = true;
        var lastReportedVisualValid = false;
        var lastReportedStraightComboPhase = StraightComboPhase.Inactive;
        var lastReportedStraightComboCycleCount = 0L;
        var lastReportedRequiresStraightComboRearm = false;
        var lastReportedMemoryFeedbackActive = false;
        var lastReportedMemoryTelemetryValid = false;
        var lastReportedMemoryFeedbackState = MemoryFeedbackState.Disabled;
        var lastReportedMapGeometryValid = false;
        var lastReportedSideObstacleState = SideObstacleAvoidanceState.Disabled;
        var lastReportedLowHeadroomState = LowHeadroomAvoidanceState.Disabled;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (usesRawMouse)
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
                        options.StrafeMode,
                        StraightComboPhase.Inactive,
                        syntheticMouseOffsetX: 0,
                        straightComboCycleCount,
                        requiresStraightComboRearm,
                        visualObservation,
                        "Không khởi tạo được Raw Input cho điều khiển theo chuột. Hãy tắt tùy chọn hoặc khởi động lại tool.",
                        options.StraightComboControlMode,
                        isMemoryFeedbackActive);
                    return outcome;
                }
            }

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (usesRawMouse && !_mouseDeltaSource.IsHealthy)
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
                        options.StrafeMode,
                        StraightComboPhase.Inactive,
                        syntheticMouseOffsetX: 0,
                        straightComboCycleCount,
                        requiresStraightComboRearm,
                        visualObservation,
                        "Raw Input đã dừng ngoài dự kiến; auto-strafe được dừng để tránh trạng thái sai.",
                        options.StraightComboControlMode,
                        isMemoryFeedbackActive);
                    break;
                }

                var isCs2Foreground = _inputState.IsCs2Foreground();
                var isActivationKeyDown = _inputState.IsActivationKeyDown(options.ActivationKey);
                var usesStrafe = options.StrafeMode != BunnyHopStrafeMode.Off;
                var isForwardKeyDown = usesStrafe && _inputState.IsForwardKeyDown();
                var now = clock.Elapsed;

                if (options.StrafeMode == BunnyHopStrafeMode.AutomaticStraightLine &&
                    !isCs2Foreground &&
                    isActivationKeyDown)
                {
                    // Mouse4/5 được giữ từ desktop không được xem là thao tác arm
                    // hợp lệ. Người dùng phải nhả rồi nhấn lại sau khi CS2 foreground.
                    requiresStraightComboRearm = true;
                }

                if (requiresStraightComboRearm && isCs2Foreground && !isActivationKeyDown)
                {
                    requiresStraightComboRearm = false;
                }

                var isActive = (!options.RequireCs2Foreground || isCs2Foreground) &&
                               isActivationKeyDown &&
                               !requiresStraightComboRearm;

                BunnyHopPhase phase;
                if (options.RequireCs2Foreground && !isCs2Foreground)
                {
                    phase = wasActive || lastPhase is BunnyHopPhase.Active or BunnyHopPhase.Paused
                        ? BunnyHopPhase.Paused
                        : BunnyHopPhase.WaitingForGame;
                }
                else if (requiresStraightComboRearm)
                {
                    phase = BunnyHopPhase.Paused;
                }
                else if (!isActivationKeyDown)
                {
                    phase = BunnyHopPhase.Ready;
                }
                else
                {
                    phase = BunnyHopPhase.Active;
                }

                // Auto-mouse có rủi ro tác động vào desktop sau Alt+Tab, nên kiểm
                // tra foreground lần hai ngay trước nhánh có thể phát mouse MOVE.
                if (isActive &&
                    options.StrafeMode == BunnyHopStrafeMode.AutomaticStraightLine &&
                    !_inputState.IsCs2Foreground())
                {
                    isCs2Foreground = false;
                    isActive = false;
                    requiresStraightComboRearm = true;
                    phase = BunnyHopPhase.Paused;
                }

                if (!isActive)
                {
                    if (options.StrafeMode == BunnyHopStrafeMode.AutomaticStraightLine &&
                        wasActive &&
                        !isCs2Foreground)
                    {
                        requiresStraightComboRearm = true;
                    }

                    if (wasActive && !TrySetMovement(MovementKeys.None, ref movementKeys))
                    {
                        outcome = BunnyHopOutcome.Failed;
                        ReportFailure(
                            progress,
                            jumpCount,
                            adaptiveJumpCount,
                            isActivationKeyDown,
                            isCs2Foreground,
                            isForwardKeyDown,
                            options.StrafeMode,
                            straightComboPhase,
                            syntheticMouseOffsetX,
                            straightComboCycleCount,
                            requiresStraightComboRearm,
                            options.StraightComboControlMode,
                            isMemoryFeedbackActive,
                            visualObservation);
                        break;
                    }

                    _mouseDeltaSource.Clear();
                    physicalSteeringIntent.Reset();
                    if (wasActive)
                    {
                        visualAnalysisCancellation?.Cancel();
                        visualGeneration = BunnyHopAnalysisGeneration.Next();
                        _visualLandingEstimator.Reset(visualGeneration);
                        _mapObstacleEstimator.Reset(visualGeneration);
                    }

                    movementKeys = MovementKeys.None;
                    visualObservation = VisualLandingObservation.Unknown(
                        Stopwatch.GetTimestamp(),
                        isSupported: visualObservation.IsSupported,
                        isValid: false,
                        "inactive");
                    mapObstacleObservation = MapObstacleObservation.Unknown(
                        Stopwatch.GetTimestamp(),
                        isSupported: true,
                        diagnosticCode: "inactive");
                    nextJumpAt = now;
                    nextVisualSampleAt = now;
                    lastStrafeMotionAt = now;
                    nextStraightMouseAt = now;
                    wasForwardBlocked = false;
                    straightComboPlanner.RebaseAtCurrentView();
                    memoryTelemetryFilter.ResetForSession();
                    adaptiveMemoryController.Reset();
                    mapObstacleFilter.Reset();
                    mapObstacleController.Reset();
                    filteredMemoryTelemetry = default;
                    adaptiveMemoryDecision = default;
                    filteredMapObstacleObservation = default;
                    mapObstacleDecision = default;
                    syntheticMouseOffsetX = 0;
                    isMemoryFeedbackActive = false;
                    lastProcessedMemoryObservationTimestamp = 0;
                    lastPhysicalMouseTimestamp = 0;
                    pendingPhysicalHandoffAfterTimestamp = 0;
                    pendingPhysicalHandoffAfterCommandTick = -1;
                    straightComboPhase = StraightComboPhase.Inactive;
                }
                else
                {
                    if (!wasActive)
                    {
                        // Không dùng delta/cảnh từ desktop hoặc menu trước lúc activation có hiệu lực.
                        _mouseDeltaSource.Clear();
                        visualGeneration = BunnyHopAnalysisGeneration.Next();
                        _visualLandingEstimator.Reset(visualGeneration);
                        _mapObstacleEstimator.Reset(visualGeneration);
                        nextJumpAt = now;
                        nextVisualSampleAt = now;
                        lastStrafeMotionAt = now;
                        nextStraightMouseAt = now;
                        straightComboPlanner.RebaseAtCurrentView();
                        memoryTelemetryFilter.ResetForSession();
                        adaptiveMemoryController.Reset();
                        mapObstacleFilter.Reset();
                        mapObstacleController.Reset();
                        filteredMemoryTelemetry = default;
                        adaptiveMemoryDecision = default;
                        filteredMapObstacleObservation = default;
                        mapObstacleDecision = default;
                        syntheticMouseOffsetX = 0;
                        isMemoryFeedbackActive = false;
                        lastProcessedMemoryObservationTimestamp = 0;
                        lastPhysicalMouseTimestamp = 0;
                        pendingPhysicalHandoffAfterTimestamp = 0;
                        pendingPhysicalHandoffAfterCommandTick = -1;
                        straightComboPhase = options.StrafeMode == BunnyHopStrafeMode.AutomaticStraightLine
                            ? StraightComboPhase.Arming
                            : StraightComboPhase.Inactive;
                    }

                    // Hoàn tất snapshot trước khi phát mouse step để chế độ memory
                    // không điều khiển bằng telemetry cũ hơn một vòng poll.
                    if (usesGameMemory && visualAnalysisTask is { IsCompleted: true })
                    {
                        var completed = await CompleteVisualAnalysisAsync(visualAnalysisTask).ConfigureAwait(false);
                        visualAnalysisTask = null;
                        visualAnalysisCancellation?.Dispose();
                        visualAnalysisCancellation = null;

                        if (completed.Generation == visualGeneration)
                        {
                            visualObservation = completed.Observation;
                            mapObstacleObservation = completed.MapObstacleObservation;

                            if (options.StraightComboControlMode == StraightComboControlMode.MemoryFeedback &&
                                options.StrafeMode == BunnyHopStrafeMode.AutomaticStraightLine &&
                                CanRephaseMemoryCombo(
                                    visualObservation,
                                    isMemoryFeedbackActive,
                                    options.MaximumVisualAge) &&
                                visualObservation.Timestamp != lastLandingSyncTimestamp &&
                                !isForwardKeyDown &&
                                !IsPhysicalSteeringPhase(straightComboPhase))
                            {
                                // Landing là biên đồng bộ cho filter/tick, nhưng không
                                // cắt A/D, rebase camera hoặc chèn neutral gap. Duy trì
                                // mouse qua cạnh tiếp đất giúp tránh mất chuỗi tốc độ.
                                lastLandingSyncTimestamp = visualObservation.Timestamp;
                                nextStraightMouseAt = Min(nextStraightMouseAt, now);
                            }

                            if (options.UseVisualLandingEstimate &&
                                CanUseVisualObservation(options, visualObservation, now, nextJumpAt, nextVisualAdjustmentAt))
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

                    if (usesGameMemory && IsVisualObservationStale(visualObservation, options.MaximumVisualAge))
                    {
                        visualObservation = VisualLandingObservation.Unknown(
                            Stopwatch.GetTimestamp(),
                            isSupported: visualObservation.IsSupported,
                            isValid: false,
                            "stale-observation");
                    }

                    if (usesMapGeometry)
                    {
                        filteredMapObstacleObservation = mapObstacleFilter.Observe(
                            mapObstacleObservation,
                            Stopwatch.GetTimestamp());
                    }

                    if (usesGameMemory &&
                        visualAnalysisTask is null &&
                        now >= nextVisualSampleAt)
                    {
                        var scheduledGeneration = visualGeneration;
                        visualAnalysisCancellation = new CancellationTokenSource();
                        var analysisCancellation = visualAnalysisCancellation.Token;
                        visualAnalysisTask = Task.Run(
                            () => AnalyzeLanding(
                                scheduledGeneration,
                                usesMapGeometry,
                                analysisCancellation),
                            analysisCancellation);
                        nextVisualSampleAt = now + LandingSampleInterval;
                    }

                    if (options.StrafeMode == BunnyHopStrafeMode.FollowPhysicalMouse &&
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
                        ReportFailure(
                            progress,
                            jumpCount,
                            adaptiveJumpCount,
                            isActivationKeyDown,
                            isCs2Foreground,
                            isForwardKeyDown,
                            options.StrafeMode,
                            straightComboPhase,
                            syntheticMouseOffsetX,
                            straightComboCycleCount,
                            requiresStraightComboRearm,
                            options.StraightComboControlMode,
                            isMemoryFeedbackActive,
                            visualObservation);
                        break;
                    }

                    if (options.StrafeMode == BunnyHopStrafeMode.AutomaticStraightLine &&
                        !UpdateStraightCombo(
                            options,
                            now,
                            isForwardKeyDown,
                            !wasActive,
                            ref wasForwardBlocked,
                            ref lastStrafeMotionAt,
                            ref nextStraightMouseAt,
                            straightComboPlanner,
                            memoryTelemetryFilter,
                            adaptiveMemoryController,
                            mapObstacleController,
                            physicalSteeringIntent,
                            visualObservation,
                            filteredMapObstacleObservation,
                            ref filteredMemoryTelemetry,
                            ref adaptiveMemoryDecision,
                            ref mapObstacleDecision,
                            ref straightComboPhase,
                            ref straightComboCycleCount,
                            ref syntheticMouseOffsetX,
                            ref isMemoryFeedbackActive,
                            ref lastProcessedMemoryObservationTimestamp,
                            ref lastPhysicalMouseTimestamp,
                            ref pendingPhysicalHandoffAfterTimestamp,
                            ref pendingPhysicalHandoffAfterCommandTick,
                            ref movementKeys))
                    {
                        outcome = BunnyHopOutcome.Failed;
                        ReportFailure(
                            progress,
                            jumpCount,
                            adaptiveJumpCount,
                            isActivationKeyDown,
                            isCs2Foreground,
                            isForwardKeyDown,
                            options.StrafeMode,
                            straightComboPhase,
                            syntheticMouseOffsetX,
                            straightComboCycleCount,
                            requiresStraightComboRearm,
                            options.StraightComboControlMode,
                            isMemoryFeedbackActive,
                            visualObservation);
                        break;
                    }

                    if (now >= nextJumpAt && !mapObstacleDecision.SuppressJump)
                    {
                        if (!_jumpSender.TryPulseJump())
                        {
                            outcome = BunnyHopOutcome.Failed;
                            ReportFailure(
                                progress,
                                jumpCount,
                                adaptiveJumpCount,
                                isActivationKeyDown,
                                isCs2Foreground,
                                isForwardKeyDown,
                                options.StrafeMode,
                                straightComboPhase,
                                syntheticMouseOffsetX,
                                straightComboCycleCount,
                                requiresStraightComboRearm,
                                options.StraightComboControlMode,
                                isMemoryFeedbackActive,
                                visualObservation);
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

                var memoryTelemetryValid = visualObservation.IsSupported &&
                                           visualObservation.IsValid &&
                                           visualObservation.HasMovementTelemetry;
                var memoryFeedbackState = ResolveMemoryFeedbackState(
                    options,
                    visualObservation,
                    filteredMemoryTelemetry,
                    adaptiveMemoryDecision,
                    straightComboPhase,
                    isMemoryFeedbackActive);
                var movementStateChanged = movementKeys != lastReportedMovementKeys;
                var urgentLiveStateChanged = isForwardKeyDown != lastReportedForwardKeyDown ||
                                             visualObservation.State != lastReportedVisualState ||
                                             visualObservation.IsSupported != lastReportedVisualSupported ||
                                             visualObservation.IsValid != lastReportedVisualValid ||
                                             straightComboPhase != lastReportedStraightComboPhase ||
                                             straightComboCycleCount != lastReportedStraightComboCycleCount ||
                                             requiresStraightComboRearm != lastReportedRequiresStraightComboRearm ||
                                             isMemoryFeedbackActive != lastReportedMemoryFeedbackActive ||
                                             memoryTelemetryValid != lastReportedMemoryTelemetryValid ||
                                             memoryFeedbackState != lastReportedMemoryFeedbackState ||
                                             filteredMapObstacleObservation.IsReady != lastReportedMapGeometryValid ||
                                             mapObstacleDecision.SideState != lastReportedSideObstacleState ||
                                             mapObstacleDecision.LowHeadroomState != lastReportedLowHeadroomState;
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
                        options.StrafeMode,
                        straightComboPhase,
                        syntheticMouseOffsetX,
                        straightComboCycleCount,
                        requiresStraightComboRearm,
                        visualObservation,
                        MessageFor(phase, options, isForwardKeyDown, requiresStraightComboRearm),
                        options.StraightComboControlMode,
                        isMemoryFeedbackActive,
                        filteredMemoryTelemetry,
                        adaptiveMemoryDecision,
                        mapObstacleObservation,
                        filteredMapObstacleObservation,
                        mapObstacleDecision);
                    lastPhase = phase;
                    lastReportedMovementKeys = movementKeys;
                    lastReportedForwardKeyDown = isForwardKeyDown;
                    lastReportedVisualState = visualObservation.State;
                    lastReportedVisualSupported = visualObservation.IsSupported;
                    lastReportedVisualValid = visualObservation.IsValid;
                    lastReportedStraightComboPhase = straightComboPhase;
                    lastReportedStraightComboCycleCount = straightComboCycleCount;
                    lastReportedRequiresStraightComboRearm = requiresStraightComboRearm;
                    lastReportedMemoryFeedbackActive = isMemoryFeedbackActive;
                    lastReportedMemoryTelemetryValid = memoryTelemetryValid;
                    lastReportedMemoryFeedbackState = memoryFeedbackState;
                    lastReportedMapGeometryValid = filteredMapObstacleObservation.IsReady;
                    lastReportedSideObstacleState = mapObstacleDecision.SideState;
                    lastReportedLowHeadroomState = mapObstacleDecision.LowHeadroomState;
                    nextProgressAt = now + options.ProgressInterval;
                    nextLiveProgressAt = now + MinimumLiveProgressInterval;
                }

                wasActive = isActive;
                await tickScheduler
                    .WaitForNextTickAsync(options.PollInterval, cancellationToken)
                    .ConfigureAwait(false);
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

            visualAnalysisCancellation?.Cancel();
            visualGeneration = BunnyHopAnalysisGeneration.Next();
            _visualLandingEstimator.Reset(visualGeneration);
            _mapObstacleEstimator.Reset(visualGeneration);

            if (visualAnalysisTask is not null)
            {
                try
                {
                    _ = await visualAnalysisTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    // Analyze không có cancellation token thực sự. Input đã được nhả
                    // và generation đã invalidated; vẫn observe task detached để một
                    // fault muộn không trở thành exception không được quan sát.
                    _ = ObserveDetachedVisualAnalysisAsync(visualAnalysisTask);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Input đã được nhả ở trên; lần đọc memory phụ có thể bị bỏ khi app đóng.
                }
            }

            _visualLandingEstimator.Reset(visualGeneration);
            _mapObstacleEstimator.Reset(visualGeneration);
            visualAnalysisCancellation?.Dispose();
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
                options.StrafeMode,
                StraightComboPhase.Inactive,
                syntheticMouseOffsetX: 0,
                straightComboCycleCount,
                requiresStraightComboRearm: false,
                VisualLandingObservation.Unknown(
                    Stopwatch.GetTimestamp(),
                    isSupported: visualObservation.IsSupported,
                    isValid: false,
                    "stopped"),
                "Đã dừng và nhả Space/A/D; chuột tự động đã ngừng.",
                options.StraightComboControlMode,
                isMemoryFeedbackActive: false);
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

    private bool UpdateStraightCombo(
        BunnyHopOptions options,
        TimeSpan now,
        bool isForwardKeyDown,
        bool justActivated,
        ref bool wasForwardBlocked,
        ref TimeSpan lastPhysicalSteeringAt,
        ref TimeSpan nextMouseAt,
        MomentumStrafePlanner planner,
        GameMovementTelemetryFilter memoryTelemetryFilter,
        AdaptiveMemoryStrafeController adaptiveMemoryController,
        MapObstacleAvoidanceController mapObstacleController,
        PhysicalSteeringIntentFilter physicalSteeringIntent,
        VisualLandingObservation memoryObservation,
        in FilteredMapObstacleObservation filteredMapObstacleObservation,
        ref FilteredGameMovementTelemetry filteredMemoryTelemetry,
        ref AdaptiveMemoryStrafeDecision adaptiveMemoryDecision,
        ref MapObstacleAvoidanceDecision mapObstacleDecision,
        ref StraightComboPhase phase,
        ref long cycleCount,
        ref int syntheticMouseOffsetX,
        ref bool isMemoryFeedbackActive,
        ref long lastProcessedMemoryObservationTimestamp,
        ref long lastPhysicalMouseTimestamp,
        ref long pendingPhysicalHandoffAfterTimestamp,
        ref int pendingPhysicalHandoffAfterCommandTick,
        ref MovementKeys movementKeys)
    {
        if (isForwardKeyDown)
        {
            _mouseDeltaSource.Clear();
            physicalSteeringIntent.Reset();
            wasForwardBlocked = true;
            lastPhysicalSteeringAt = now;
            nextMouseAt = now + options.StraightComboResumeDelay;
            planner.RebaseAtCurrentView();
            memoryTelemetryFilter.Reset();
            adaptiveMemoryController.Reset();
            mapObstacleController.Reset();
            filteredMemoryTelemetry = default;
            adaptiveMemoryDecision = default;
            mapObstacleDecision = default;
            syntheticMouseOffsetX = 0;
            isMemoryFeedbackActive = false;
            lastProcessedMemoryObservationTimestamp = 0;
            lastPhysicalMouseTimestamp = 0;
            pendingPhysicalHandoffAfterTimestamp = 0;
            pendingPhysicalHandoffAfterCommandTick = -1;
            phase = StraightComboPhase.WaitingForForwardRelease;
            return TrySetMovement(MovementKeys.None, ref movementKeys);
        }

        if (justActivated || wasForwardBlocked)
        {
            _mouseDeltaSource.Clear();
            physicalSteeringIntent.Reset();
            wasForwardBlocked = false;
            lastPhysicalSteeringAt = now;
            nextMouseAt = now + options.StraightComboResumeDelay;
            planner.RebaseAtCurrentView();
            memoryTelemetryFilter.Reset();
            adaptiveMemoryController.Reset();
            mapObstacleController.Reset();
            filteredMemoryTelemetry = default;
            adaptiveMemoryDecision = default;
            mapObstacleDecision = default;
            syntheticMouseOffsetX = 0;
            isMemoryFeedbackActive = false;
            lastProcessedMemoryObservationTimestamp = 0;
            lastPhysicalMouseTimestamp = 0;
            pendingPhysicalHandoffAfterTimestamp = 0;
            pendingPhysicalHandoffAfterCommandTick = -1;
            phase = StraightComboPhase.Arming;
            return TrySetMovement(MovementKeys.None, ref movementKeys);
        }

        // Cập nhật telemetry ngay cả khi chuột vật lý đang giữ quyền điều khiển.
        // Nhờ vậy option memory không mất velocity/yaw/tick thật rồi phải warm-up
        // lại từ đầu đúng lúc auto tiếp quản sau một cú rẽ.
        var usesAdaptiveMemory =
            options.StraightComboControlMode == StraightComboControlMode.MemoryFeedback;

        // Drain hardware input before evaluating a memory handoff anchor. Clear()
        // cannot remove the corresponding motion from CS2, and processing memory
        // first could therefore accept a route snapshot that predates a queued raw
        // packet. Keep a monotonic watermark even for net-zero/reversal batches.
        var physicalDelta = default(MouseDelta);
        var hasFreshPhysicalDelta = false;
        var hasFreshHardwarePacket = false;
        var physicalDirection = MovementKeys.None;
        if (options.StraightComboMouseSteeringEnabled)
        {
            physicalDelta = _mouseDeltaSource.Drain();
            var hasHardwarePacket = physicalDelta.HasMovement && physicalDelta.LastTimestamp > 0;
            if (hasHardwarePacket)
            {
                lastPhysicalMouseTimestamp = Math.Max(
                    lastPhysicalMouseTimestamp,
                    physicalDelta.LastTimestamp);

                // A sub-threshold packet is still proof that the user has not
                // stopped moving the mouse. Thresholding only controls A/D flips;
                // it must not control the physical-steering release timer.
                if (IsPhysicalSteeringPhase(phase))
                {
                    lastPhysicalSteeringAt = now;
                }

                // A packet received during the neutral handoff invalidates any
                // route captured earlier in that window. Preserve it as a new
                // fence instead of deleting it from the accumulator.
                if (usesAdaptiveMemory && phase == StraightComboPhase.ResumingAutomatic)
                {
                    adaptiveMemoryController.ResetForPendingPhysicalHandoff();
                    adaptiveMemoryDecision = default;
                    isMemoryFeedbackActive = false;
                    pendingPhysicalHandoffAfterTimestamp = Math.Max(
                        Math.Max(1, pendingPhysicalHandoffAfterTimestamp),
                        lastPhysicalMouseTimestamp);
                    pendingPhysicalHandoffAfterCommandTick = ResolveCommandTickFence(
                        memoryObservation,
                        pendingPhysicalHandoffAfterCommandTick);
                }
                else if (pendingPhysicalHandoffAfterTimestamp > 0)
                {
                    pendingPhysicalHandoffAfterTimestamp = Math.Max(
                        pendingPhysicalHandoffAfterTimestamp,
                        lastPhysicalMouseTimestamp);
                    pendingPhysicalHandoffAfterCommandTick = ResolveCommandTickFence(
                        memoryObservation,
                        pendingPhysicalHandoffAfterCommandTick);
                }
            }

            hasFreshPhysicalDelta = IsFreshMouseDelta(
                physicalDelta,
                options.StrafeReleaseDelay);
            hasFreshHardwarePacket = hasHardwarePacket && hasFreshPhysicalDelta;
            var horizontalIntentX = physicalDelta.HorizontalIntentX;
            if (!usesAdaptiveMemory)
            {
                physicalSteeringIntent.Reset();
                physicalDirection = hasFreshPhysicalDelta && horizontalIntentX <= -options.StrafeDeadZone
                    ? MovementKeys.Left
                    : hasFreshPhysicalDelta && horizontalIntentX >= options.StrafeDeadZone
                        ? MovementKeys.Right
                        : MovementKeys.None;
            }
            else
            {
                // Feed the latest signed run rather than only net X. A left/right
                // reversal can cancel to zero between two 2 ms engine drains.
                physicalDirection = physicalSteeringIntent.Observe(
                    physicalDelta,
                    hasFreshPhysicalDelta,
                    options.StrafeDeadZone,
                    now);
            }
        }

        var nowTimestamp = Stopwatch.GetTimestamp();
        var hasCurrentMovementObservation = usesAdaptiveMemory &&
                                            memoryObservation.IsSupported &&
                                            memoryObservation.IsValid &&
                                            memoryObservation.MovementTelemetry is not null;
        if (hasCurrentMovementObservation &&
            memoryObservation.MovementTelemetry is { } movementTelemetry &&
            memoryObservation.Timestamp != lastProcessedMemoryObservationTimestamp)
        {
            // Handoff chỉ được khóa bằng snapshot đọc SAU raw packet cuối. Raw view
            // yaw là hướng mới user vừa đặt; velocity heading được giữ như sai số
            // course ban đầu để controller kéo trajectory vào centerline đó.
            if (physicalDirection == MovementKeys.None &&
                pendingPhysicalHandoffAfterTimestamp > 0 &&
                CanAcceptPhysicalHandoffObservation(
                    memoryObservation,
                    Math.Max(pendingPhysicalHandoffAfterTimestamp, lastPhysicalMouseTimestamp),
                    pendingPhysicalHandoffAfterCommandTick,
                    Max(options.StrafeReleaseDelay, MinimumPhysicalHandoffQuietPeriod)) &&
                !IsVisualObservationStale(memoryObservation, options.MaximumVisualAge) &&
                TryResolvePhysicalHandoffRoute(movementTelemetry, out var handoffRouteHeading))
            {
                adaptiveMemoryController.ResetForPhysicalHandoff(
                    handoffRouteHeading,
                    movementTelemetry.ViewYawDegrees);
                pendingPhysicalHandoffAfterTimestamp = 0;
                pendingPhysicalHandoffAfterCommandTick = -1;
            }

            lastProcessedMemoryObservationTimestamp = memoryObservation.Timestamp;
            filteredMemoryTelemetry = memoryTelemetryFilter.Observe(
                movementTelemetry,
                memoryObservation.Timestamp,
                nowTimestamp);
            if (IsAdaptiveGroundSample(filteredMemoryTelemetry))
            {
                // Reset controller state at contact, nhưng giữ nguyên planner và
                // input hiện tại; tick estimator của filter vẫn được bảo toàn.
                adaptiveMemoryController.ResetForGroundContact(preserveBoundedRouteArc: true);
                adaptiveMemoryDecision = default;
                if (filteredMemoryTelemetry.ShouldRebase &&
                    phase is not (StraightComboPhase.Arming or StraightComboPhase.ResumingAutomatic))
                {
                    nextMouseAt = Min(nextMouseAt, now);
                }
            }
            else if (!filteredMemoryTelemetry.IsReady)
            {
                // Không mang integral/hysteresis cũ qua một mẫu bị filter loại.
                adaptiveMemoryController.ResetForTelemetryGap();
                adaptiveMemoryDecision = default;
            }
        }
        else if (!hasCurrentMovementObservation)
        {
            // Không reset filter chỉ vì reader chưa hoàn tất sample kế tiếp hoặc
            // observation vừa quá tuổi. Reset lặp trên cùng timestamp khiến warm-up
            // không bao giờ đủ mẫu và khóa option 2 ở FILTER STALE vĩnh viễn.
            adaptiveMemoryController.ResetForTelemetryGap();
            adaptiveMemoryDecision = default;
        }

        // A filtered sample from before the final raw packet may still be Ready.
        // Keep the filter history warm across physical steering, but never let
        // the controller consume it until a post-handoff read window has passed
        // the timestamp/tick fence and established the new route anchor.
        var isWaitingForPhysicalHandoffAnchor = usesAdaptiveMemory &&
                                                pendingPhysicalHandoffAfterTimestamp > 0;
        var controllerTelemetry = hasCurrentMovementObservation &&
                                  !isWaitingForPhysicalHandoffAnchor
            ? filteredMemoryTelemetry
            : filteredMemoryTelemetry with { IsReady = false };
        if (!usesAdaptiveMemory || !controllerTelemetry.IsReady)
        {
            isMemoryFeedbackActive = false;
        }

        var obstacleHorizontalSpeed = memoryObservation.HasMovementTelemetry
            ? memoryObservation.HorizontalSpeed
            : filteredMemoryTelemetry.SampleTimestamp > 0
                ? filteredMemoryTelemetry.HorizontalSpeed
                : 0d;
        // Geometry is only an advisory observer while a real raw-input packet owns
        // this engine tick, and throughout the neutral physical-handoff window. In
        // particular, a below-dead-zone packet must not let the geometry controller
        // inject an A/D + mouse step, and a pending memory route anchor must never
        // sample yaw that geometry changed after the user's final packet.
        var blocksMapObstacleActuation = hasFreshHardwarePacket ||
                                         IsPhysicalSteeringPhase(phase) ||
                                         phase == StraightComboPhase.ResumingAutomatic ||
                                         isWaitingForPhysicalHandoffAnchor;
        if (physicalDirection != MovementKeys.None || blocksMapObstacleActuation)
        {
            mapObstacleDecision = mapObstacleController.Decide(
                planner.PeekNextStep(),
                filteredMapObstacleObservation,
                obstacleHorizontalSpeed,
                physicalOverride: true,
                options.UseSideObstacleAvoidance,
                options.UseLowHeadroomAvoidance);
        }

        // Raw mouse vẫn có ưu tiên tuyệt đối về actuation sau khi qua hand-off fence.
        if (options.StraightComboMouseSteeringEnabled)
        {
            if (physicalDirection != MovementKeys.None)
            {
                pendingPhysicalHandoffAfterTimestamp = 0;
                pendingPhysicalHandoffAfterCommandTick = -1;
                if (!IsPhysicalSteeringPhase(phase))
                {
                    // Không trả OffsetX về camera bằng một mouse MOVE ngược. Hướng
                    // hiện tại (bao gồm phần cung đang dở và thao tác của người chơi)
                    // trở thành mốc 0 mới để tránh cú snap khi giành quyền điều khiển.
                    planner.RebaseAtCurrentView();
                    adaptiveMemoryController.Reset();
                    // A real directional takeover establishes its own route baseline,
                    // so any earlier geometry-owned offset is already accounted for.
                    // Clear that controller state to avoid a redundant rebase edge
                    // after the user releases the mouse again.
                    mapObstacleController.Reset();
                    // Keep the physical-override decision for this one engine tick.
                    // It owns neither A/D nor mouse, but its low-headroom Space guard
                    // must survive the controller-state reset at first takeover.
                    adaptiveMemoryDecision = default;
                    syntheticMouseOffsetX = 0;
                    isMemoryFeedbackActive = false;
                }

                lastPhysicalSteeringAt = now;
                phase = physicalDirection == MovementKeys.Left
                    ? StraightComboPhase.PhysicalSteeringLeft
                    : StraightComboPhase.PhysicalSteeringRight;
                return TrySetMovement(physicalDirection, ref movementKeys);
            }

            if (IsPhysicalSteeringPhase(phase))
            {
                if (now - lastPhysicalSteeringAt < options.StrafeReleaseDelay)
                {
                    // Giữ A/D cuối cùng giữa các raw packet của cùng một cú rê.
                    return true;
                }

                // Chuột đã thật sự dừng: nhả A/D, lấy raw yaw cuối làm baseline.
                var lastPhysicalDirection = phase == StraightComboPhase.PhysicalSteeringLeft
                    ? MovementKeys.Left
                    : MovementKeys.Right;
                if (usesAdaptiveMemory)
                {
                    // Filter vẫn quan sát liên tục trong lúc user rẽ, nên không xóa
                    // EMA/tick cadence đúng lúc trao quyền. Controller transient và
                    // read-window fence đủ để một snapshot cũ không thể trở thành
                    // route; giữ filter warm tránh chuỗi WARMING-UP/STALE vô hạn.
                    planner.RebaseAfterPhysicalSteering(lastPhysicalDirection);
                    adaptiveMemoryController.ResetForPendingPhysicalHandoff();
                    pendingPhysicalHandoffAfterTimestamp = Math.Max(1, lastPhysicalMouseTimestamp);
                    pendingPhysicalHandoffAfterCommandTick = ResolveCommandTickFence(
                        memoryObservation,
                        fallback: -1);
                }
                else
                {
                    planner.RebaseAfterPhysicalSteering(lastPhysicalDirection);
                    adaptiveMemoryController.Reset();
                }
                adaptiveMemoryDecision = default;
                syntheticMouseOffsetX = 0;
                isMemoryFeedbackActive = false;
                nextMouseAt = now + options.StraightComboResumeDelay;
                phase = StraightComboPhase.ResumingAutomatic;
                return TrySetMovement(MovementKeys.None, ref movementKeys);
            }
        }

        if (now < nextMouseAt)
        {
            return true;
        }

        if (usesAdaptiveMemory &&
            pendingPhysicalHandoffAfterTimestamp > 0 &&
            HasPhysicalHandoffTimedOut(
                pendingPhysicalHandoffAfterTimestamp,
                nowTimestamp,
                options.StrafeReleaseDelay + MaximumPhysicalHandoffWait))
        {
            // Reader attach/gap must not turn option 2 into a permanent neutral
            // state. The planner was rebased at physical release, so after a
            // bounded wait it is safe to resume the unchanged legacy A/D+mouse
            // path. A later Ready sample may capture a fresh adaptive route again.
            adaptiveMemoryController.Reset();
            adaptiveMemoryDecision = default;
            pendingPhysicalHandoffAfterTimestamp = 0;
            pendingPhysicalHandoffAfterCommandTick = -1;
            isMemoryFeedbackActive = false;
        }

        if (usesAdaptiveMemory &&
            phase == StraightComboPhase.ResumingAutomatic &&
            pendingPhysicalHandoffAfterTimestamp == 0)
        {
            // Commit one explicit neutral handoff step after the post-raw route
            // anchor is accepted (or the bounded wait expires). This makes the
            // ownership boundary deterministic: no newly aggressive S-arc can
            // share the same scheduled step that ends physical steering.
            phase = StraightComboPhase.RouteAligning;
            nextMouseAt = now + options.StraightComboMouseStepInterval;
            // A neutral ownership fence changes only the held A/D state. The
            // Windows combined-step sender deliberately rejects a zero mouse
            // delta, because sending a zero relative move is not an input
            // stroke. Keep the fence on the movement-only path so a valid
            // physical handoff can never terminate the whole combo session.
            var acceptedNeutralHandoff = TrySetMovement(
                MovementKeys.None,
                ref movementKeys);
            if (acceptedNeutralHandoff)
            {
                movementKeys = MovementKeys.None;
            }

            return acceptedNeutralHandoff;
        }

        var step = planner.PeekNextStep();
        if (!blocksMapObstacleActuation)
        {
            mapObstacleDecision = mapObstacleController.Decide(
                step,
                filteredMapObstacleObservation,
                obstacleHorizontalSpeed,
                physicalOverride: false,
                options.UseSideObstacleAvoidance,
                options.UseLowHeadroomAvoidance);
        }
        var mapAvoidanceOwnsActuation = mapObstacleDecision.OwnsActuation;
        if (mapObstacleDecision.RequiresPlannerRebase)
        {
            // Geometry đã lái camera ra khỏi cycle nominal. Nhận raw view hiện tại
            // làm baseline mới trước khi trả quyền cho planner/adaptive; decision
            // one-shot này vẫn phát neutral nên không có cú snap bù offset cũ.
            planner.RebaseAtCurrentView();
            adaptiveMemoryController.Reset();
            adaptiveMemoryDecision = default;
            syntheticMouseOffsetX = 0;
            isMemoryFeedbackActive = false;
            pendingPhysicalHandoffAfterTimestamp = 0;
            pendingPhysicalHandoffAfterCommandTick = -1;
        }

        if (usesAdaptiveMemory &&
            controllerTelemetry.Phase is GameMovementTelemetryPhase.GroundContact or
                GameMovementTelemetryPhase.Grounded &&
            !mapAvoidanceOwnsActuation)
        {
            // Ground dwell không được consume planner step. Geometry protection
            // vẫn được tính trước nhánh này để low-headroom có thể giữ Space ngay
            // tại mép cửa và một lane né đang latch không bị cắt giữa chừng.
            return TrySetMovement(MovementKeys.None, ref movementKeys);
        }

        if (mapAvoidanceOwnsActuation)
        {
            step = mapObstacleDecision.AdjustedStep;
            adaptiveMemoryController.ResetForTelemetryGap();
            adaptiveMemoryDecision = default;
            isMemoryFeedbackActive = false;
        }
        else if (usesAdaptiveMemory &&
            adaptiveMemoryController.TryCorrect(
                step,
                controllerTelemetry,
                nowTimestamp,
                syntheticMouseOffsetX,
                out var adaptiveStep))
        {
            step = adaptiveStep;
            isMemoryFeedbackActive = true;
            if (adaptiveMemoryController.LastDecision.RequiresPlannerRebase)
            {
                // A teleport/respawn invalidates both the world-space route anchor
                // and the planner's accumulated synthetic-count baseline. The
                // controller deliberately emitted a neutral step for this tick;
                // adopt the current raw view before any new A/D+mouse pair.
                planner.RebaseAtCurrentView();
                syntheticMouseOffsetX = 0;
                pendingPhysicalHandoffAfterTimestamp = 0;
                pendingPhysicalHandoffAfterCommandTick = -1;
            }
        }
        else if (usesAdaptiveMemory)
        {
            // Nếu adaptive đã đổi count ở đầu cycle rồi telemetry rớt đúng cuối
            // cycle, raw planner step không đủ để đóng actual yaw. Fallback vẫn
            // dùng số offset đã thực sự phát để bù phần correction còn lại.
            double? recoveryYaw = null;
            if (memoryObservation.IsSupported &&
                memoryObservation.IsValid &&
                memoryObservation.MovementTelemetry is { } rawMovement &&
                !IsVisualObservationStale(memoryObservation, options.MaximumVisualAge) &&
                double.IsFinite(rawMovement.ViewYawDegrees))
            {
                recoveryYaw = rawMovement.ViewYawDegrees;
            }

            step = adaptiveMemoryController.RecoverBoundedRoute(
                step,
                syntheticMouseOffsetX,
                recoveryYaw,
                recoveryYaw.HasValue ? memoryObservation.Timestamp : 0);
            isMemoryFeedbackActive = false;
        }

        adaptiveMemoryDecision = adaptiveMemoryController.LastDecision;
        var freezePlanner = mapObstacleDecision.PreventsPlannerConsumption ||
                            (usesAdaptiveMemory &&
                             ShouldFreezeAdaptivePlanner(
                                 adaptiveMemoryDecision.Status,
                                 step.Movement));

        var accepted = step.MouseDeltaX == 0
            ? TrySetMovement(step.Movement, ref movementKeys)
            : _straightComboSender.TryApplyStep(step.Movement, step.MouseDeltaX);
        if (!accepted)
        {
            return false;
        }

        movementKeys = step.Movement;
        phase = step.Phase;
        syntheticMouseOffsetX = checked(syntheticMouseOffsetX + step.MouseDeltaX);
        if (!freezePlanner)
        {
            planner.CommitNextStep();
        }

        if (!freezePlanner && step.CompletesCycle)
        {
            cycleCount++;
            // Không được xóa giả số dư. Controller memory đóng actual count về 0;
            // nếu một invariant bị phá, giữ nguyên số thật để cycle sau tiếp tục
            // bù và để overlay không báo sai rằng camera đã trở lại centerline.
        }

        nextMouseAt += options.StraightComboMouseStepInterval;
        if (nextMouseAt <= now)
        {
            // Scheduler trễ chỉ làm chậm quỹ đạo; không replay mouse MOVE thành burst.
            nextMouseAt = now + options.StraightComboMouseStepInterval;
        }

        return true;
    }

    private static bool IsPhysicalSteeringPhase(StraightComboPhase phase) =>
        phase is StraightComboPhase.PhysicalSteeringLeft or StraightComboPhase.PhysicalSteeringRight;

    internal static bool ShouldFreezeAdaptivePlanner(
        AdaptiveMemoryStrafeStatus status,
        MovementKeys movement) =>
        status is AdaptiveMemoryStrafeStatus.WaitingForHandoffAnchor or
            AdaptiveMemoryStrafeStatus.YawOnlyRecovery or
            AdaptiveMemoryStrafeStatus.StaleRouteHold or
            AdaptiveMemoryStrafeStatus.WaitingForFreshTick ||
        (status == AdaptiveMemoryStrafeStatus.Applied && movement == MovementKeys.None);

    /// <summary>
    /// RPM can poll the same command tick more than once. A duplicate taken while
    /// the pawn is still grounded reports Status=Duplicate but keeps Phase=Grounded;
    /// it is still part of the coherent landing fence and must never be treated as
    /// a generic telemetry gap that clears the retained S-arc.
    /// </summary>
    internal static bool IsAdaptiveGroundSample(in FilteredGameMovementTelemetry telemetry) =>
        telemetry.ShouldRebase ||
        telemetry.Status == GameMovementTelemetryFilterStatus.Grounded ||
        telemetry.Phase is GameMovementTelemetryPhase.GroundContact or
            GameMovementTelemetryPhase.Grounded;

    private static bool HasPhysicalHandoffTimedOut(
        long fenceTimestamp,
        long nowTimestamp,
        TimeSpan maximumWait)
    {
        if (fenceTimestamp <= 0 ||
            nowTimestamp < fenceTimestamp ||
            maximumWait <= TimeSpan.Zero)
        {
            return false;
        }

        return Stopwatch.GetElapsedTime(fenceTimestamp, nowTimestamp) >= maximumWait;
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

    internal static bool TryResolvePhysicalHandoffRoute(
        in GameMovementTelemetry telemetry,
        out double routeHeadingDegrees)
    {
        routeHeadingDegrees = telemetry.ViewYawDegrees;
        return double.IsFinite(routeHeadingDegrees);
    }

    internal static bool CanAcceptPhysicalHandoffObservation(
        VisualLandingObservation observation,
        long rawInputFenceTimestamp,
        int commandTickFence,
        TimeSpan minimumQuietPeriod)
    {
        ArgumentNullException.ThrowIfNull(observation);
        if (rawInputFenceTimestamp <= 0 ||
            minimumQuietPeriod < TimeSpan.Zero ||
            !observation.IsSupported ||
            !observation.IsValid ||
            !observation.HasMovementTelemetry ||
            !observation.HasReadWindow ||
            observation.ReadStartTimestamp <= rawInputFenceTimestamp)
        {
            return false;
        }

        var quietBeforeRead = Stopwatch.GetElapsedTime(
            rawInputFenceTimestamp,
            observation.ReadStartTimestamp);
        if (quietBeforeRead < minimumQuietPeriod)
        {
            return false;
        }

        if (commandTickFence < 0)
        {
            return true;
        }

        return observation.CommandTick is int commandTick &&
               commandTick >= 0 &&
               commandTick > commandTickFence;
    }

    private static int ResolveCommandTickFence(
        VisualLandingObservation observation,
        int fallback) =>
        observation.CommandTick is int commandTick && commandTick >= 0
            ? commandTick
            : fallback;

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

    internal static bool CanRephaseMemoryCombo(
        VisualLandingObservation observation,
        bool isMemoryFeedbackActive,
        TimeSpan maximumAge) =>
        isMemoryFeedbackActive &&
        observation.IsSupported &&
        observation.IsValid &&
        observation.IsContactLikely &&
        observation.HasMovementTelemetry &&
        observation.Timestamp > 0 &&
        !IsVisualObservationStale(observation, maximumAge);

    private static MemoryFeedbackState ResolveMemoryFeedbackState(
        BunnyHopOptions options,
        VisualLandingObservation observation,
        in FilteredGameMovementTelemetry telemetry,
        in AdaptiveMemoryStrafeDecision decision,
        StraightComboPhase phase,
        bool isMemoryFeedbackActive) =>
        ResolveMemoryFeedbackState(
            options.StraightComboControlMode,
            options.StrafeMode,
            observation,
            telemetry,
            decision,
            phase,
            isMemoryFeedbackActive);

    private static MemoryFeedbackState ResolveMemoryFeedbackState(
        StraightComboControlMode controlMode,
        BunnyHopStrafeMode strafeMode,
        VisualLandingObservation observation,
        in FilteredGameMovementTelemetry telemetry,
        in AdaptiveMemoryStrafeDecision decision,
        StraightComboPhase phase,
        bool isMemoryFeedbackActive)
    {
        if (controlMode != StraightComboControlMode.MemoryFeedback ||
            strafeMode != BunnyHopStrafeMode.AutomaticStraightLine)
        {
            return MemoryFeedbackState.Disabled;
        }

        if (IsPhysicalSteeringPhase(phase))
        {
            return MemoryFeedbackState.PhysicalOverride;
        }

        if (telemetry.Status is GameMovementTelemetryFilterStatus.GroundContact or
            GameMovementTelemetryFilterStatus.Grounded)
        {
            return MemoryFeedbackState.LandingSynchronized;
        }

        if (decision.Status == AdaptiveMemoryStrafeStatus.WaitingForHandoffAnchor)
        {
            return MemoryFeedbackState.WaitingForHandoffAnchor;
        }

        if (decision.Status == AdaptiveMemoryStrafeStatus.YawOnlyRecovery)
        {
            return MemoryFeedbackState.YawOnlyRecovery;
        }

        if (decision.Status == AdaptiveMemoryStrafeStatus.StaleRouteHold)
        {
            return MemoryFeedbackState.StaleHold;
        }

        if (decision.Status == AdaptiveMemoryStrafeStatus.LegacyRouteFallback)
        {
            // The complete legacy A/D+mouse pair is actively running, so this is
            // a deliberate liveness fallback rather than another filter warm-up.
            return MemoryFeedbackState.SafetyFallback;
        }

        if (isMemoryFeedbackActive)
        {
            return MemoryFeedbackState.Active;
        }

        if (!observation.IsSupported || !observation.IsValid || !observation.HasMovementTelemetry)
        {
            return MemoryFeedbackState.WaitingForTelemetry;
        }

        if (telemetry.Status is GameMovementTelemetryFilterStatus.None or
            GameMovementTelemetryFilterStatus.WarmingUp or
            GameMovementTelemetryFilterStatus.GapReset or
            GameMovementTelemetryFilterStatus.CommandTickGap or
            GameMovementTelemetryFilterStatus.JumpBoundary ||
            (telemetry.Status == GameMovementTelemetryFilterStatus.Duplicate && !telemetry.IsReady) ||
            (telemetry.IsReady &&
             decision.Status is AdaptiveMemoryStrafeStatus.Inactive or
                 AdaptiveMemoryStrafeStatus.TelemetryNotReady))
        {
            return MemoryFeedbackState.Filtering;
        }

        return MemoryFeedbackState.SafetyFallback;
    }

    private static async Task<MemoryAnalysisResult> CompleteVisualAnalysisAsync(
        Task<MemoryAnalysisResult> analysisTask)
    {
        try
        {
            return await analysisTask.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new MemoryAnalysisResult(
                Generation: -1,
                VisualLandingObservation.Unknown(
                    Stopwatch.GetTimestamp(),
                    isSupported: true,
                    isValid: false,
                    "analysis-exception"),
                MapObstacleObservation.Unknown(
                    Stopwatch.GetTimestamp(),
                    isSupported: true,
                    diagnosticCode: "analysis-exception"));
        }
    }

    private static async Task ObserveDetachedVisualAnalysisAsync(
        Task<MemoryAnalysisResult> analysisTask)
    {
        try
        {
            _ = await analysisTask.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Generation cũ đã bị vô hiệu hóa; chỉ observe fault để bảo vệ process.
        }
    }

    private MemoryAnalysisResult AnalyzeLanding(
        long generation,
        bool usesMapGeometry,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return new MemoryAnalysisResult(
                generation,
                VisualLandingObservation.Unknown(
                    Stopwatch.GetTimestamp(),
                    isSupported: true,
                    isValid: false,
                    "analysis-cancelled"),
                MapObstacleObservation.Unknown(
                    Stopwatch.GetTimestamp(),
                    isSupported: true,
                    diagnosticCode: "analysis-cancelled"));
        }

        var observation = _visualLandingEstimator.Analyze(generation);
        MapObstacleObservation mapObservation;
        if (!usesMapGeometry)
        {
            mapObservation = MapObstacleObservation.Unknown(
                observation.Timestamp,
                isSupported: true,
                diagnosticCode: "disabled");
        }
        else if (observation.MovementTelemetry is not { } movementTelemetry)
        {
            mapObservation = MapObstacleObservation.Unknown(
                observation.Timestamp,
                isSupported: observation.IsSupported,
                diagnosticCode: "position-wait");
        }
        else
        {
            try
            {
                mapObservation = _mapObstacleEstimator.Analyze(movementTelemetry, generation);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                mapObservation = MapObstacleObservation.Unknown(
                    Stopwatch.GetTimestamp(),
                    isSupported: true,
                    diagnosticCode: "geometry-exception");
            }
        }

        if (!cancellationToken.IsCancellationRequested)
        {
            return new MemoryAnalysisResult(generation, observation, mapObservation);
        }

        return new MemoryAnalysisResult(
            generation,
            VisualLandingObservation.Unknown(
                Stopwatch.GetTimestamp(),
                isSupported: observation.IsSupported,
                isValid: false,
                "analysis-cancelled"),
            MapObstacleObservation.Unknown(
                Stopwatch.GetTimestamp(),
                isSupported: mapObservation.IsSupported,
                diagnosticCode: "analysis-cancelled",
                currentMapName: mapObservation.CurrentMapName));
    }

    private readonly record struct MemoryAnalysisResult(
        long Generation,
        VisualLandingObservation Observation,
        MapObstacleObservation MapObstacleObservation);

    private static TimeSpan Max(TimeSpan left, TimeSpan right) => left >= right ? left : right;

    private static TimeSpan Min(TimeSpan left, TimeSpan right) => left <= right ? left : right;

    private static string MessageFor(
        BunnyHopPhase phase,
        BunnyHopOptions options,
        bool isForwardKeyDown,
        bool requiresStraightComboRearm) => phase switch
        {
            BunnyHopPhase.WaitingForGame => "Đang chờ cửa sổ Counter-Strike 2 ở foreground.",
            BunnyHopPhase.Ready => "Sẵn sàng — giữ phím kích hoạt để bunny hop.",
            BunnyHopPhase.Paused when requiresStraightComboRearm =>
                "Auto combo đã khóa sau khi mất focus — hãy nhả rồi giữ lại phím kích hoạt.",
            BunnyHopPhase.Active when options.StrafeMode == BunnyHopStrafeMode.AutomaticStraightLine && isForwardKeyDown =>
                "Đang phát Space lấy đà — hãy thả W để bắt đầu combo A/D + chuột tự động.",
            BunnyHopPhase.Active when options.StrafeMode == BunnyHopStrafeMode.AutomaticStraightLine &&
                                      options.StraightComboControlMode == StraightComboControlMode.MemoryFeedback =>
                "Đang chạy Auto Combo adaptive A/D + mouse từ telemetry memory đã lọc; tự fallback đúng quỹ đạo cũ khi mẫu chưa đủ an toàn.",
            BunnyHopPhase.Active when options.StrafeMode == BunnyHopStrafeMode.AutomaticStraightLine && options.UseVisualLandingEstimate =>
                "Đang chạy combo đường thẳng Space + A/D + chuột và căn nhịp từ trạng thái on-ground.",
            BunnyHopPhase.Active when options.StrafeMode == BunnyHopStrafeMode.AutomaticStraightLine =>
                "Đang chạy combo đường thẳng Space + A/D + chuột tự động.",
            BunnyHopPhase.Active when options.StrafeMode == BunnyHopStrafeMode.FollowPhysicalMouse && isForwardKeyDown =>
                "Đang phát Space — hãy thả W để auto-strafe ghép A/D theo chuột.",
            BunnyHopPhase.Active when options.StrafeMode == BunnyHopStrafeMode.FollowPhysicalMouse && options.UseVisualLandingEstimate =>
                "Đang phát Space, ghép A/D theo chuột và đọc trạng thái tiếp đất từ memory game.",
            BunnyHopPhase.Active when options.StrafeMode == BunnyHopStrafeMode.FollowPhysicalMouse =>
                "Đang phát Space và ghép A/D theo hướng chuột.",
            BunnyHopPhase.Active when options.UseVisualLandingEstimate => "Đang phát Space và đọc trạng thái tiếp đất từ memory game.",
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
        BunnyHopStrafeMode strafeMode,
        StraightComboPhase straightComboPhase,
        int syntheticMouseOffsetX,
        long straightComboCycleCount,
        bool requiresStraightComboRearm,
        StraightComboControlMode straightComboControlMode,
        bool isMemoryFeedbackActive,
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
            strafeMode,
            straightComboPhase,
            syntheticMouseOffsetX,
            straightComboCycleCount,
            requiresStraightComboRearm,
            visualObservation,
            "Windows đã từ chối mô phỏng input. Nếu CS2 chạy bằng quyền quản trị, hãy mở tool cùng quyền rồi thử lại.",
            straightComboControlMode,
            isMemoryFeedbackActive);

    private static void Report(
        IProgress<BunnyHopUpdate> progress,
        BunnyHopPhase phase,
        long jumpCount,
        long adaptiveJumpCount,
        bool isActivationKeyDown,
        bool isCs2Foreground,
        bool isForwardKeyDown,
        MovementKeys movementKeys,
        BunnyHopStrafeMode strafeMode,
        StraightComboPhase straightComboPhase,
        int syntheticMouseOffsetX,
        long straightComboCycleCount,
        bool requiresStraightComboRearm,
        VisualLandingObservation visualObservation,
        string? message,
        StraightComboControlMode straightComboControlMode = StraightComboControlMode.PredictedTrajectory,
        bool isMemoryFeedbackActive = false,
        FilteredGameMovementTelemetry filteredMemoryTelemetry = default,
        AdaptiveMemoryStrafeDecision adaptiveMemoryDecision = default,
        MapObstacleObservation? mapObstacleObservation = null,
        FilteredMapObstacleObservation filteredMapObstacleObservation = default,
        MapObstacleAvoidanceDecision mapObstacleDecision = default)
    {
        var hasFilteredSample = filteredMemoryTelemetry.SampleTimestamp > 0;
        var rawMovement = visualObservation.MovementTelemetry;
        var velocityX = hasFilteredSample
            ? filteredMemoryTelemetry.VelocityX
            : rawMovement?.VelocityX ?? 0d;
        var velocityY = hasFilteredSample
            ? filteredMemoryTelemetry.VelocityY
            : rawMovement?.VelocityY ?? 0d;
        var viewYawDegrees = hasFilteredSample
            ? filteredMemoryTelemetry.ViewYawDegrees
            : rawMovement?.ViewYawDegrees ?? 0d;
        var velocityHeadingDegrees = hasFilteredSample
            ? filteredMemoryTelemetry.VelocityHeadingDegrees
            : rawMovement?.VelocityHeadingDegrees ?? 0d;
        var headingErrorDegrees = NormalizeTelemetryDegrees(
            velocityHeadingDegrees - viewYawDegrees);
        var hasRawEnvironment = rawMovement?.HasEnvironmentTelemetry == true;
        var hasRawStamina = rawMovement?.Stamina.HasValue == true;
        var hasRawTerrain = rawMovement?.GroundSlopeDegrees.HasValue == true &&
                            rawMovement?.SurfaceFriction.HasValue == true;

        progress.Report(new BunnyHopUpdate
        {
            Phase = phase,
            JumpCount = jumpCount,
            AdaptiveJumpCount = adaptiveJumpCount,
            IsActivationKeyDown = isActivationKeyDown,
            IsCs2Foreground = isCs2Foreground,
            IsForwardKeyDown = isForwardKeyDown,
            MovementKeys = movementKeys,
            StrafeMode = strafeMode,
            StraightComboPhase = straightComboPhase,
            SyntheticMouseOffsetX = syntheticMouseOffsetX,
            StraightComboCycleCount = straightComboCycleCount,
            RequiresStraightComboRearm = requiresStraightComboRearm,
            StraightComboControlMode = straightComboControlMode,
            IsMemoryFeedbackActive = isMemoryFeedbackActive,
            MemoryFeedbackState = ResolveMemoryFeedbackState(
                straightComboControlMode,
                strafeMode,
                visualObservation,
                filteredMemoryTelemetry,
                adaptiveMemoryDecision,
                straightComboPhase,
                isMemoryFeedbackActive),
            MemoryFilterStatus = filteredMemoryTelemetry.Status switch
            {
                GameMovementTelemetryFilterStatus.None => string.Empty,
                GameMovementTelemetryFilterStatus.Duplicate when filteredMemoryTelemetry.IsReady =>
                    GameMovementTelemetryFilterStatus.Ready.ToString(),
                _ => filteredMemoryTelemetry.Status.ToString(),
            },
            MemoryControllerStatus = adaptiveMemoryDecision.Status == AdaptiveMemoryStrafeStatus.Inactive
                ? string.Empty
                : adaptiveMemoryDecision.Status.ToString(),
            IsMemoryTelemetryValid = visualObservation.IsSupported &&
                                     visualObservation.IsValid &&
                                     visualObservation.HasMovementTelemetry,
            MemoryTelemetryTimestamp = visualObservation.Timestamp,
            MemoryHorizontalSpeed = filteredMemoryTelemetry.SampleTimestamp > 0
                ? filteredMemoryTelemetry.HorizontalSpeed
                : visualObservation.HasMovementTelemetry
                    ? visualObservation.HorizontalSpeed
                    : 0d,
            MemoryVerticalVelocity = filteredMemoryTelemetry.SampleTimestamp > 0
                ? filteredMemoryTelemetry.VelocityZ
                : visualObservation.HasMovementTelemetry
                    ? visualObservation.VelocityZ
                    : 0d,
            MemoryVelocityX = velocityX,
            MemoryVelocityY = velocityY,
            MemoryViewYawDegrees = viewYawDegrees,
            MemoryVelocityHeadingDegrees = velocityHeadingDegrees,
            MemoryHeadingErrorDegrees = headingErrorDegrees,
            MemoryTelemetryConfidence = hasFilteredSample
                ? filteredMemoryTelemetry.Confidence
                : rawMovement.HasValue && visualObservation.IsSupported && visualObservation.IsValid
                    ? 1d
                    : 0d,
            MemoryTickConfidence = filteredMemoryTelemetry.UsesExactCommandTick
                ? filteredMemoryTelemetry.TickConfidence
                : rawMovement?.CommandTick.HasValue == true
                    ? 1d
                    : 0d,
            MemoryRouteErrorDegrees = adaptiveMemoryDecision.RouteErrorDegrees,
            MemoryViewRouteErrorDegrees = adaptiveMemoryDecision.ViewRouteErrorDegrees,
            MemoryMouseDeltaX = adaptiveMemoryDecision.MouseDeltaX,
            IsMemoryTickSynchronized = filteredMemoryTelemetry.UsesExactCommandTick ||
                                       rawMovement?.CommandTick.HasValue == true,
            HasMemoryEnvironmentTelemetry = filteredMemoryTelemetry.HasEnvironmentTelemetry ||
                                            hasRawEnvironment,
            HasMemoryTerrainTelemetry = filteredMemoryTelemetry.HasTerrainTelemetry || hasRawTerrain,
            HasMemoryStaminaTelemetry = filteredMemoryTelemetry.HasStaminaTelemetry || hasRawStamina,
            MemoryStamina = filteredMemoryTelemetry.HasStaminaTelemetry
                ? filteredMemoryTelemetry.Stamina
                : rawMovement?.Stamina,
            MemoryGroundSlopeDegrees = filteredMemoryTelemetry.HasTerrainTelemetry
                ? filteredMemoryTelemetry.GroundSlopeDegrees
                : rawMovement?.GroundSlopeDegrees,
            MemorySurfaceFriction = filteredMemoryTelemetry.HasTerrainTelemetry
                ? filteredMemoryTelemetry.SurfaceFriction
                : rawMovement?.SurfaceFriction,
            MemoryCommandTick = filteredMemoryTelemetry.UsesExactCommandTick
                ? filteredMemoryTelemetry.CommandTick
                : rawMovement?.CommandTick,
            IsMapGeometrySupported = mapObstacleObservation?.IsSupported == true,
            IsMapGeometryValid = filteredMapObstacleObservation.IsReady,
            MapGeometryDiagnosticCode = filteredMapObstacleObservation.DiagnosticCode ??
                                        mapObstacleObservation?.DiagnosticCode ??
                                        string.Empty,
            CurrentMapName = filteredMapObstacleObservation.CurrentMapName ??
                             mapObstacleObservation?.CurrentMapName ??
                             string.Empty,
            LeftObstacleClearance = filteredMapObstacleObservation.IsReady
                ? filteredMapObstacleObservation.LeftClearance
                : 0d,
            RightObstacleClearance = filteredMapObstacleObservation.IsReady
                ? filteredMapObstacleObservation.RightClearance
                : 0d,
            ForwardObstacleClearance = filteredMapObstacleObservation.IsReady
                ? filteredMapObstacleObservation.ForwardClearance
                : 0d,
            OverheadObstacleClearance = filteredMapObstacleObservation.IsReady
                ? filteredMapObstacleObservation.OverheadClearance
                : 0d,
            SideObstacleAvoidanceState = mapObstacleDecision.SideState,
            LowHeadroomAvoidanceState = mapObstacleDecision.LowHeadroomState,
            VisualLandingState = visualObservation.State,
            VisualConfidence = visualObservation.Confidence,
            IsVisualLandingSupported = visualObservation.IsSupported,
            IsVisualLandingSignalValid = visualObservation.IsValid,
            Message = message,
        });
    }

    private static double NormalizeTelemetryDegrees(double value)
    {
        if (!double.IsFinite(value))
        {
            return 0d;
        }

        var normalized = Math.IEEERemainder(value, 360d);
        return normalized == -180d ? 180d : normalized;
    }

    private sealed class ContinuousMemoryProgress(IProgress<BunnyHopUpdate> inner)
        : IProgress<BunnyHopUpdate>
    {
        public void Report(BunnyHopUpdate value)
        {
            ArgumentNullException.ThrowIfNull(value);
            inner.Report(value with
            {
                IsMemoryTelemetryMonitorActive = value.Phase is not
                    (BunnyHopPhase.Stopped or BunnyHopPhase.Failed),
            });
        }
    }

    private sealed class PhysicalSteeringIntentFilter
    {
        private static readonly TimeSpan IntentWindow = TimeSpan.FromMilliseconds(40);

        private long _accumulatedX;
        private TimeSpan _lastMovementAt = TimeSpan.MinValue;

        internal MovementKeys Observe(
            in MouseDelta delta,
            bool hasFreshDelta,
            int configuredDeadZone,
            TimeSpan now)
        {
            if (_lastMovementAt != TimeSpan.MinValue && now - _lastMovementAt > IntentWindow)
            {
                Reset();
            }

            if (!hasFreshDelta)
            {
                return MovementKeys.None;
            }

            var horizontalIntentX = delta.HorizontalIntentX;
            if (horizontalIntentX == 0)
            {
                _lastMovementAt = now;
                return MovementKeys.None;
            }

            if (_accumulatedX != 0 && Math.Sign(_accumulatedX) != Math.Sign(horizontalIntentX))
            {
                _accumulatedX = 0;
            }

            _accumulatedX = Math.Clamp(_accumulatedX + horizontalIntentX, -1_024L, 1_024L);
            _lastMovementAt = now;
            var confirmationThreshold = Math.Max(configuredDeadZone, 4);
            if (Math.Abs(_accumulatedX) < confirmationThreshold)
            {
                return MovementKeys.None;
            }

            var direction = _accumulatedX < 0
                ? MovementKeys.Left
                : MovementKeys.Right;
            Reset();
            return direction;
        }

        internal void Reset()
        {
            _accumulatedX = 0;
            _lastMovementAt = TimeSpan.MinValue;
        }
    }

    private sealed class NullMovementInputSender : IStraightComboInputSender
    {
        public static NullMovementInputSender Instance { get; } = new();

        public bool TrySet(MovementKeys desired) => true;

        public bool TryApplyStep(MovementKeys desired, int horizontalMouseDelta) => true;

        public void ReleaseAll()
        {
        }
    }

    private sealed class UnsupportedStraightComboInputSender(IMovementInputSender movementSender)
        : IStraightComboInputSender
    {
        public bool TrySet(MovementKeys desired) => movementSender.TrySet(desired);

        public bool TryApplyStep(MovementKeys desired, int horizontalMouseDelta) => false;

        public void ReleaseAll() => movementSender.ReleaseAll();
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
