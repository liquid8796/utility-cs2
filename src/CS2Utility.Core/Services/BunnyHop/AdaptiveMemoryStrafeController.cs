using System.Diagnostics;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services.BunnyHop;

internal enum AdaptiveMemoryStrafeStatus
{
    Inactive,
    Applied,
    TelemetryNotReady,
    TelemetryStale,
    TelemetryRegression,
    ConfidenceTooLow,
    KinematicsOutOfRange,
    HeadingErrorTooLarge,
    NoPositiveGain,
    WaitingForFreshTick,
    WaitingForHandoffAnchor,
    YawOnlyRecovery,
    StaleRouteHold,
    LegacyRouteFallback,
}

internal readonly record struct AdaptiveMemoryStrafeDecision
{
    internal AdaptiveMemoryStrafeStatus Status { get; init; }

    internal MovementKeys SelectedMovement { get; init; }

    internal int MouseDeltaX { get; init; }

    internal double HeadingErrorDegrees { get; init; }

    internal double ExpectedLeftSpeedSquaredGain { get; init; }

    internal double ExpectedRightSpeedSquaredGain { get; init; }

    internal double AppliedGain { get; init; }

    internal double ConfidenceWeight { get; init; }

    internal double EnvironmentGainScale { get; init; }

    internal double SideSwitchThreshold { get; init; }

    internal double PhysicsTickScale { get; init; }

    internal double RouteHeadingDegrees { get; init; }

    internal double RouteErrorDegrees { get; init; }

    internal double ViewRouteErrorDegrees { get; init; }
}

/// <summary>
/// Controller bounded-route đặt sau MomentumStrafePlanner. Nó dùng state đã lọc
/// để chọn A/D theo vật lý Source thật, khóa velocity vào centerline cố định và
/// điều chỉnh mouse bằng feed-forward + PI-D. Khi camera chưa vào positive-gain
/// cone, nó nhả A/D và chỉ căn yaw; count/yaw-rate và yaw corridor luôn bị chặn.
/// Mọi telemetry không chắc chắn trả false để caller recenter/fallback an toàn.
/// </summary>
internal sealed class AdaptiveMemoryStrafeController
{
    private const double DefaultMinimumHorizontalSpeed = 80d;
    private const double DefaultMaximumHorizontalSpeed = 5_000d;
    private const double DefaultMaximumHeadingErrorDegrees = 60d;
    private const double DefaultMinimumConfidence = 0.62d;
    private const double DefaultWishSpeed = 250d;
    private const double DefaultAirSpeedCap = 30d;
    private const double DefaultAirAcceleration = 12d;
    private const double DefaultSurfaceFriction = 1d;
    private const double DefaultSwitchGainThreshold = 16d;
    private const int DefaultMinimumSideHoldSteps = 3;
    private const double RouteHeadingDeadZoneDegrees = 0.35d;
    private const double MinimumRouteCenteringToleranceDegrees = 0.03d;
    private const double MaximumRouteCenteringToleranceDegrees = 0.15d;
    private const double MinimumRouteImprovementDegrees = 0.02d;
    private const double MinimumUsefulGain = 0.01d;
    private const double MaximumRouteYawLeadDegrees = 10d;
    private const double MinimumRouteImpulseDegrees = 0.35d;
    private const double MaximumRouteImpulseDegrees = 1.5d;
    private const double RouteCorrectionGain = 0.6d;
    private const double RouteSafetyTubeDegrees = 1d;
    private const double MaximumRecoveryObservationIntervalSeconds = 0.25d;

    private readonly double _mouseDegreesPerCount;
    private readonly double _routeCenteringToleranceDegrees;
    private readonly double _stepSeconds;
    private readonly int _configuredMaximumMouseStep;
    private readonly double _maximumYawDegreesPerSecond;
    private readonly int _maximumDeliveredMouseStep;
    private readonly int _maximumMouseStepSlew;
    private readonly TimeSpan _maximumSampleAge;
    private readonly double _minimumHorizontalSpeed;
    private readonly double _maximumHorizontalSpeed;
    private readonly double _maximumHeadingErrorDegrees;
    private readonly double _minimumConfidence;
    private readonly double _airSpeedCap;
    private readonly double _accelerationBudget;
    private readonly double _nominalPhysicsTickSeconds;
    private readonly double _switchGainThreshold;
    private readonly int _minimumSideHoldSteps;

    private long _lastTelemetryTimestamp;
    private int _currentSide;
    private int _stepsOnCurrentSide;
    private int _lastMouseDeltaX;
    private double _integratedHeadingError;
    private bool _hasRouteHeading;
    private double _routeHeadingDegrees;
    private bool _awaitingRouteHeading;
    private bool _routeImpulseActive;
    private bool _legacyRouteFallbackActive;
    private bool _legacyRouteFallbackEligible;
    private bool _legacyRouteFallbackRequiresAlignment;
    private int _lastActuatedSide;
    private long _lastRecoveryObservationTimestamp;
    private int _lastActuatedCommandTick = -1;
    private MovementKeys _lastCommandedMovement;

    internal AdaptiveMemoryStrafeController(
        double sensitivity,
        TimeSpan stepInterval,
        int maximumMouseStep,
        double maximumYawDegreesPerSecond,
        TimeSpan maximumSampleAge,
        double minimumConfidence = DefaultMinimumConfidence,
        double minimumHorizontalSpeed = DefaultMinimumHorizontalSpeed,
        double maximumHorizontalSpeed = DefaultMaximumHorizontalSpeed,
        double maximumHeadingErrorDegrees = DefaultMaximumHeadingErrorDegrees,
        double wishSpeed = DefaultWishSpeed,
        double airSpeedCap = DefaultAirSpeedCap,
        double airAcceleration = DefaultAirAcceleration,
        double surfaceFriction = DefaultSurfaceFriction,
        TimeSpan? physicsInterval = null,
        double switchGainThreshold = DefaultSwitchGainThreshold,
        int minimumSideHoldSteps = DefaultMinimumSideHoldSteps)
    {
        if (!double.IsFinite(sensitivity) || sensitivity is < 0.5d or > 4d)
        {
            throw new ArgumentOutOfRangeException(nameof(sensitivity));
        }

        if (stepInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(stepInterval));
        }

        if (maximumMouseStep is < 1 or > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumMouseStep));
        }

        ValidateFinitePositive(maximumYawDegreesPerSecond, nameof(maximumYawDegreesPerSecond));
        if (maximumSampleAge <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumSampleAge));
        }

        if (!double.IsFinite(minimumConfidence) || minimumConfidence is < 0d or > 1d)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumConfidence));
        }

        ValidateFinitePositive(minimumHorizontalSpeed, nameof(minimumHorizontalSpeed));
        ValidateFinitePositive(maximumHorizontalSpeed, nameof(maximumHorizontalSpeed));
        ValidateFinitePositive(maximumHeadingErrorDegrees, nameof(maximumHeadingErrorDegrees));
        ValidateFinitePositive(wishSpeed, nameof(wishSpeed));
        ValidateFinitePositive(airSpeedCap, nameof(airSpeedCap));
        ValidateFinitePositive(airAcceleration, nameof(airAcceleration));
        ValidateFinitePositive(surfaceFriction, nameof(surfaceFriction));
        ValidateFinitePositive(switchGainThreshold, nameof(switchGainThreshold));
        if (maximumHorizontalSpeed <= minimumHorizontalSpeed)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumHorizontalSpeed));
        }

        if (minimumSideHoldSteps is < 1 or > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumSideHoldSteps));
        }

        var resolvedPhysicsInterval = physicsInterval ?? MomentumStrafePlanner.DefaultPhysicsInterval;
        if (resolvedPhysicsInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(physicsInterval));
        }

        _mouseDegreesPerCount = sensitivity * MomentumStrafePlanner.DefaultMouseYawDegreesPerCount;
        // A route is centered only when no representable mouse count can bring
        // raw yaw materially closer. The small floor absorbs live view-yaw noise;
        // the half-count term keeps the rule correct across sensitivity 0.5-4.
        _routeCenteringToleranceDegrees = Math.Min(
            MaximumRouteCenteringToleranceDegrees,
            Math.Max(
                MinimumRouteCenteringToleranceDegrees,
                (_mouseDegreesPerCount * 0.5d) + 0.000_001d));
        _stepSeconds = stepInterval.TotalSeconds;
        _configuredMaximumMouseStep = maximumMouseStep;
        _maximumYawDegreesPerSecond = maximumYawDegreesPerSecond;
        var rateLimitedStep = checked((int)Math.Floor(
            maximumYawDegreesPerSecond * _stepSeconds / _mouseDegreesPerCount));
        if (rateLimitedStep < 1)
        {
            throw new ArgumentException(
                "Yaw-rate cap quá thấp để phát một raw mouse count.",
                nameof(maximumYawDegreesPerSecond));
        }

        _maximumDeliveredMouseStep = Math.Min(maximumMouseStep, rateLimitedStep);
        _maximumMouseStepSlew = Math.Max(1, (_maximumDeliveredMouseStep + 2) / 3);
        _maximumSampleAge = maximumSampleAge;
        _minimumHorizontalSpeed = minimumHorizontalSpeed;
        _maximumHorizontalSpeed = maximumHorizontalSpeed;
        _maximumHeadingErrorDegrees = maximumHeadingErrorDegrees;
        _minimumConfidence = minimumConfidence;
        _airSpeedCap = airSpeedCap;
        _nominalPhysicsTickSeconds = resolvedPhysicsInterval.TotalSeconds;
        _accelerationBudget = airAcceleration * wishSpeed * resolvedPhysicsInterval.TotalSeconds * surfaceFriction;
        _switchGainThreshold = switchGainThreshold;
        _minimumSideHoldSteps = minimumSideHoldSteps;
    }

    internal AdaptiveMemoryStrafeDecision LastDecision { get; private set; }

    internal bool TryCorrect(
        in MomentumStrafeStep planned,
        in FilteredGameMovementTelemetry telemetry,
        long nowTimestamp,
        out MomentumStrafeStep corrected) =>
        TryCorrectCore(
            planned,
            telemetry,
            nowTimestamp,
            deliveredCycleOffsetX: planned.OffsetX - planned.MouseDeltaX,
            enforceBoundedRoute: false,
            out corrected);

    internal bool TryCorrect(
        in MomentumStrafeStep planned,
        in FilteredGameMovementTelemetry telemetry,
        long nowTimestamp,
        int deliveredCycleOffsetX,
        out MomentumStrafeStep corrected) =>
        TryCorrectCore(
            planned,
            telemetry,
            nowTimestamp,
            deliveredCycleOffsetX,
            enforceBoundedRoute: true,
            out corrected);

    private bool TryCorrectCore(
        in MomentumStrafeStep planned,
        in FilteredGameMovementTelemetry telemetry,
        long nowTimestamp,
        int deliveredCycleOffsetX,
        bool enforceBoundedRoute,
        out MomentumStrafeStep corrected)
    {
        corrected = planned;
        if (!telemetry.IsReady ||
            telemetry.Phase is GameMovementTelemetryPhase.GroundContact or GameMovementTelemetryPhase.Grounded ||
            telemetry.VerticalPhase == GameMovementVerticalPhase.Grounded ||
            telemetry.IsOnGround == true)
        {
            return Fail(AdaptiveMemoryStrafeStatus.TelemetryNotReady, planned.Movement);
        }

        if (telemetry.SampleTimestamp <= 0 ||
            nowTimestamp < telemetry.SampleTimestamp ||
            Elapsed(telemetry.SampleTimestamp, nowTimestamp) > _maximumSampleAge)
        {
            return Fail(AdaptiveMemoryStrafeStatus.TelemetryStale, planned.Movement);
        }

        if (_lastTelemetryTimestamp > 0 && telemetry.SampleTimestamp < _lastTelemetryTimestamp)
        {
            return Fail(AdaptiveMemoryStrafeStatus.TelemetryRegression, planned.Movement);
        }

        if (enforceBoundedRoute &&
            _lastTelemetryTimestamp > 0 &&
            ((telemetry.UsesExactCommandTick &&
              telemetry.CommandTick >= 0 &&
              telemetry.CommandTick == _lastActuatedCommandTick) ||
             (!telemetry.UsesExactCommandTick &&
              telemetry.SampleTimestamp == _lastTelemetryTimestamp)))
        {
            return HoldForFreshTick(planned, out corrected);
        }

        if (!double.IsFinite(telemetry.Confidence) || telemetry.Confidence < _minimumConfidence)
        {
            return Fail(AdaptiveMemoryStrafeStatus.ConfidenceTooLow, planned.Movement);
        }

        var plannedSide = SideFor(planned.Movement);
        var speed = telemetry.PredictedHorizontalSpeed;
        var viewYaw = telemetry.PredictedViewYawDegrees;
        var observedViewYaw = telemetry.RawViewYawDegrees ?? telemetry.ViewYawDegrees;
        var velocityHeading = telemetry.PredictedVelocityHeadingDegrees;
        if (plannedSide == 0 ||
            !double.IsFinite(speed) ||
            !double.IsFinite(viewYaw) ||
            !double.IsFinite(observedViewYaw) ||
            !double.IsFinite(velocityHeading) ||
            !double.IsFinite(telemetry.ViewYawRateDegreesPerSecond) ||
            !double.IsFinite(telemetry.HeadingRateDegreesPerSecond) ||
            !double.IsFinite(telemetry.TickConfidence) ||
            telemetry.PredictionHorizon < TimeSpan.Zero ||
            telemetry.PredictionHorizon > _maximumSampleAge ||
            speed < _minimumHorizontalSpeed ||
            speed > _maximumHorizontalSpeed)
        {
            return Fail(AdaptiveMemoryStrafeStatus.KinematicsOutOfRange, planned.Movement);
        }

        var environmentGainScale = EnvironmentGainScale(telemetry);
        var reportedPhysicsTickSeconds = telemetry.EstimatedPhysicsTickInterval.TotalSeconds;
        var physicsTickScale = double.IsFinite(reportedPhysicsTickSeconds) && reportedPhysicsTickSeconds > 0d
            ? Math.Clamp(reportedPhysicsTickSeconds / _nominalPhysicsTickSeconds, 0.4d, 2.5d)
            : 1d;
        var maximumDeliveredMouseStep = _maximumDeliveredMouseStep;
        var resumedAfterNonExactTelemetryGap = false;
        if (enforceBoundedRoute &&
            telemetry.UsesExactCommandTick &&
            double.IsFinite(reportedPhysicsTickSeconds) &&
            reportedPhysicsTickSeconds > 0d)
        {
            // Exact-tick mode chỉ actuate một lần cho mỗi command tick. Scale count
            // cap theo chính tick đó để yaw-rate thực vẫn bằng cấu hình 48 deg/s,
            // thay vì vô tình chậm đi ~4 lần so với planner 4 ms.
            var exactTickLimit = checked((int)Math.Floor(
                _maximumYawDegreesPerSecond * reportedPhysicsTickSeconds / _mouseDegreesPerCount));
            maximumDeliveredMouseStep = Math.Clamp(
                exactTickLimit,
                1,
                _configuredMaximumMouseStep);
        }
        else if (enforceBoundedRoute &&
                 !telemetry.UsesExactCommandTick &&
                 _lastRecoveryObservationTimestamp > 0 &&
                 telemetry.SampleTimestamp > _lastRecoveryObservationTimestamp)
        {
            // CMD=-1 means one actuation is allowed only when a new Stopwatch
            // sample arrives. A fixed 4 ms cap then under-steers by 8-30x at a
            // real 32-120 ms RPM cadence. Preserve the configured yaw-rate by
            // deriving count/slew limits from that measured fresh-sample dt;
            // the first sample after reset remains on the conservative step cap.
            var observedSeconds = Elapsed(
                _lastRecoveryObservationTimestamp,
                telemetry.SampleTimestamp).TotalSeconds;
            if (double.IsFinite(observedSeconds) && observedSeconds > 0d)
            {
                var boundedSeconds = Math.Clamp(
                    observedSeconds,
                    _stepSeconds,
                    MaximumRecoveryObservationIntervalSeconds);
                var nonExactTickLimit = checked((int)Math.Floor(
                    _maximumYawDegreesPerSecond * boundedSeconds / _mouseDegreesPerCount));
                maximumDeliveredMouseStep = Math.Clamp(
                    nonExactTickLimit,
                    1,
                    _configuredMaximumMouseStep);
                resumedAfterNonExactTelemetryGap = _lastTelemetryTimestamp == 0;
            }
        }

        var maximumMouseStepSlew = resumedAfterNonExactTelemetryGap
            ? maximumDeliveredMouseStep
            : Math.Max(1, (maximumDeliveredMouseStep + 2) / 3);
        var accelerationBudget = _accelerationBudget * physicsTickScale * environmentGainScale;
        var sideSwitchThreshold = _switchGainThreshold * Math.Clamp(
            1d / environmentGainScale,
            0.75d,
            1.75d);
        if (telemetry.WasSurfing)
        {
            sideSwitchThreshold *= 1.35d;
        }

        // Planner dùng frame mirrored để trajectory cố định khép kín, còn memory
        // trả yaw/velocity thật của Source. Trong frame thật: A/Left là wish yaw
        // +90°, D/Right là -90°. Trộn hai convention là nguyên nhân adaptive chọn
        // đúng side trên mô hình nhưng sai A/D trong game sau physical handoff.
        var leftPhysicsSide = enforceBoundedRoute ? 1 : -1;
        var rightPhysicsSide = -leftPhysicsSide;
        var leftGain = ExpectedSpeedSquaredGain(
            speed,
            viewYaw,
            velocityHeading,
            leftPhysicsSide,
            accelerationBudget);
        var rightGain = ExpectedSpeedSquaredGain(
            speed,
            viewYaw,
            velocityHeading,
            rightPhysicsSide,
            accelerationBudget);
        var routeHeading = 0d;
        var routeError = 0d;
        var viewRouteError = 0d;
        var leftRouteError = 0d;
        var rightRouteError = 0d;
        var forceRouteAlignment = false;
        int selectedSide;
        if (enforceBoundedRoute && !forceRouteAlignment)
        {
            // Capture từ yaw của sample thật, không dùng predicted yaw. Handoff có
            // neutral window nên offset thường bằng 0 tại đây; nếu memory warm-up
            // muộn, phần count đã phát vẫn tái dựng được centerline.
            if (!_hasRouteHeading)
            {
                _routeHeadingDegrees = NormalizeDegrees(
                    observedViewYaw + (deliveredCycleOffsetX * _mouseDegreesPerCount));
                _hasRouteHeading = true;
                _awaitingRouteHeading = false;
                _routeImpulseActive = Math.Abs(NormalizeDegrees(
                    observedViewYaw - _routeHeadingDegrees)) > _routeCenteringToleranceDegrees;
            }

            routeHeading = _routeHeadingDegrees;
            routeError = NormalizeDegrees(velocityHeading - routeHeading);
            viewRouteError = NormalizeDegrees(observedViewYaw - routeHeading);
            leftRouteError = PredictRouteErrorDegrees(
                speed,
                viewYaw,
                velocityHeading,
                routeHeading,
                leftPhysicsSide,
                accelerationBudget);
            rightRouteError = PredictRouteErrorDegrees(
                speed,
                viewYaw,
                velocityHeading,
                routeHeading,
                rightPhysicsSide,
                accelerationBudget);
            // Khi velocity đã quay về route nhưng camera còn nằm ở lead angle,
            // chọn side theo gain hiện tại tạo một equilibrium một phía: gain của
            // side cũ ~= 0, side đối diện nhìn từ camera cũ âm, nên mouse không bao
            // giờ đảo. Trung hòa A/D và đóng camera về raw route trước khi mở cung
            // kế tiếp phá hẳn trạng thái kẹt này.
            if (_routeImpulseActive &&
                Math.Abs(routeError) <= RouteSafetyTubeDegrees &&
                Math.Abs(viewRouteError) <= _routeCenteringToleranceDegrees)
            {
                _routeImpulseActive = false;
            }

            // Chỉ đóng camera sau khi một A/D impulse thật sự đã được phát. Nếu
            // force ngay khi route error đang gần 0, controller sẽ kéo yaw vài
            // count rồi lập tức kéo ngược trước khi camera kịp vào positive-gain
            // cone; kết quả là mouse ping-pong nhưng A/D luôn None.
            forceRouteAlignment = _routeImpulseActive &&
                                  Math.Abs(routeError) <= RouteSafetyTubeDegrees &&
                                  Math.Abs(viewRouteError) > _routeCenteringToleranceDegrees;
            var preferredRouteSide = _lastActuatedSide == 0
                ? plannedSide
                : -_lastActuatedSide;
            selectedSide = forceRouteAlignment
                ? (_currentSide != 0 ? _currentSide : plannedSide)
                : SelectRouteSide(
                    preferredRouteSide,
                    leftGain,
                    rightGain,
                    sideSwitchThreshold,
                    routeError,
                    leftRouteError,
                    rightRouteError);
        }
        else
        {
            // Overload planner-only giữ nguyên semantics cũ: tối đa predicted
            // Source-air gain. Route lock chỉ là cơ chế opt-in của memory mode.
            selectedSide = SelectGainSide(
                plannedSide,
                leftGain,
                rightGain,
                sideSwitchThreshold);
        }
        var selectedGain = selectedSide < 0 ? leftGain : rightGain;
        if (!double.IsFinite(selectedGain) ||
            (!enforceBoundedRoute && !(selectedGain > 0d)))
        {
            return Fail(
                AdaptiveMemoryStrafeStatus.NoPositiveGain,
                planned.Movement,
                leftGain: leftGain,
                rightGain: rightGain);
        }

        var targetProjection = Math.Max(_airSpeedCap - accelerationBudget, 0d);
        if (enforceBoundedRoute)
        {
            // Full 30 u/s lateral impulse tạo limit-cycle khoảng 5–7 độ ở speed
            // gameplay. Gain scheduling theo course error giữ impulse nhỏ gần
            // centerline nhưng vẫn dương, rồi tăng dần khi cần recovery lớn.
            var desiredImpulseDegrees = Math.Clamp(
                Math.Abs(routeError) * RouteCorrectionGain,
                MinimumRouteImpulseDegrees,
                MaximumRouteImpulseDegrees);
            var desiredAppliedAcceleration = Math.Clamp(
                speed * Math.Tan(DegreesToRadians(desiredImpulseDegrees)),
                0.25d,
                Math.Min(accelerationBudget, _airSpeedCap));
            targetProjection = Math.Max(
                _airSpeedCap - desiredAppliedAcceleration,
                0d);
        }

        var optimalProjection = Math.Clamp(
            targetProjection,
            0d,
            Math.Min(_airSpeedCap, speed));
        var optimalLead = RadiansToDegrees(Math.Asin(Math.Clamp(optimalProjection / speed, -1d, 1d)));
        var selectedPhysicsSide = enforceBoundedRoute
            ? -selectedSide
            : selectedSide;
        var unconstrainedTargetYaw = velocityHeading - (selectedPhysicsSide * optimalLead);
        var targetYaw = unconstrainedTargetYaw;
        if (enforceBoundedRoute)
        {
            // Trong recovery, camera phải được phép đi theo velocity để A/D tạo
            // positive air gain và kéo course về route. Ép về planner extremum/0
            // mỗi cycle làm wish direction quay ra sau velocity và tụt về air cap.
            // Hard corridor cố định ngăn yaw lead biến thành circle-strafe.
            targetYaw = forceRouteAlignment
                ? routeHeading
                : routeHeading + Math.Clamp(
                    NormalizeDegrees(unconstrainedTargetYaw - routeHeading),
                    -MaximumRouteYawLeadDegrees,
                    MaximumRouteYawLeadDegrees);
        }
        // During route-only alignment the raw yaw is the authoritative current
        // camera angle. Using the filtered/predicted yaw here can replay several
        // stale degrees after a physical handoff and overshoot the new centerline.
        var controlViewYaw = forceRouteAlignment ? observedViewYaw : viewYaw;
        var headingError = NormalizeDegrees(targetYaw - controlViewYaw);
        if (Math.Abs(headingError) > _maximumHeadingErrorDegrees)
        {
            return Fail(
                AdaptiveMemoryStrafeStatus.HeadingErrorTooLarge,
                planned.Movement,
                headingError,
                leftGain,
                rightGain);
        }

        var confidenceWeight = Math.Clamp(
            (telemetry.Confidence - _minimumConfidence) / Math.Max(0.000_001d, 1d - _minimumConfidence),
            0d,
            1d);
        var tickWeight = 0.85d + (0.15d * Math.Clamp(telemetry.TickConfidence, 0d, 1d));
        var speedGain = Math.Clamp(250d / speed, 0.42d, 1.08d);
        var proportionalGain = Math.Clamp(
            (0.32d + (0.30d * confidenceWeight)) *
            tickWeight *
            speedGain *
            environmentGainScale *
            Math.Clamp(Math.Sqrt(physicsTickScale), 0.8d, 1.2d),
            0.16d,
            0.78d);
        var derivativeSeconds = 0.006d + (0.006d * confidenceWeight);
        var relativeRate = Math.Clamp(
            telemetry.HeadingRateDegreesPerSecond - telemetry.ViewYawRateDegreesPerSecond,
            -720d,
            720d);
        _integratedHeadingError = Math.Clamp(
            _integratedHeadingError + (headingError * _stepSeconds),
            -1.5d,
            1.5d);

        // PredictedViewYaw/PredictedVelocityHeading đã được filter extrapolate tới
        // biên actuation. Cộng HeadingRate*dt và derivative lần nữa có thể đảo dấu
        // lệnh (đã tái hiện live bằng HR=-300 deg/s). Route mode chỉ feedback trên
        // predicted error; overload planner-only giữ semantics PID cũ.
        var desiredViewDeltaDegrees = enforceBoundedRoute
            ? (proportionalGain * headingError) + (0.20d * _integratedHeadingError)
            : (telemetry.HeadingRateDegreesPerSecond * _stepSeconds) +
              (proportionalGain * headingError) +
              (derivativeSeconds * relativeRate) +
              (0.35d * _integratedHeadingError);
        var adaptiveCounts = checked((int)Math.Round(
            -desiredViewDeltaDegrees / _mouseDegreesPerCount,
            MidpointRounding.AwayFromZero));
        adaptiveCounts = Math.Clamp(adaptiveCounts, -maximumDeliveredMouseStep, maximumDeliveredMouseStep);

        var blendWeight = 0.55d + (0.45d * confidenceWeight);
        var plannedCounts = !forceRouteAlignment && plannedSide == selectedSide
            ? planned.MouseDeltaX
            : 0;
        var candidate = checked((int)Math.Round(
            (plannedCounts * (1d - blendWeight)) + (adaptiveCounts * blendWeight),
            MidpointRounding.AwayFromZero));
        candidate = Math.Clamp(candidate, -maximumDeliveredMouseStep, maximumDeliveredMouseStep);

        var isSideSwitchStep = !forceRouteAlignment &&
                               _currentSide != 0 &&
                               selectedSide != _currentSide;
        if (isSideSwitchStep)
        {
            // Một bước neutral khi đảo phe tránh đổi dấu raw mouse tức thời.
            candidate = 0;
            _integratedHeadingError = 0d;
            _lastMouseDeltaX = 0;
        }
        else
        {
            candidate = Math.Clamp(
                candidate,
                _lastMouseDeltaX - maximumMouseStepSlew,
                _lastMouseDeltaX + maximumMouseStepSlew);
        }

        if (!enforceBoundedRoute)
        {
            candidate = selectedSide < 0
                ? Math.Clamp(candidate, -maximumDeliveredMouseStep, 0)
                : Math.Clamp(candidate, 0, maximumDeliveredMouseStep);
        }

        if (enforceBoundedRoute)
        {
            ConstrainRouteCorridor(
                routeHeading,
                observedViewYaw,
                maximumDeliveredMouseStep,
                ref candidate);
        }

        var movement = forceRouteAlignment
            ? MovementKeys.None
            : selectedSide < 0 ? MovementKeys.Left : MovementKeys.Right;
        if (enforceBoundedRoute)
        {
            var prospectiveViewYaw = NormalizeDegrees(
                viewYaw - (candidate * _mouseDegreesPerCount));
            var prospectiveGain = ExpectedSpeedSquaredGain(
                speed,
                prospectiveViewYaw,
                velocityHeading,
                selectedPhysicsSide,
                accelerationBudget);
            var prospectiveRouteError = PredictRouteErrorDegrees(
                speed,
                prospectiveViewYaw,
                velocityHeading,
                routeHeading,
                selectedPhysicsSide,
                accelerationBudget);
            var routeMagnitude = Math.Abs(routeError);
            var prospectiveMagnitude = Math.Abs(prospectiveRouteError);
            var isSafe = routeMagnitude >= RouteHeadingDeadZoneDegrees
                ? prospectiveGain > MinimumUsefulGain &&
                  prospectiveMagnitude <= routeMagnitude - MinimumRouteImprovementDegrees
                : prospectiveGain > MinimumUsefulGain &&
                  prospectiveMagnitude <= RouteSafetyTubeDegrees;
            if (!isSafe)
            {
                // Rotate camera into a feasible positive-gain correction angle
                // without pressing A/D. This keeps speed/course invariant while
                // acquiring the yaw lead needed after a physical turn.
                movement = MovementKeys.None;
            }
        }

        var shouldKeepLegacyFallback = enforceBoundedRoute &&
                                       _legacyRouteFallbackActive &&
                                       movement == MovementKeys.None;
        var shouldLatchNoProgressFallback = enforceBoundedRoute &&
                                            _legacyRouteFallbackEligible &&
                                            _legacyRouteFallbackRequiresAlignment &&
                                            movement == MovementKeys.None &&
                                            Math.Abs(viewRouteError) <=
                                                _routeCenteringToleranceDegrees;
        if (shouldKeepLegacyFallback || shouldLatchNoProgressFallback)
        {
            // A valid filtered sample may still be only an acquisition/recenter
            // step. Do not let that neutral result interrupt the complete legacy
            // A/D+mouse pair already latched after handoff. Returning false lets
            // the caller use RecoverBoundedRoute for this same observation.
            _legacyRouteFallbackActive = true;
            LastDecision = new AdaptiveMemoryStrafeDecision
            {
                Status = AdaptiveMemoryStrafeStatus.LegacyRouteFallback,
                SelectedMovement = planned.Movement,
                MouseDeltaX = planned.MouseDeltaX,
                RouteHeadingDegrees = routeHeading,
                RouteErrorDegrees = routeError,
                ViewRouteErrorDegrees = viewRouteError,
            };
            return false;
        }

        if (forceRouteAlignment)
        {
            _currentSide = 0;
            _stepsOnCurrentSide = 0;
        }
        else if (isSideSwitchStep)
        {
            // Neutral step commits the pending side. Nếu giữ _currentSide cũ,
            // mỗi tick sau lại bị xem là "lần đầu đổi side" và mouse=0 mãi mãi.
            _currentSide = selectedSide;
            _stepsOnCurrentSide = 0;
        }
        else if (movement != MovementKeys.None && _currentSide == selectedSide)
        {
            _stepsOnCurrentSide = Math.Min(int.MaxValue, _stepsOnCurrentSide + 1);
        }
        else if (movement != MovementKeys.None)
        {
            _currentSide = selectedSide;
            _stepsOnCurrentSide = 1;
        }

        if (enforceBoundedRoute && movement != MovementKeys.None)
        {
            _routeImpulseActive = true;
            _lastActuatedSide = selectedSide;
        }

        // A successful adaptive decision owns the route again. Until this point
        // the post-physical fallback may deliberately keep the legacy A/D+mouse
        // pair alive while the telemetry filter is warming up.
        if (movement != MovementKeys.None)
        {
            _legacyRouteFallbackActive = false;
        }

        _lastMouseDeltaX = candidate;
        _lastTelemetryTimestamp = telemetry.SampleTimestamp;
        _lastRecoveryObservationTimestamp = telemetry.SampleTimestamp;
        _lastActuatedCommandTick = telemetry.UsesExactCommandTick
            ? telemetry.CommandTick
            : -1;
        _lastCommandedMovement = movement;
        corrected = planned with
        {
            Movement = movement,
            MouseDeltaX = candidate,
            Phase = movement switch
            {
                MovementKeys.Left => StraightComboPhase.LeftArc,
                MovementKeys.Right => StraightComboPhase.RightArc,
                _ => StraightComboPhase.RouteAligning,
            },
        };
        LastDecision = new AdaptiveMemoryStrafeDecision
        {
            Status = AdaptiveMemoryStrafeStatus.Applied,
            SelectedMovement = movement,
            MouseDeltaX = candidate,
            HeadingErrorDegrees = headingError,
            ExpectedLeftSpeedSquaredGain = leftGain,
            ExpectedRightSpeedSquaredGain = rightGain,
            AppliedGain = proportionalGain,
            ConfidenceWeight = confidenceWeight,
            EnvironmentGainScale = environmentGainScale,
            SideSwitchThreshold = sideSwitchThreshold,
            PhysicsTickScale = physicsTickScale,
            RouteHeadingDegrees = routeHeading,
            RouteErrorDegrees = routeError,
            ViewRouteErrorDegrees = viewRouteError,
        };
        return true;
    }

    internal void Reset()
    {
        ResetTransientState();
        _hasRouteHeading = false;
        _routeHeadingDegrees = 0d;
        _awaitingRouteHeading = false;
        _routeImpulseActive = false;
        _legacyRouteFallbackActive = false;
        _legacyRouteFallbackEligible = false;
        _legacyRouteFallbackRequiresAlignment = false;
        _lastActuatedSide = 0;
        _lastRecoveryObservationTimestamp = 0;
    }

    /// <summary>
    /// Sau khi user ngừng rê chuột, raw view yaw cuối là route mới. Chụp trực
    /// tiếp giá trị memory này trước khi planner phát count giúp loại EMA lag và
    /// không suy route từ số SendInput mới chỉ được Windows nhận.
    /// </summary>
    internal void ResetForPhysicalHandoff(double rawRouteHeadingDegrees) =>
        ResetForPhysicalHandoff(rawRouteHeadingDegrees, rawRouteHeadingDegrees);

    internal void ResetForPhysicalHandoff(
        double rawRouteHeadingDegrees,
        double rawViewYawDegrees)
    {
        if (!double.IsFinite(rawRouteHeadingDegrees) || !double.IsFinite(rawViewYawDegrees))
        {
            ResetForPendingPhysicalHandoff();
            return;
        }

        ResetTransientState();
        _routeHeadingDegrees = NormalizeDegrees(rawRouteHeadingDegrees);
        _hasRouteHeading = true;
        _awaitingRouteHeading = false;
        _routeImpulseActive = Math.Abs(NormalizeDegrees(
            rawViewYawDegrees - _routeHeadingDegrees)) > _routeCenteringToleranceDegrees;
        _legacyRouteFallbackActive = false;
        _legacyRouteFallbackEligible = true;
        _legacyRouteFallbackRequiresAlignment = _routeImpulseActive;
        _lastActuatedSide = 0;
        _lastRecoveryObservationTimestamp = 0;
    }

    /// <summary>
    /// Physical input vừa kết thúc nhưng memory chưa trả snapshot mới hơn raw
    /// packet cuối. Trong trạng thái này tuyệt đối không replay planner cũ; giữ
    /// neutral cho tới khi engine khóa được route từ một sample hậu-handoff.
    /// </summary>
    internal void ResetForPendingPhysicalHandoff()
    {
        ResetTransientState();
        _hasRouteHeading = false;
        _routeHeadingDegrees = 0d;
        _awaitingRouteHeading = true;
        _routeImpulseActive = false;
        _legacyRouteFallbackActive = false;
        _legacyRouteFallbackEligible = false;
        _legacyRouteFallbackRequiresAlignment = false;
        _lastActuatedSide = 0;
        _lastRecoveryObservationTimestamp = 0;
    }

    /// <summary>
    /// Mất một sample hoặc chạm đất chỉ được xóa PI-D/hysteresis. Centerline đã
    /// chụp lúc hand-off phải sống qua toàn bộ chuỗi hop; nếu chụp lại từ yaw
    /// hiện tại sau mỗi gap, một sai số nhỏ sẽ trở thành hướng thẳng mới và tích
    /// lũy thành drift trái/phải.
    /// </summary>
    internal void ResetForTelemetryGap() => ResetTransientState();

    private void ResetTransientState()
    {
        _lastTelemetryTimestamp = 0;
        _currentSide = 0;
        _stepsOnCurrentSide = 0;
        _lastMouseDeltaX = 0;
        _integratedHeadingError = 0d;
        _lastActuatedCommandTick = -1;
        _lastCommandedMovement = MovementKeys.None;
        LastDecision = default;
    }

    /// <summary>
    /// Contact chỉ xóa state PI-D/A-D. Tick synchronization nằm trong telemetry
    /// filter và được giữ lại; bước hợp lệ đầu tiên sau warm-up không bị ép neutral.
    /// </summary>
    internal void ResetForGroundContact() => ResetTransientState();

    /// <summary>
    /// Planner fallback vẫn phải bảo toàn invariant đóng vòng của các correction
    /// đã phát trước đó. Đặc biệt, telemetry có thể hết hạn ngay đúng closing step.
    /// </summary>
    internal MomentumStrafeStep RecoverBoundedRoute(
        in MomentumStrafeStep planned,
        int deliveredCycleOffsetX) =>
        RecoverBoundedRoute(
            planned,
            deliveredCycleOffsetX,
            rawViewYawDegrees: null,
            observationTimestamp: 0);

    internal MomentumStrafeStep RecoverBoundedRoute(
        in MomentumStrafeStep planned,
        int deliveredCycleOffsetX,
        double? rawViewYawDegrees,
        long observationTimestamp)
    {
        if (_awaitingRouteHeading)
        {
            LastDecision = new AdaptiveMemoryStrafeDecision
            {
                Status = AdaptiveMemoryStrafeStatus.WaitingForHandoffAnchor,
                SelectedMovement = MovementKeys.None,
            };
            return planned with
            {
                Movement = MovementKeys.None,
                MouseDeltaX = 0,
                Phase = StraightComboPhase.RouteAligning,
            };
        }

        if (_hasRouteHeading)
        {
            var recoveryCandidate = 0;
            var rawYaw = rawViewYawDegrees.GetValueOrDefault();
            var hasFreshYaw = rawViewYawDegrees.HasValue &&
                              double.IsFinite(rawYaw) &&
                              observationTimestamp > 0 &&
                              (_lastRecoveryObservationTimestamp == 0 ||
                               observationTimestamp > _lastRecoveryObservationTimestamp);
            var viewRouteError = 0d;
            if (hasFreshYaw)
            {
                var recoverySeconds = _stepSeconds;
                if (_lastRecoveryObservationTimestamp > 0)
                {
                    var observedSeconds = Elapsed(
                        _lastRecoveryObservationTimestamp,
                        observationTimestamp).TotalSeconds;
                    if (double.IsFinite(observedSeconds) && observedSeconds > 0d)
                    {
                        recoverySeconds = Math.Clamp(
                            observedSeconds,
                            _stepSeconds,
                            MaximumRecoveryObservationIntervalSeconds);
                    }
                }

                var rateLimitedRecoveryStep = checked((int)Math.Floor(
                    _maximumYawDegreesPerSecond * recoverySeconds / _mouseDegreesPerCount));
                var maximumRecoveryStep = Math.Clamp(
                    rateLimitedRecoveryStep,
                    1,
                    _configuredMaximumMouseStep);
                viewRouteError = NormalizeDegrees(rawYaw - _routeHeadingDegrees);
                if (Math.Abs(viewRouteError) <= _routeCenteringToleranceDegrees)
                {
                    // The read-window fence has already established a post-turn
                    // route, and raw yaw is now on that centerline. Do not leave
                    // the complete A/D+mouse combo neutral merely because the
                    // higher-order filter still needs warm-up samples. Latch the
                    // legacy planner until adaptive control actually applies a
                    // fresh decision; duplicate/stale reads must not break it.
                    _legacyRouteFallbackActive = true;
                }

                if (Math.Abs(viewRouteError) > _routeCenteringToleranceDegrees)
                {
                    // Observation cadence controls only the yaw-rate budget. The
                    // correction gain itself stays bounded by the remaining raw
                    // error, so a 32-120 ms reader cannot jump across center and
                    // enter a two-sided limit cycle. Nearest-route count also
                    // guarantees each fresh correction reduces absolute error.
                    var errorMagnitude = Math.Abs(viewRouteError);
                    var desiredRecoveryDegrees = Math.Min(
                        errorMagnitude * 0.75d,
                        _maximumYawDegreesPerSecond * recoverySeconds);
                    var desiredRecoveryCounts = Math.Max(
                        1,
                        checked((int)Math.Round(
                            desiredRecoveryDegrees / _mouseDegreesPerCount,
                            MidpointRounding.AwayFromZero)));
                    var nearestRouteCounts = Math.Max(
                        1,
                        checked((int)Math.Round(
                            errorMagnitude / _mouseDegreesPerCount,
                            MidpointRounding.AwayFromZero)));
                    recoveryCandidate = Math.Sign(viewRouteError) * Math.Min(
                        maximumRecoveryStep,
                        Math.Min(desiredRecoveryCounts, nearestRouteCounts));

                    ConstrainRouteCorridor(
                        _routeHeadingDegrees,
                        rawYaw,
                        maximumRecoveryStep,
                        ref recoveryCandidate);
                }

                _lastRecoveryObservationTimestamp = observationTimestamp;
            }

            if (_legacyRouteFallbackActive)
            {
                LastDecision = new AdaptiveMemoryStrafeDecision
                {
                    Status = AdaptiveMemoryStrafeStatus.LegacyRouteFallback,
                    SelectedMovement = planned.Movement,
                    MouseDeltaX = planned.MouseDeltaX,
                    RouteHeadingDegrees = _routeHeadingDegrees,
                    ViewRouteErrorDegrees = viewRouteError,
                };
                return planned;
            }

            LastDecision = new AdaptiveMemoryStrafeDecision
            {
                Status = hasFreshYaw
                    ? AdaptiveMemoryStrafeStatus.YawOnlyRecovery
                    : AdaptiveMemoryStrafeStatus.StaleRouteHold,
                SelectedMovement = MovementKeys.None,
                MouseDeltaX = recoveryCandidate,
                RouteHeadingDegrees = _routeHeadingDegrees,
                ViewRouteErrorDegrees = viewRouteError,
            };

            // Velocity/filter có thể đang warm-up hoặc SpeedOutOfRange, nhưng raw
            // yaw vẫn đủ để đóng camera. Chỉ phát một correction trên mỗi memory
            // timestamp; A/D luôn neutral nên không làm cong trajectory.
            return planned with
            {
                Movement = MovementKeys.None,
                MouseDeltaX = recoveryCandidate,
                Phase = StraightComboPhase.RouteAligning,
            };
        }

        var plannedOffsetBefore = checked(planned.OffsetX - planned.MouseDeltaX);
        if (deliveredCycleOffsetX == plannedOffsetBefore)
        {
            return planned;
        }

        // Adaptive yaw và planner frame đã lệch nhau. Khi telemetry rớt, neutral
        // A/D rồi recenter từ offset thật; không đoán side bằng trajectory cũ.
        var candidate = Math.Clamp(
            -deliveredCycleOffsetX,
            -_maximumDeliveredMouseStep,
            _maximumDeliveredMouseStep);
        return planned with
        {
            Movement = MovementKeys.None,
            MouseDeltaX = candidate,
            Phase = StraightComboPhase.RouteAligning,
        };
    }

    private bool HoldForFreshTick(
        in MomentumStrafeStep planned,
        out MomentumStrafeStep corrected)
    {
        var movement = _lastCommandedMovement;
        corrected = planned with
        {
            Movement = movement,
            MouseDeltaX = 0,
            Phase = movement switch
            {
                MovementKeys.Left => StraightComboPhase.LeftArc,
                MovementKeys.Right => StraightComboPhase.RightArc,
                _ => StraightComboPhase.RouteAligning,
            },
        };
        LastDecision = LastDecision with
        {
            Status = AdaptiveMemoryStrafeStatus.WaitingForFreshTick,
            SelectedMovement = movement,
            MouseDeltaX = 0,
        };
        return true;
    }

    private int SelectGainSide(
        int plannedSide,
        double leftGain,
        double rightGain,
        double switchGainThreshold)
    {
        var plannedGain = plannedSide < 0 ? leftGain : rightGain;
        var oppositeGain = plannedSide < 0 ? rightGain : leftGain;
        var desiredSide = oppositeGain > plannedGain + switchGainThreshold
            ? -plannedSide
            : plannedSide;

        if (_currentSide == 0 || desiredSide == _currentSide)
        {
            return desiredSide;
        }

        return _stepsOnCurrentSide >= _minimumSideHoldSteps
            ? desiredSide
            : _currentSide;
    }

    private int SelectRouteSide(
        int plannedSide,
        double leftGain,
        double rightGain,
        double switchGainThreshold,
        double routeError,
        double leftRouteError,
        double rightRouteError)
    {
        var desiredSide = plannedSide;
        var routeMagnitude = Math.Abs(routeError);
        var leftRouteMagnitude = Math.Abs(leftRouteError);
        var rightRouteMagnitude = Math.Abs(rightRouteError);
        if (routeMagnitude >= RouteHeadingDeadZoneDegrees)
        {
            // Course sign determines the physical correction side. Comparing both
            // sides at the CURRENT camera angle is invalid during yaw acquisition:
            // the correct side can look like a large overshoot before camera reaches
            // its scheduled low-impulse target, causing the controller to choose the
            // side that actually worsens route error forever.
            return routeError > 0d ? 1 : -1;
        }

        // Trong dead-zone không được override planner bằng gain tại camera đang
        // offset; đó là stable one-sided equilibrium đã tái hiện ở 6.54 degrees.
        // Camera alignment branch phía trên sẽ đóng view về route trước cung mới.
        if (routeMagnitude < RouteHeadingDeadZoneDegrees)
        {
            desiredSide = plannedSide;
        }

        if (_currentSide == 0 || desiredSide == _currentSide)
        {
            return desiredSide;
        }

        if (_stepsOnCurrentSide < _minimumSideHoldSteps)
        {
            return _currentSide;
        }

        if (desiredSide == plannedSide)
        {
            return desiredSide;
        }

        var currentRouteError = _currentSide < 0 ? leftRouteMagnitude : rightRouteMagnitude;
        var desiredRouteError = desiredSide < 0 ? leftRouteMagnitude : rightRouteMagnitude;
        return currentRouteError - desiredRouteError >= MinimumRouteImprovementDegrees
            ? desiredSide
            : _currentSide;
    }

    private double PredictRouteErrorDegrees(
        double speed,
        double viewYawDegrees,
        double velocityHeadingDegrees,
        double routeHeadingDegrees,
        int side,
        double accelerationBudget)
    {
        var velocityHeading = DegreesToRadians(velocityHeadingDegrees);
        var velocityX = speed * Math.Cos(velocityHeading);
        var velocityY = speed * Math.Sin(velocityHeading);
        ApplyAirAcceleration(
            ref velocityX,
            ref velocityY,
            DegreesToRadians(viewYawDegrees),
            side,
            accelerationBudget);
        var predictedHeading = RadiansToDegrees(Math.Atan2(velocityY, velocityX));
        return NormalizeDegrees(predictedHeading - routeHeadingDegrees);
    }

    private void ConstrainRouteCorridor(
        double routeHeadingDegrees,
        double observedViewYawDegrees,
        int maximumDeliveredMouseStep,
        ref int candidate)
    {
        var actualLead = NormalizeDegrees(observedViewYawDegrees - routeHeadingDegrees);
        var minimumCount = checked((int)Math.Ceiling(
            (actualLead - MaximumRouteYawLeadDegrees) / _mouseDegreesPerCount));
        var maximumCount = checked((int)Math.Floor(
            (actualLead + MaximumRouteYawLeadDegrees) / _mouseDegreesPerCount));
        minimumCount = Math.Clamp(minimumCount, -maximumDeliveredMouseStep, maximumDeliveredMouseStep);
        maximumCount = Math.Clamp(maximumCount, -maximumDeliveredMouseStep, maximumDeliveredMouseStep);
        if (minimumCount > maximumCount)
        {
            // Ngoài corridor: phát bước lớn nhất hướng vào centerline, không khóa
            // về 0 dựa trên virtual count.
            candidate = actualLead > 0d
                ? maximumDeliveredMouseStep
                : -maximumDeliveredMouseStep;
            return;
        }

        candidate = Math.Clamp(candidate, minimumCount, maximumCount);
    }

    private void ApplyAirAcceleration(
        ref double velocityX,
        ref double velocityY,
        double viewYaw,
        int side,
        double accelerationBudget)
    {
        var wishYaw = viewYaw + (side * (Math.PI / 2d));
        var wishX = Math.Cos(wishYaw);
        var wishY = Math.Sin(wishYaw);
        var currentSpeed = (velocityX * wishX) + (velocityY * wishY);
        var addSpeed = _airSpeedCap - currentSpeed;
        if (!(addSpeed > 0d))
        {
            return;
        }

        var applied = Math.Min(accelerationBudget, addSpeed);
        velocityX += applied * wishX;
        velocityY += applied * wishY;
    }

    private double ExpectedSpeedSquaredGain(
        double speed,
        double viewYawDegrees,
        double velocityHeadingDegrees,
        int side,
        double accelerationBudget)
    {
        var relativeWishAngle = DegreesToRadians(
            NormalizeDegrees(viewYawDegrees + (side * 90d) - velocityHeadingDegrees));
        var currentProjection = speed * Math.Cos(relativeWishAngle);
        var addSpeed = _airSpeedCap - currentProjection;
        if (!(addSpeed > 0d))
        {
            return 0d;
        }

        var applied = Math.Min(accelerationBudget, addSpeed);
        return (2d * applied * currentProjection) + (applied * applied);
    }

    private static double EnvironmentGainScale(in FilteredGameMovementTelemetry telemetry)
    {
        var scale = telemetry.VerticalPhase switch
        {
            GameMovementVerticalPhase.Ascending => 1.04d,
            GameMovementVerticalPhase.Apex => 1d,
            GameMovementVerticalPhase.Descending => 0.94d,
            _ => 1d,
        };

        if (telemetry.HasTerrainTelemetry &&
            double.IsFinite(telemetry.SurfaceFriction) &&
            double.IsFinite(telemetry.GroundSlopeDegrees))
        {
            // Surface/slope chỉ schedule gain mềm. Không coi một range gameplay
            // cụ thể là điều kiện hợp lệ vì schema/server có thể thay đổi.
            var frictionScale = Math.Sqrt(Math.Max(0.05d, Math.Abs(telemetry.SurfaceFriction)));
            var slopeScale = 1d - (0.12d * Math.Clamp(telemetry.GroundSlopeDegrees / 90d, 0d, 1d));
            scale *= Math.Clamp(frictionScale, 0.7d, 1.25d) * slopeScale;
        }

        if (telemetry.HasStaminaTelemetry && double.IsFinite(telemetry.Stamina))
        {
            var staminaMagnitude = Math.Abs(telemetry.Stamina);
            scale *= 0.82d + (0.18d / (1d + (staminaMagnitude / 80d)));
        }

        if (telemetry.VerticalPhase == GameMovementVerticalPhase.Descending &&
            double.IsFinite(telemetry.LandingTimingConfidence))
        {
            scale *= 1d - (0.12d * Math.Clamp(telemetry.LandingTimingConfidence, 0d, 1d));
        }

        if (telemetry.WasSurfing)
        {
            scale *= 0.72d;
        }

        return Math.Clamp(scale, 0.55d, 1.25d);
    }

    private bool Fail(
        AdaptiveMemoryStrafeStatus status,
        MovementKeys plannedMovement,
        double headingError = 0d,
        double leftGain = 0d,
        double rightGain = 0d)
    {
        ResetTransientState();
        LastDecision = new AdaptiveMemoryStrafeDecision
        {
            Status = status,
            SelectedMovement = plannedMovement,
            HeadingErrorDegrees = headingError,
            ExpectedLeftSpeedSquaredGain = leftGain,
            ExpectedRightSpeedSquaredGain = rightGain,
        };
        return false;
    }

    private static int SideFor(MovementKeys movement) => movement switch
    {
        MovementKeys.Left => -1,
        MovementKeys.Right => 1,
        _ => 0,
    };

    private static TimeSpan Elapsed(long startTimestamp, long endTimestamp) =>
        TimeSpan.FromSeconds((endTimestamp - startTimestamp) / (double)Stopwatch.Frequency);

    private static double DegreesToRadians(double value) => value * (Math.PI / 180d);

    private static double RadiansToDegrees(double value) => value * (180d / Math.PI);

    private static double NormalizeDegrees(double value)
    {
        var normalized = value % 360d;
        if (normalized > 180d)
        {
            normalized -= 360d;
        }
        else if (normalized < -180d)
        {
            normalized += 360d;
        }

        return normalized;
    }

    private static void ValidateFinitePositive(double value, string name)
    {
        if (!double.IsFinite(value) || value <= 0d)
        {
            throw new ArgumentOutOfRangeException(name);
        }
    }
}
