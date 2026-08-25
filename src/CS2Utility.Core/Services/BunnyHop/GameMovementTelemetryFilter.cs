using System.Diagnostics;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services.BunnyHop;

/// <summary>
/// Pha của snapshot memory tại thời điểm đưa vào bộ lọc. GroundContact là một
/// cạnh đồng bộ/rebase, không phải một mẫu được phép lái combo.
/// </summary>
internal enum GameMovementTelemetryPhase
{
    Unspecified,
    Airborne,
    Ascending,
    Apex,
    Descending,
    Grounded,
    GroundContact,
}

internal enum GameMovementVerticalPhase
{
    Unknown,
    Grounded,
    Ascending,
    Apex,
    Descending,
}

internal enum GameMovementTelemetryFilterStatus
{
    None,
    WarmingUp,
    Ready,
    Duplicate,
    Grounded,
    GroundContact,
    JumpBoundary,
    MissingTimestamp,
    FutureTimestamp,
    Stale,
    TimestampRegression,
    GapReset,
    NonFinite,
    SpeedOutOfRange,
    VelocityOutlier,
    AccelerationOutlier,
    AngularOutlier,
    JerkOutlier,
    CommandTickRegression,
    CommandTickGap,
}

/// <summary>
/// Snapshot value-type để hot path không cấp phát. Các góc có hậu tố Degrees
/// được chuẩn hóa về [-180, 180]; biến Unwrapped liên tục qua biên +/-180.
/// </summary>
internal readonly record struct FilteredGameMovementTelemetry
{
    internal bool IsReady { get; init; }

    internal bool SampleAccepted { get; init; }

    internal bool ShouldRebase { get; init; }

    internal GameMovementTelemetryFilterStatus Status { get; init; }

    internal GameMovementTelemetryPhase Phase { get; init; }

    internal long SampleTimestamp { get; init; }

    internal long NowTimestamp { get; init; }

    internal int AcceptedSampleCount { get; init; }

    internal long LandingSequence { get; init; }

    internal TimeSpan SampleAge { get; init; }

    internal TimeSpan PredictionHorizon { get; init; }

    internal double VelocityX { get; init; }

    internal double VelocityY { get; init; }

    internal double VelocityZ { get; init; }

    internal double HorizontalSpeed { get; init; }

    internal double AccelerationX { get; init; }

    internal double AccelerationY { get; init; }

    internal double AccelerationMagnitude { get; init; }

    internal double JerkMagnitude { get; init; }

    internal double ViewYawDegrees { get; init; }

    /// <summary>
    /// View yaw mới nhất đọc trực tiếp từ game trước EMA/prediction. Route lock
    /// dùng giá trị này làm ground truth; null giữ tương thích cho test/consumer
    /// chỉ cung cấp snapshot đã lọc.
    /// </summary>
    internal double? RawViewYawDegrees { get; init; }

    internal double UnwrappedViewYawDegrees { get; init; }

    internal double VelocityHeadingDegrees { get; init; }

    internal double UnwrappedVelocityHeadingDegrees { get; init; }

    internal double ViewYawRateDegreesPerSecond { get; init; }

    internal double HeadingRateDegreesPerSecond { get; init; }

    internal double PredictedViewYawDegrees { get; init; }

    internal double PredictedVelocityHeadingDegrees { get; init; }

    internal double PredictedHorizontalSpeed { get; init; }

    internal double Confidence { get; init; }

    internal double TickConfidence { get; init; }

    internal double PhysicsTickPhase { get; init; }

    internal TimeSpan EstimatedPhysicsTickInterval { get; init; }

    internal GameMovementVerticalPhase VerticalPhase { get; init; }

    internal bool? IsOnGround { get; init; }

    internal bool HasEnvironmentTelemetry { get; init; }

    internal bool HasTerrainTelemetry { get; init; }

    internal bool HasStaminaTelemetry { get; init; }

    internal bool HasOriginTelemetry { get; init; }

    internal bool UsesExactCommandTick { get; init; }

    internal bool WasSurfing { get; init; }

    internal bool IsJumpBoundary { get; init; }

    internal double SurfaceFriction { get; init; }

    internal double GroundSlopeDegrees { get; init; }

    internal double Stamina { get; init; }

    /// <summary>
    /// Coherent previous-simulation origin read from m_vOldOrigin. This anchor is
    /// preferable to integrating filtered velocity when a controller needs spatial
    /// route feedback because it cannot accumulate drift across long hop chains.
    /// </summary>
    internal double OriginX { get; init; }

    internal double OriginY { get; init; }

    internal int CommandTick { get; init; }

    internal int LastLandedTick { get; init; }

    internal double LastLandedFraction { get; init; }

    internal int LastJumpTick { get; init; }

    internal double LastJumpFraction { get; init; }

    internal double LandingTimingConfidence { get; init; }
}

/// <summary>
/// Bộ lọc read-only cho velocity XY + view yaw. Nó loại mẫu theo thứ tự thời
/// gian, freshness và giới hạn động học trước khi cập nhật state; một mẫu lỗi
/// luôn reset warm-up để controller phía sau tự fallback về planner cũ.
/// </summary>
internal sealed class GameMovementTelemetryFilter
{
    private const double DefaultMinimumHorizontalSpeed = 80d;
    private const double DefaultMaximumHorizontalSpeed = 5_000d;
    private const double DefaultMaximumAcceleration = 16_000d;
    private const double DefaultMaximumJerk = 2_000_000d;
    private const double DefaultMaximumYawRate = 1_080d;
    private const double DefaultMaximumHeadingRate = 1_440d;
    private const double DefaultMinimumVelocityOutlierDistance = 140d;
    private const double DefaultMinimumConfidence = 0.62d;
    private const double InitialPhysicsTickSeconds = 1d / 64d;
    private const double MinimumPhysicsTickSeconds = 1d / 160d;
    private const double MaximumPhysicsTickSeconds = 1d / 35d;
    private const double MinimumKinematicIntervalSeconds = 1d / 128d;
    private const double VelocityTimeConstantSeconds = 0.018d;
    private const double YawTimeConstantSeconds = 0.012d;
    private const int DefaultWarmupSamples = 4;
    private const int MaximumCoherentCommandTickGap = 16;
    private const int MaximumPreservedGroundCommandTicks = 2;
    private const double VerticalPhaseThreshold = 20d;

    private readonly TimeSpan _maximumSampleAge;
    private readonly TimeSpan _maximumSampleGap;
    private readonly TimeSpan _maximumPredictionHorizon;
    private readonly TimeSpan _actuationLead;
    private readonly double _minimumHorizontalSpeed;
    private readonly double _maximumHorizontalSpeed;
    private readonly double _maximumAcceleration;
    private readonly double _maximumJerk;
    private readonly double _maximumYawRate;
    private readonly double _maximumHeadingRate;
    private readonly double _minimumVelocityOutlierDistance;
    private readonly double _minimumConfidence;
    private readonly int _warmupSamples;

    private long _lastTimestamp;
    private long _lastVelocityChangeTimestamp;
    private long _landingSequence;
    private int _acceptedSamples;
    private int _rawHistoryCount;
    private double _rawOlderX;
    private double _rawOlderY;
    private double _rawOlderYawUnwrapped;
    private double _rawPreviousX;
    private double _rawPreviousY;
    private double _rawPreviousYawNormalized;
    private double _rawPreviousYawUnwrapped;
    private double _rawPreviousHeadingNormalized;
    private double _velocityX;
    private double _velocityY;
    private double _accelerationX;
    private double _accelerationY;
    private double _jerkMagnitude;
    private double _viewYawUnwrapped;
    private double _headingUnwrapped;
    private double _viewYawRate;
    private double _headingRate;
    private double _estimatedPhysicsTickSeconds = InitialPhysicsTickSeconds;
    private double _tickConfidence;
    private double _lastInnovationRatio;
    private bool _wasAirborne;
    private bool _hasCommandTick;
    private int _lastCommandTick = -1;
    private int _lastLandedTick = -1;
    private int _lastJumpTick = -1;
    private int _commandTicksSinceKinematicReset;
    private bool _hasCoherentLandingCarry;
    private int _coherentLandingCommandTick = -1;
    private bool _preserveHorizontalPipelineForCurrentGroundSample;
    private bool _snapCurrentKinematicsForCurrentSample;
    private long _lastCommandTickTimestamp;
    private double _velocityZ;
    private bool? _isOnGround;
    private bool _hasEnvironmentTelemetry;
    private bool _hasTerrainTelemetry;
    private bool _hasStaminaTelemetry;
    private bool _hasOriginTelemetry;
    private bool _usesExactCommandTick;
    private bool _preferExactTickForCurrentSample;
    private bool _wasSurfing;
    private bool _isJumpBoundary;
    private double _surfaceFriction;
    private double _groundSlopeDegrees;
    private double _stamina;
    private double _originX;
    private double _originY;
    private int _commandTick = -1;
    private double _lastLandedFraction;
    private double _lastJumpFraction;
    private double _landingTimingConfidence;
    private GameMovementVerticalPhase _verticalPhase;

    internal GameMovementTelemetryFilter(
        TimeSpan maximumSampleAge,
        TimeSpan? maximumSampleGap = null,
        TimeSpan? maximumPredictionHorizon = null,
        TimeSpan? actuationLead = null,
        double minimumHorizontalSpeed = DefaultMinimumHorizontalSpeed,
        double maximumHorizontalSpeed = DefaultMaximumHorizontalSpeed,
        double maximumAcceleration = DefaultMaximumAcceleration,
        double maximumJerk = DefaultMaximumJerk,
        double maximumYawRateDegreesPerSecond = DefaultMaximumYawRate,
        double maximumHeadingRateDegreesPerSecond = DefaultMaximumHeadingRate,
        double minimumVelocityOutlierDistance = DefaultMinimumVelocityOutlierDistance,
        double minimumConfidence = DefaultMinimumConfidence,
        int warmupSamples = DefaultWarmupSamples)
    {
        if (maximumSampleAge <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumSampleAge));
        }

        _maximumSampleGap = maximumSampleGap ?? TimeSpan.FromMilliseconds(80);
        _maximumPredictionHorizon = maximumPredictionHorizon ?? TimeSpan.FromMilliseconds(20);
        _actuationLead = actuationLead ?? TimeSpan.FromMilliseconds(4);
        if (_maximumSampleGap <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumSampleGap));
        }

        if (_maximumPredictionHorizon <= TimeSpan.Zero ||
            _maximumPredictionHorizon > maximumSampleAge)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumPredictionHorizon));
        }

        if (_actuationLead < TimeSpan.Zero || _actuationLead > _maximumPredictionHorizon)
        {
            throw new ArgumentOutOfRangeException(nameof(actuationLead));
        }

        ValidateFinitePositive(minimumHorizontalSpeed, nameof(minimumHorizontalSpeed));
        ValidateFinitePositive(maximumHorizontalSpeed, nameof(maximumHorizontalSpeed));
        ValidateFinitePositive(maximumAcceleration, nameof(maximumAcceleration));
        ValidateFinitePositive(maximumJerk, nameof(maximumJerk));
        ValidateFinitePositive(maximumYawRateDegreesPerSecond, nameof(maximumYawRateDegreesPerSecond));
        ValidateFinitePositive(maximumHeadingRateDegreesPerSecond, nameof(maximumHeadingRateDegreesPerSecond));
        ValidateFinitePositive(minimumVelocityOutlierDistance, nameof(minimumVelocityOutlierDistance));
        if (maximumHorizontalSpeed <= minimumHorizontalSpeed)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumHorizontalSpeed));
        }

        if (!double.IsFinite(minimumConfidence) || minimumConfidence is < 0d or > 1d)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumConfidence));
        }

        if (warmupSamples is < 2 or > 16)
        {
            throw new ArgumentOutOfRangeException(nameof(warmupSamples));
        }

        _maximumSampleAge = maximumSampleAge;
        _minimumHorizontalSpeed = minimumHorizontalSpeed;
        _maximumHorizontalSpeed = maximumHorizontalSpeed;
        _maximumAcceleration = maximumAcceleration;
        _maximumJerk = maximumJerk;
        _maximumYawRate = maximumYawRateDegreesPerSecond;
        _maximumHeadingRate = maximumHeadingRateDegreesPerSecond;
        _minimumVelocityOutlierDistance = minimumVelocityOutlierDistance;
        _minimumConfidence = minimumConfidence;
        _warmupSamples = warmupSamples;
    }

    internal FilteredGameMovementTelemetry Observe(
        in GameMovementTelemetry telemetry,
        long sampleTimestamp,
        long nowTimestamp,
        GameMovementTelemetryPhase phase = GameMovementTelemetryPhase.Unspecified)
    {
        var environment = telemetry.Environment.GetValueOrDefault();
        var hasTickTelemetry = telemetry.Environment.HasValue && environment.HasTickTelemetry;
        var commandGap = false;
        if (hasTickTelemetry && _hasCommandTick)
        {
            if (environment.CommandTick < _lastCommandTick ||
                environment.LastLandedTick < _lastLandedTick ||
                environment.LastJumpTick < _lastJumpTick)
            {
                return RejectAndReset(
                    GameMovementTelemetryFilterStatus.CommandTickRegression,
                    sampleTimestamp,
                    nowTimestamp,
                    phase);
            }

            commandGap = environment.CommandTick - _lastCommandTick > MaximumCoherentCommandTickGap;
            if (commandGap)
            {
                ResetState();
            }
        }

        var landedTickAdvanced = hasTickTelemetry &&
                                 _hasCommandTick &&
                                 environment.LastLandedTick > _lastLandedTick;
        var jumpTickAdvanced = hasTickTelemetry &&
                               _hasCommandTick &&
                               environment.LastJumpTick > _lastJumpTick;
        // A subtick jump can advance both event ticks without exposing a sampled
        // grounded state. Treat that as a zero-ground-tick jump boundary instead
        // of manufacturing a GroundContact frame from LastLandedTick alone.
        var zeroGroundTickJump = landedTickAdvanced &&
                                 jumpTickAdvanced &&
                                 telemetry.IsOnGround == false &&
                                 phase is not (GameMovementTelemetryPhase.GroundContact or GameMovementTelemetryPhase.Grounded);
        var resolvedPhase = ResolvePhase(
            telemetry,
            phase,
            landedTickAdvanced && !zeroGroundTickJump);
        _verticalPhase = ResolveVerticalPhase(telemetry, resolvedPhase);
        _isJumpBoundary = jumpTickAdvanced && resolvedPhase != GameMovementTelemetryPhase.GroundContact;

        var commandDelta = hasTickTelemetry && _hasCommandTick
            ? environment.CommandTick - _lastCommandTick
            : int.MaxValue;
        var wasHorizontallyReady = hasTickTelemetry &&
                                   _lastTimestamp > 0 &&
                                   BuildSnapshot(
                                       nowTimestamp,
                                       GameMovementTelemetryPhase.Airborne,
                                       GameMovementTelemetryFilterStatus.Ready,
                                       sampleAccepted: false).IsReady;
        if (resolvedPhase == GameMovementTelemetryPhase.GroundContact &&
            landedTickAdvanced &&
            wasHorizontallyReady &&
            commandDelta is >= 0 and <= MaximumPreservedGroundCommandTicks)
        {
            BeginCoherentLandingCarry(environment.CommandTick);
        }
        else if (zeroGroundTickJump &&
                 wasHorizontallyReady &&
                 commandDelta is >= 0 and <= MaximumPreservedGroundCommandTicks)
        {
            BeginCoherentLandingCarry(environment.CommandTick);
            ResetLandingDerivatives();
            _landingSequence++;
        }

        var carryAgeTicks = hasTickTelemetry && _hasCoherentLandingCarry
            ? environment.CommandTick - _coherentLandingCommandTick
            : int.MaxValue;
        var coherentCarryInWindow = carryAgeTicks is >= 0 and <= MaximumPreservedGroundCommandTicks;
        _preserveHorizontalPipelineForCurrentGroundSample =
            resolvedPhase is GameMovementTelemetryPhase.GroundContact or GameMovementTelemetryPhase.Grounded &&
            coherentCarryInWindow;
        var resumeCoherentLandingCarry = _isJumpBoundary && coherentCarryInWindow;
        if (zeroGroundTickJump && resumeCoherentLandingCarry)
        {
            // There is no sampled ground frame to reseed from. Drop the two-air-
            // sample median history so the same coherent jump sample is checked
            // against the previous state, then adopted without pre-contact lag.
            PrepareCoherentJumpBoundary();
        }

        if (_isJumpBoundary)
        {
            if (!resumeCoherentLandingCarry)
            {
                // Không có landing carry ngắn và coherent: jump boundary phải
                // fail closed và warm-up lại như trước.
                ResetState(preserveTickSynchronization: true);
            }

            _verticalPhase = ResolveVerticalPhase(telemetry, resolvedPhase);
            _isJumpBoundary = true;
        }

        if (hasTickTelemetry &&
            _hasCommandTick &&
            environment.CommandTick == _lastCommandTick &&
            !landedTickAdvanced &&
            !jumpTickAdvanced &&
            !commandGap &&
            _lastTimestamp > 0)
        {
            // RPM có thể trả nhiều snapshot với Stopwatch timestamp khác nhau
            // trong cùng một command tick. Chúng không phải các bước vật lý mới;
            // nhận chúng như sample mới sẽ tính đạo hàm trên dt 2–4 ms và cho
            // controller phát nhiều mouse MOVE trước khi CS2 phản hồi bước trước.
            ApplyEnvironmentTelemetry(telemetry, sampleTimestamp);
            _verticalPhase = ResolveVerticalPhase(telemetry, resolvedPhase);
            if (telemetry.IsOnGround.HasValue)
            {
                _wasAirborne = !telemetry.IsOnGround.Value;
            }

            return BuildSnapshot(
                nowTimestamp,
                resolvedPhase,
                GameMovementTelemetryFilterStatus.Duplicate,
                sampleAccepted: false) with
            {
                RawViewYawDegrees = NormalizeDegrees(telemetry.ViewYawDegrees),
            };
        }

        FilteredGameMovementTelemetry result;
        _preferExactTickForCurrentSample = hasTickTelemetry;
        _snapCurrentKinematicsForCurrentSample = resumeCoherentLandingCarry;
        try
        {
            result = Observe(
                telemetry.VelocityX,
                telemetry.VelocityY,
                telemetry.ViewYawDegrees,
                sampleTimestamp,
                nowTimestamp,
                resolvedPhase);
        }
        finally
        {
            _preferExactTickForCurrentSample = false;
            _preserveHorizontalPipelineForCurrentGroundSample = false;
            _snapCurrentKinematicsForCurrentSample = false;
        }

        ApplyEnvironmentTelemetry(telemetry, sampleTimestamp);
        // GroundContact/Grounded reset kinematic state inside the scalar filter;
        // restore the phase derived from the same coherent sample afterwards.
        _verticalPhase = ResolveVerticalPhase(telemetry, resolvedPhase);
        if (telemetry.IsOnGround.HasValue)
        {
            _wasAirborne = !telemetry.IsOnGround.Value;
        }

        if (resumeCoherentLandingCarry)
        {
            EndCoherentLandingCarry();
        }

        var preferredStatus = commandGap && result.SampleAccepted
            ? GameMovementTelemetryFilterStatus.CommandTickGap
            : _isJumpBoundary && result.SampleAccepted
                ? GameMovementTelemetryFilterStatus.JumpBoundary
                : result.Status;
        if (_lastTimestamp > 0)
        {
            return BuildSnapshot(nowTimestamp, resolvedPhase, preferredStatus, result.SampleAccepted) with
            {
                ShouldRebase = result.ShouldRebase,
            };
        }

        return DecorateEnvironment(result with { Status = preferredStatus });
    }

    internal FilteredGameMovementTelemetry Observe(
        double velocityX,
        double velocityY,
        double viewYawDegrees,
        long sampleTimestamp,
        long nowTimestamp,
        GameMovementTelemetryPhase phase = GameMovementTelemetryPhase.Unspecified)
    {
        if (sampleTimestamp <= 0)
        {
            return RejectAndReset(GameMovementTelemetryFilterStatus.MissingTimestamp, sampleTimestamp, nowTimestamp, phase);
        }

        if (nowTimestamp < sampleTimestamp)
        {
            return RejectAndReset(GameMovementTelemetryFilterStatus.FutureTimestamp, sampleTimestamp, nowTimestamp, phase);
        }

        var sampleAge = Elapsed(sampleTimestamp, nowTimestamp);
        if (sampleAge > _maximumSampleAge)
        {
            return RejectAndReset(GameMovementTelemetryFilterStatus.Stale, sampleTimestamp, nowTimestamp, phase);
        }

        if (phase == GameMovementTelemetryPhase.GroundContact)
        {
            if (_preserveHorizontalPipelineForCurrentGroundSample && _lastTimestamp > 0)
            {
                ReseedCoherentGroundKinematics(
                    velocityX,
                    velocityY,
                    viewYawDegrees,
                    sampleTimestamp);
                _landingSequence++;
                return BuildSnapshot(
                    nowTimestamp,
                    phase,
                    GameMovementTelemetryFilterStatus.GroundContact,
                    sampleAccepted: false) with
                {
                    ShouldRebase = true,
                };
            }

            ResetState(preserveTickSynchronization: true);
            _landingSequence++;
            return Empty(
                GameMovementTelemetryFilterStatus.GroundContact,
                sampleTimestamp,
                nowTimestamp,
                phase,
                shouldRebase: true);
        }

        if (phase == GameMovementTelemetryPhase.Grounded)
        {
            if (_preserveHorizontalPipelineForCurrentGroundSample && _lastTimestamp > 0)
            {
                ReseedCoherentGroundKinematics(
                    velocityX,
                    velocityY,
                    viewYawDegrees,
                    sampleTimestamp);
                return BuildSnapshot(
                    nowTimestamp,
                    phase,
                    GameMovementTelemetryFilterStatus.Grounded,
                    sampleAccepted: false);
            }

            ResetState(preserveTickSynchronization: true);
            return Empty(
                GameMovementTelemetryFilterStatus.Grounded,
                sampleTimestamp,
                nowTimestamp,
                phase);
        }

        if (!double.IsFinite(velocityX) ||
            !double.IsFinite(velocityY) ||
            !double.IsFinite(viewYawDegrees) ||
            Math.Abs(viewYawDegrees) > 3_600d)
        {
            return RejectAndReset(GameMovementTelemetryFilterStatus.NonFinite, sampleTimestamp, nowTimestamp, phase);
        }

        var speed = Magnitude(velocityX, velocityY);
        if (!double.IsFinite(speed) || speed < _minimumHorizontalSpeed || speed > _maximumHorizontalSpeed)
        {
            return RejectAndReset(GameMovementTelemetryFilterStatus.SpeedOutOfRange, sampleTimestamp, nowTimestamp, phase);
        }

        if (_lastTimestamp != 0 && sampleTimestamp < _lastTimestamp)
        {
            return RejectAndReset(GameMovementTelemetryFilterStatus.TimestampRegression, sampleTimestamp, nowTimestamp, phase);
        }

        if (_lastTimestamp == sampleTimestamp)
        {
            if (!NearlyEqual(velocityX, _rawPreviousX) ||
                !NearlyEqual(velocityY, _rawPreviousY) ||
                Math.Abs(NormalizeDegrees(viewYawDegrees - _rawPreviousYawNormalized)) > 0.000_001d)
            {
                return RejectAndReset(GameMovementTelemetryFilterStatus.TimestampRegression, sampleTimestamp, nowTimestamp, phase);
            }

            return BuildSnapshot(
                nowTimestamp,
                phase,
                GameMovementTelemetryFilterStatus.Duplicate,
                sampleAccepted: false);
        }

        if (_lastTimestamp == 0)
        {
            Seed(velocityX, velocityY, viewYawDegrees, sampleTimestamp);
            return BuildSnapshot(
                nowTimestamp,
                phase,
                GameMovementTelemetryFilterStatus.WarmingUp,
                sampleAccepted: true);
        }

        var interval = Elapsed(_lastTimestamp, sampleTimestamp);
        if (interval > _maximumSampleGap)
        {
            ResetState(preserveTickSynchronization: false);
            Seed(velocityX, velocityY, viewYawDegrees, sampleTimestamp);
            return BuildSnapshot(
                nowTimestamp,
                phase,
                GameMovementTelemetryFilterStatus.GapReset,
                sampleAccepted: true);
        }

        var deltaSeconds = interval.TotalSeconds;
        if (!(deltaSeconds > 0d) || !double.IsFinite(deltaSeconds))
        {
            return RejectAndReset(GameMovementTelemetryFilterStatus.TimestampRegression, sampleTimestamp, nowTimestamp, phase);
        }

        var effectiveKinematicSeconds = Math.Max(deltaSeconds, MinimumKinematicIntervalSeconds);
        var yawNormalized = NormalizeDegrees(viewYawDegrees);
        var rawYawDelta = NormalizeDegrees(yawNormalized - _rawPreviousYawNormalized);
        var rawYawRate = rawYawDelta / deltaSeconds;
        var rawHeadingNormalized = RadiansToDegrees(Math.Atan2(velocityY, velocityX));
        var rawHeadingDelta = NormalizeDegrees(rawHeadingNormalized - _rawPreviousHeadingNormalized);
        var rawHeadingRate = rawHeadingDelta / effectiveKinematicSeconds;
        if (Math.Abs(rawYawRate) > _maximumYawRate ||
            Math.Abs(rawHeadingRate) > _maximumHeadingRate)
        {
            return RejectAndReset(GameMovementTelemetryFilterStatus.AngularOutlier, sampleTimestamp, nowTimestamp, phase);
        }

        var rawVelocityDeltaX = velocityX - _rawPreviousX;
        var rawVelocityDeltaY = velocityY - _rawPreviousY;
        var rawVelocityDelta = Magnitude(rawVelocityDeltaX, rawVelocityDeltaY);
        if (_rawHistoryCount >= 2)
        {
            var medianX = Median(_rawOlderX, _rawPreviousX, velocityX);
            var medianY = Median(_rawOlderY, _rawPreviousY, velocityY);
            var deviationA = Magnitude(_rawOlderX - medianX, _rawOlderY - medianY);
            var deviationB = Magnitude(_rawPreviousX - medianX, _rawPreviousY - medianY);
            var deviationC = Magnitude(velocityX - medianX, velocityY - medianY);
            var medianDeviation = Median(deviationA, deviationB, deviationC);
            var outlierLimit = Math.Max(
                _minimumVelocityOutlierDistance,
                6d * 1.4826d * medianDeviation);
            if (deviationC > outlierLimit &&
                rawVelocityDelta > (_maximumAcceleration * effectiveKinematicSeconds * 0.35d))
            {
                return RejectAndReset(GameMovementTelemetryFilterStatus.VelocityOutlier, sampleTimestamp, nowTimestamp, phase);
            }
        }

        if (rawVelocityDelta / effectiveKinematicSeconds > _maximumAcceleration)
        {
            return RejectAndReset(GameMovementTelemetryFilterStatus.AccelerationOutlier, sampleTimestamp, nowTimestamp, phase);
        }

        var rawYawUnwrapped = _rawPreviousYawUnwrapped + rawYawDelta;
        var candidateVelocityX = velocityX;
        var candidateVelocityY = velocityY;
        var candidateYawUnwrapped = rawYawUnwrapped;
        if (_rawHistoryCount >= 2)
        {
            candidateVelocityX = Median(_rawOlderX, _rawPreviousX, velocityX);
            candidateVelocityY = Median(_rawOlderY, _rawPreviousY, velocityY);
            candidateYawUnwrapped = Median(_rawOlderYawUnwrapped, _rawPreviousYawUnwrapped, rawYawUnwrapped);
        }

        var velocityInnovation = Magnitude(candidateVelocityX - _velocityX, candidateVelocityY - _velocityY);
        var innovationBudget = Math.Max(
            _minimumVelocityOutlierDistance,
            _maximumAcceleration * effectiveKinematicSeconds);
        var innovationRatio = Math.Clamp(velocityInnovation / innovationBudget, 0d, 1d);
        var velocityAlpha = _snapCurrentKinematicsForCurrentSample
            ? 1d
            : Math.Clamp(
                (1d - Math.Exp(-deltaSeconds / VelocityTimeConstantSeconds)) *
                (1d - (0.35d * innovationRatio)),
                0.08d,
                0.72d);
        var yawAlpha = _snapCurrentKinematicsForCurrentSample
            ? 1d
            : Math.Clamp(1d - Math.Exp(-deltaSeconds / YawTimeConstantSeconds), 0.12d, 0.85d);
        var nextVelocityX = Lerp(_velocityX, candidateVelocityX, velocityAlpha);
        var nextVelocityY = Lerp(_velocityY, candidateVelocityY, velocityAlpha);
        var nextYawUnwrapped = Lerp(_viewYawUnwrapped, candidateYawUnwrapped, yawAlpha);
        var nextHeadingNormalized = RadiansToDegrees(Math.Atan2(nextVelocityY, nextVelocityX));
        var nextHeadingUnwrapped = _headingUnwrapped +
                                   NormalizeDegrees(nextHeadingNormalized - NormalizeDegrees(_headingUnwrapped));

        var accelerationCandidateX = (nextVelocityX - _velocityX) / deltaSeconds;
        var accelerationCandidateY = (nextVelocityY - _velocityY) / deltaSeconds;
        var accelerationAlpha = Math.Clamp(velocityAlpha * 0.75d, 0.08d, 0.55d);
        var nextAccelerationX = _snapCurrentKinematicsForCurrentSample
            ? 0d
            : Lerp(_accelerationX, accelerationCandidateX, accelerationAlpha);
        var nextAccelerationY = _snapCurrentKinematicsForCurrentSample
            ? 0d
            : Lerp(_accelerationY, accelerationCandidateY, accelerationAlpha);
        var accelerationMagnitude = Magnitude(nextAccelerationX, nextAccelerationY);
        if (accelerationMagnitude > _maximumAcceleration)
        {
            return RejectAndReset(GameMovementTelemetryFilterStatus.AccelerationOutlier, sampleTimestamp, nowTimestamp, phase);
        }

        var jerkCandidate = Magnitude(
            nextAccelerationX - _accelerationX,
            nextAccelerationY - _accelerationY) / effectiveKinematicSeconds;
        if (_acceptedSamples >= _warmupSamples && jerkCandidate > _maximumJerk)
        {
            return RejectAndReset(GameMovementTelemetryFilterStatus.JerkOutlier, sampleTimestamp, nowTimestamp, phase);
        }

        var nextYawRate = _snapCurrentKinematicsForCurrentSample
            ? 0d
            : Lerp(_viewYawRate, (nextYawUnwrapped - _viewYawUnwrapped) / deltaSeconds, 0.4d);
        var nextHeadingRate = _snapCurrentKinematicsForCurrentSample
            ? 0d
            : Lerp(_headingRate, (nextHeadingUnwrapped - _headingUnwrapped) / deltaSeconds, 0.4d);
        if (Math.Abs(nextYawRate) > _maximumYawRate || Math.Abs(nextHeadingRate) > _maximumHeadingRate)
        {
            return RejectAndReset(GameMovementTelemetryFilterStatus.AngularOutlier, sampleTimestamp, nowTimestamp, phase);
        }

        UpdatePhysicsTickEstimate(velocityX, velocityY, sampleTimestamp);

        _velocityX = nextVelocityX;
        _velocityY = nextVelocityY;
        _accelerationX = nextAccelerationX;
        _accelerationY = nextAccelerationY;
        _jerkMagnitude = _snapCurrentKinematicsForCurrentSample
            ? 0d
            : Lerp(_jerkMagnitude, jerkCandidate, 0.25d);
        _viewYawUnwrapped = nextYawUnwrapped;
        _headingUnwrapped = nextHeadingUnwrapped;
        _viewYawRate = nextYawRate;
        _headingRate = nextHeadingRate;
        _lastInnovationRatio = _snapCurrentKinematicsForCurrentSample ? 0d : innovationRatio;
        _lastTimestamp = sampleTimestamp;
        _acceptedSamples = Math.Min(int.MaxValue, _acceptedSamples + 1);
        ShiftRawHistory(velocityX, velocityY, yawNormalized, rawYawUnwrapped, rawHeadingNormalized);

        return BuildSnapshot(
            nowTimestamp,
            phase,
            _acceptedSamples >= _warmupSamples
                ? GameMovementTelemetryFilterStatus.Ready
                : GameMovementTelemetryFilterStatus.WarmingUp,
            sampleAccepted: true);
    }

    internal void Reset() => ResetState();

    internal void ResetForSession()
    {
        ResetState();
        _landingSequence = 0;
    }

    private GameMovementTelemetryPhase ResolvePhase(
        in GameMovementTelemetry telemetry,
        GameMovementTelemetryPhase requested,
        bool landedTickAdvanced)
    {
        if (requested is GameMovementTelemetryPhase.GroundContact or GameMovementTelemetryPhase.Grounded)
        {
            return requested;
        }

        if (landedTickAdvanced || telemetry.IsOnGround == true && _wasAirborne)
        {
            return GameMovementTelemetryPhase.GroundContact;
        }

        if (telemetry.IsOnGround == true)
        {
            return GameMovementTelemetryPhase.Grounded;
        }

        if (requested != GameMovementTelemetryPhase.Unspecified)
        {
            return requested;
        }

        if (telemetry.IsOnGround == false)
        {
            if (telemetry.VelocityZ > VerticalPhaseThreshold)
            {
                return GameMovementTelemetryPhase.Ascending;
            }

            if (telemetry.VelocityZ < -VerticalPhaseThreshold)
            {
                return GameMovementTelemetryPhase.Descending;
            }

            return GameMovementTelemetryPhase.Apex;
        }

        return GameMovementTelemetryPhase.Unspecified;
    }

    private static GameMovementVerticalPhase ResolveVerticalPhase(
        in GameMovementTelemetry telemetry,
        GameMovementTelemetryPhase phase)
    {
        if (phase is GameMovementTelemetryPhase.GroundContact or GameMovementTelemetryPhase.Grounded ||
            telemetry.IsOnGround == true)
        {
            return GameMovementVerticalPhase.Grounded;
        }

        if (phase == GameMovementTelemetryPhase.Ascending || telemetry.VelocityZ > VerticalPhaseThreshold)
        {
            return GameMovementVerticalPhase.Ascending;
        }

        if (phase == GameMovementTelemetryPhase.Descending || telemetry.VelocityZ < -VerticalPhaseThreshold)
        {
            return GameMovementVerticalPhase.Descending;
        }

        if (phase == GameMovementTelemetryPhase.Apex || telemetry.IsOnGround == false)
        {
            return GameMovementVerticalPhase.Apex;
        }

        return GameMovementVerticalPhase.Unknown;
    }

    private void ApplyEnvironmentTelemetry(in GameMovementTelemetry telemetry, long sampleTimestamp)
    {
        _velocityZ = telemetry.VelocityZ;
        _isOnGround = telemetry.IsOnGround;
        _hasEnvironmentTelemetry = telemetry.Environment.HasValue;
        _hasTerrainTelemetry = false;
        _hasStaminaTelemetry = false;
        _hasOriginTelemetry = false;
        _usesExactCommandTick = false;
        _wasSurfing = false;
        _surfaceFriction = 0d;
        _groundSlopeDegrees = 0d;
        _stamina = 0d;
        _originX = 0d;
        _originY = 0d;
        _commandTick = -1;
        _lastLandedFraction = 0d;
        _lastJumpFraction = 0d;
        _landingTimingConfidence = 0d;

        if (telemetry.Environment is not { } environment)
        {
            return;
        }

        _wasSurfing = environment.WasSurfing;
        if (environment.HasOldOrigin &&
            double.IsFinite(environment.OldOriginX) &&
            double.IsFinite(environment.OldOriginY))
        {
            _hasOriginTelemetry = true;
            _originX = environment.OldOriginX;
            _originY = environment.OldOriginY;
        }

        if (environment.HasGroundSurface)
        {
            // Reader xác minh một normal hữu hạn, nhưng không bắt buộc đúng unit.
            // Normalize trước khi acos để slope không bị lệch do độ dài vector.
            var normalLength = Math.Sqrt(
                (environment.GroundNormalX * environment.GroundNormalX) +
                (environment.GroundNormalY * environment.GroundNormalY) +
                (environment.GroundNormalZ * environment.GroundNormalZ));
            if (double.IsFinite(normalLength) && normalLength > 0.000_001d)
            {
                _hasTerrainTelemetry = true;
                _surfaceFriction = environment.SurfaceFriction;
                _groundSlopeDegrees = RadiansToDegrees(Math.Acos(Math.Clamp(
                    environment.GroundNormalZ / normalLength,
                    -1d,
                    1d)));
            }
        }

        if (environment.HasStamina)
        {
            // Stamina chỉ là tín hiệu gain mềm; không đặt range gameplay cứng ở đây.
            _hasStaminaTelemetry = true;
            _stamina = environment.Stamina;
        }

        if (!environment.HasTickTelemetry)
        {
            return;
        }

        _usesExactCommandTick = true;
        _commandTick = environment.CommandTick;
        _lastLandedFraction = Math.Clamp(environment.LastLandedFraction, 0d, 1d);
        _lastJumpFraction = Math.Clamp(environment.LastJumpFraction, 0d, 1d);

        if (!_hasCommandTick)
        {
            _hasCommandTick = true;
            _lastCommandTick = environment.CommandTick;
            _lastLandedTick = environment.LastLandedTick;
            _lastJumpTick = environment.LastJumpTick;
            _lastCommandTickTimestamp = sampleTimestamp;
            _commandTicksSinceKinematicReset = Math.Max(1, _commandTicksSinceKinematicReset);
            _tickConfidence = Math.Max(_tickConfidence, 0.35d);
        }
        else if (environment.CommandTick > _lastCommandTick)
        {
            var commandDelta = environment.CommandTick - _lastCommandTick;
            var elapsedSeconds = Elapsed(_lastCommandTickTimestamp, sampleTimestamp).TotalSeconds;
            var perTickSeconds = elapsedSeconds / commandDelta;
            if (double.IsFinite(perTickSeconds) &&
                perTickSeconds is >= MinimumPhysicsTickSeconds and <= MaximumPhysicsTickSeconds)
            {
                var agreement = 1d - Math.Clamp(
                    Math.Abs(perTickSeconds - _estimatedPhysicsTickSeconds) / _estimatedPhysicsTickSeconds,
                    0d,
                    1d);
                _estimatedPhysicsTickSeconds = Lerp(_estimatedPhysicsTickSeconds, perTickSeconds, 0.4d);
                _tickConfidence = Lerp(_tickConfidence, Math.Max(0.5d, agreement), 0.35d);
            }
            else
            {
                _tickConfidence *= 0.75d;
            }

            _commandTicksSinceKinematicReset = Math.Min(
                int.MaxValue,
                _commandTicksSinceKinematicReset + Math.Min(commandDelta, _warmupSamples));
            _lastCommandTick = environment.CommandTick;
            _lastCommandTickTimestamp = sampleTimestamp;
        }

        _lastLandedTick = environment.LastLandedTick;
        _lastJumpTick = environment.LastJumpTick;
        var landedAgeTicks = environment.CommandTick - environment.LastLandedTick;
        if (environment.LastLandedTick >= 0 && landedAgeTicks is >= 0 and <= 4)
        {
            var tickAgeScore = 1d - (landedAgeTicks / 5d);
            var fractionPrecision = 0.9d + (0.1d * (1d - Math.Abs(0.5d - _lastLandedFraction) * 2d));
            _landingTimingConfidence = Math.Clamp(tickAgeScore * fractionPrecision, 0d, 1d);
        }
    }

    private FilteredGameMovementTelemetry DecorateEnvironment(FilteredGameMovementTelemetry snapshot) =>
        snapshot with
        {
            VelocityZ = _velocityZ,
            VerticalPhase = _verticalPhase,
            IsOnGround = _isOnGround,
            HasEnvironmentTelemetry = _hasEnvironmentTelemetry,
            HasTerrainTelemetry = _hasTerrainTelemetry,
            HasStaminaTelemetry = _hasStaminaTelemetry,
            HasOriginTelemetry = _hasOriginTelemetry,
            UsesExactCommandTick = _usesExactCommandTick,
            WasSurfing = _wasSurfing,
            IsJumpBoundary = _isJumpBoundary,
            SurfaceFriction = _surfaceFriction,
            GroundSlopeDegrees = _groundSlopeDegrees,
            Stamina = _stamina,
            OriginX = _originX,
            OriginY = _originY,
            CommandTick = _commandTick,
            LastLandedTick = _lastLandedTick,
            LastLandedFraction = _lastLandedFraction,
            LastJumpTick = _lastJumpTick,
            LastJumpFraction = _lastJumpFraction,
            LandingTimingConfidence = _landingTimingConfidence,
            EstimatedPhysicsTickInterval = TimeSpan.FromSeconds(_estimatedPhysicsTickSeconds),
        };

    private void Seed(double velocityX, double velocityY, double viewYawDegrees, long timestamp)
    {
        var yaw = NormalizeDegrees(viewYawDegrees);
        var heading = RadiansToDegrees(Math.Atan2(velocityY, velocityX));
        _lastTimestamp = timestamp;
        _lastVelocityChangeTimestamp = timestamp;
        _acceptedSamples = 1;
        _rawHistoryCount = 1;
        _rawPreviousX = velocityX;
        _rawPreviousY = velocityY;
        _rawPreviousYawNormalized = yaw;
        _rawPreviousYawUnwrapped = yaw;
        _rawPreviousHeadingNormalized = heading;
        _velocityX = velocityX;
        _velocityY = velocityY;
        _viewYawUnwrapped = yaw;
        _headingUnwrapped = heading;
        if (!_hasCommandTick)
        {
            _estimatedPhysicsTickSeconds = InitialPhysicsTickSeconds;
            _tickConfidence = 0.1d;
        }
    }

    private void ShiftRawHistory(
        double velocityX,
        double velocityY,
        double yawNormalized,
        double yawUnwrapped,
        double headingNormalized)
    {
        if (_rawHistoryCount >= 1)
        {
            _rawOlderX = _rawPreviousX;
            _rawOlderY = _rawPreviousY;
            _rawOlderYawUnwrapped = _rawPreviousYawUnwrapped;
        }

        _rawPreviousX = velocityX;
        _rawPreviousY = velocityY;
        _rawPreviousYawNormalized = yawNormalized;
        _rawPreviousYawUnwrapped = yawUnwrapped;
        _rawPreviousHeadingNormalized = headingNormalized;
        _rawHistoryCount = Math.Min(2, _rawHistoryCount + 1);
    }

    private void BeginCoherentLandingCarry(int commandTick)
    {
        _hasCoherentLandingCarry = true;
        _coherentLandingCommandTick = commandTick;
    }

    private void EndCoherentLandingCarry()
    {
        _hasCoherentLandingCarry = false;
        _coherentLandingCommandTick = -1;
    }

    private void ReseedCoherentGroundKinematics(
        double velocityX,
        double velocityY,
        double viewYawDegrees,
        long sampleTimestamp)
    {
        var yawNormalized = NormalizeDegrees(viewYawDegrees);
        var yawUnwrapped = _viewYawUnwrapped +
                           NormalizeDegrees(yawNormalized - NormalizeDegrees(_viewYawUnwrapped));
        var headingNormalized = RadiansToDegrees(Math.Atan2(velocityY, velocityX));
        var headingUnwrapped = _headingUnwrapped +
                               NormalizeDegrees(headingNormalized - NormalizeDegrees(_headingUnwrapped));

        _lastTimestamp = sampleTimestamp;
        _lastVelocityChangeTimestamp = sampleTimestamp;
        // Do not let either pre-contact sample participate in the first two
        // post-jump median windows. Exact tick/warm-count synchronization stays
        // intact; only the horizontal seed and derivatives are replaced.
        _rawHistoryCount = 0;
        _rawOlderX = 0d;
        _rawOlderY = 0d;
        _rawOlderYawUnwrapped = 0d;
        _rawPreviousX = velocityX;
        _rawPreviousY = velocityY;
        _rawPreviousYawNormalized = yawNormalized;
        _rawPreviousYawUnwrapped = yawUnwrapped;
        _rawPreviousHeadingNormalized = headingNormalized;
        _velocityX = velocityX;
        _velocityY = velocityY;
        _viewYawUnwrapped = yawUnwrapped;
        _headingUnwrapped = headingUnwrapped;
        ResetLandingDerivatives();
    }

    private void PrepareCoherentJumpBoundary()
    {
        _rawHistoryCount = 0;
        _rawOlderX = 0d;
        _rawOlderY = 0d;
        _rawOlderYawUnwrapped = 0d;
        ResetLandingDerivatives();
    }

    private void ResetLandingDerivatives()
    {
        _accelerationX = 0d;
        _accelerationY = 0d;
        _jerkMagnitude = 0d;
        _viewYawRate = 0d;
        _headingRate = 0d;
        _lastInnovationRatio = 0d;
    }

    private void UpdatePhysicsTickEstimate(double velocityX, double velocityY, long sampleTimestamp)
    {
        if (_preferExactTickForCurrentSample)
        {
            return;
        }

        if (Magnitude(velocityX - _rawPreviousX, velocityY - _rawPreviousY) < 0.25d)
        {
            return;
        }

        if (_lastVelocityChangeTimestamp > 0)
        {
            var changedAfterSeconds = Elapsed(_lastVelocityChangeTimestamp, sampleTimestamp).TotalSeconds;
            if (changedAfterSeconds >= MinimumPhysicsTickSeconds)
            {
                var multiples = Math.Max(1d, Math.Round(changedAfterSeconds / _estimatedPhysicsTickSeconds));
                var perTickSeconds = changedAfterSeconds / multiples;
                if (perTickSeconds is >= MinimumPhysicsTickSeconds and <= MaximumPhysicsTickSeconds)
                {
                    var agreement = 1d - Math.Clamp(
                        Math.Abs(perTickSeconds - _estimatedPhysicsTickSeconds) / _estimatedPhysicsTickSeconds,
                        0d,
                        1d);
                    _estimatedPhysicsTickSeconds = Lerp(_estimatedPhysicsTickSeconds, perTickSeconds, 0.2d);
                    _tickConfidence = Lerp(_tickConfidence, agreement, 0.2d);
                }
                else
                {
                    _tickConfidence *= 0.8d;
                }
            }
        }

        _lastVelocityChangeTimestamp = sampleTimestamp;
    }

    private FilteredGameMovementTelemetry BuildSnapshot(
        long nowTimestamp,
        GameMovementTelemetryPhase phase,
        GameMovementTelemetryFilterStatus status,
        bool sampleAccepted)
    {
        if (_lastTimestamp <= 0 || nowTimestamp < _lastTimestamp)
        {
            return Empty(status, _lastTimestamp, nowTimestamp, phase);
        }

        var age = Elapsed(_lastTimestamp, nowTimestamp);
        if (age > _maximumSampleAge)
        {
            return Empty(GameMovementTelemetryFilterStatus.Stale, _lastTimestamp, nowTimestamp, phase);
        }

        var tickPhase = 0d;
        var tickAnchor = _usesExactCommandTick
            ? _lastCommandTickTimestamp
            : _lastVelocityChangeTimestamp;
        if (tickAnchor > 0 && _estimatedPhysicsTickSeconds > 0d)
        {
            var sinceChange = Elapsed(tickAnchor, nowTimestamp).TotalSeconds;
            if (sinceChange >= 0d)
            {
                tickPhase = (sinceChange / _estimatedPhysicsTickSeconds) % 1d;
            }
        }

        var horizon = age + _actuationLead;
        if (_usesExactCommandTick && _tickConfidence >= 0.35d)
        {
            // Input phát giữa hai command tick sẽ được game consume ở biên kế
            // tiếp. Dự đoán tới biên đó thay vì luôn dùng lead 4 ms cố định.
            var untilNextTickSeconds = _estimatedPhysicsTickSeconds * (1d - tickPhase);
            if (untilNextTickSeconds <= 0.000_001d)
            {
                untilNextTickSeconds = _estimatedPhysicsTickSeconds;
            }

            var tickAlignedHorizon = age + TimeSpan.FromSeconds(untilNextTickSeconds);
            if (tickAlignedHorizon > horizon)
            {
                horizon = tickAlignedHorizon;
            }
        }

        if (horizon > _maximumPredictionHorizon)
        {
            horizon = _maximumPredictionHorizon;
        }

        var horizonSeconds = horizon.TotalSeconds;
        var predictedVelocityX = _velocityX + (_accelerationX * horizonSeconds);
        var predictedVelocityY = _velocityY + (_accelerationY * horizonSeconds);
        var predictedSpeed = Magnitude(predictedVelocityX, predictedVelocityY);
        if (!double.IsFinite(predictedSpeed) || predictedSpeed < _minimumHorizontalSpeed / 2d)
        {
            predictedVelocityX = _velocityX;
            predictedVelocityY = _velocityY;
            predictedSpeed = Magnitude(predictedVelocityX, predictedVelocityY);
        }
        else if (predictedSpeed > _maximumHorizontalSpeed)
        {
            var scale = _maximumHorizontalSpeed / predictedSpeed;
            predictedVelocityX *= scale;
            predictedVelocityY *= scale;
            predictedSpeed = _maximumHorizontalSpeed;
        }

        var accelerationHeading = RadiansToDegrees(Math.Atan2(predictedVelocityY, predictedVelocityX));
        var accelerationHeadingUnwrapped = _headingUnwrapped +
                                           NormalizeDegrees(accelerationHeading - NormalizeDegrees(_headingUnwrapped));
        var rateHeadingUnwrapped = _headingUnwrapped +
                                   (Math.Clamp(_headingRate, -_maximumHeadingRate, _maximumHeadingRate) * horizonSeconds);
        var predictedHeadingUnwrapped = Lerp(accelerationHeadingUnwrapped, rateHeadingUnwrapped, 0.35d);
        var predictedYawUnwrapped = _viewYawUnwrapped +
                                    (Math.Clamp(_viewYawRate, -_maximumYawRate, _maximumYawRate) * horizonSeconds);

        var accelerationRatio = Math.Clamp(Magnitude(_accelerationX, _accelerationY) / _maximumAcceleration, 0d, 1d);
        var jerkRatio = Math.Clamp(_jerkMagnitude / _maximumJerk, 0d, 1d);
        var angularRatio = Math.Max(
            Math.Clamp(Math.Abs(_viewYawRate) / _maximumYawRate, 0d, 1d),
            Math.Clamp(Math.Abs(_headingRate) / _maximumHeadingRate, 0d, 1d));
        var stability = 1d - Math.Clamp(
            (0.34d * _lastInnovationRatio) +
            (0.26d * accelerationRatio) +
            (0.18d * jerkRatio) +
            (0.22d * angularRatio),
            0d,
            1d);
        var effectiveWarmupSamples = _usesExactCommandTick
            ? Math.Min(_acceptedSamples, _commandTicksSinceKinematicReset)
            : _acceptedSamples;
        var warmup = Math.Clamp((effectiveWarmupSamples - 1d) / (_warmupSamples - 1d), 0d, 1d);
        var freshness = 1d - Math.Clamp(age.TotalSeconds / _maximumSampleAge.TotalSeconds, 0d, 1d);
        var confidence = Math.Clamp(
            warmup * freshness * (0.55d + (0.45d * stability)) * (0.85d + (0.15d * _tickConfidence)),
            0d,
            1d);

        var ready = effectiveWarmupSamples >= _warmupSamples &&
                    confidence >= _minimumConfidence &&
                    phase is not (GameMovementTelemetryPhase.GroundContact or GameMovementTelemetryPhase.Grounded);
        return DecorateEnvironment(new FilteredGameMovementTelemetry
        {
            IsReady = ready,
            SampleAccepted = sampleAccepted,
            Status = ready && status == GameMovementTelemetryFilterStatus.WarmingUp
                ? GameMovementTelemetryFilterStatus.Ready
                : status,
            Phase = phase,
            SampleTimestamp = _lastTimestamp,
            NowTimestamp = nowTimestamp,
            AcceptedSampleCount = _acceptedSamples,
            LandingSequence = _landingSequence,
            SampleAge = age,
            PredictionHorizon = horizon,
            VelocityX = _velocityX,
            VelocityY = _velocityY,
            HorizontalSpeed = Magnitude(_velocityX, _velocityY),
            AccelerationX = _accelerationX,
            AccelerationY = _accelerationY,
            AccelerationMagnitude = Magnitude(_accelerationX, _accelerationY),
            JerkMagnitude = _jerkMagnitude,
            ViewYawDegrees = NormalizeDegrees(_viewYawUnwrapped),
            RawViewYawDegrees = _rawPreviousYawNormalized,
            UnwrappedViewYawDegrees = _viewYawUnwrapped,
            VelocityHeadingDegrees = NormalizeDegrees(_headingUnwrapped),
            UnwrappedVelocityHeadingDegrees = _headingUnwrapped,
            ViewYawRateDegreesPerSecond = _viewYawRate,
            HeadingRateDegreesPerSecond = _headingRate,
            PredictedViewYawDegrees = NormalizeDegrees(predictedYawUnwrapped),
            PredictedVelocityHeadingDegrees = NormalizeDegrees(predictedHeadingUnwrapped),
            PredictedHorizontalSpeed = predictedSpeed,
            Confidence = confidence,
            TickConfidence = Math.Clamp(_tickConfidence, 0d, 1d),
            PhysicsTickPhase = Math.Clamp(tickPhase, 0d, 1d),
        });
    }

    private FilteredGameMovementTelemetry RejectAndReset(
        GameMovementTelemetryFilterStatus status,
        long sampleTimestamp,
        long nowTimestamp,
        GameMovementTelemetryPhase phase)
    {
        ResetState();
        return Empty(status, sampleTimestamp, nowTimestamp, phase);
    }

    private FilteredGameMovementTelemetry Empty(
        GameMovementTelemetryFilterStatus status,
        long sampleTimestamp,
        long nowTimestamp,
        GameMovementTelemetryPhase phase,
        bool shouldRebase = false) =>
        new()
        {
            Status = status,
            Phase = phase,
            SampleTimestamp = sampleTimestamp,
            NowTimestamp = nowTimestamp,
            LandingSequence = _landingSequence,
            ShouldRebase = shouldRebase,
        };

    private void ResetState(bool preserveTickSynchronization = false)
    {
        var hadCommandTick = _hasCommandTick;
        var lastCommandTick = _lastCommandTick;
        var lastLandedTick = _lastLandedTick;
        var lastJumpTick = _lastJumpTick;
        var lastCommandTickTimestamp = _lastCommandTickTimestamp;
        var estimatedPhysicsTickSeconds = _estimatedPhysicsTickSeconds;
        var tickConfidence = _tickConfidence;
        _lastTimestamp = 0;
        _lastVelocityChangeTimestamp = 0;
        _acceptedSamples = 0;
        _rawHistoryCount = 0;
        _rawOlderX = 0d;
        _rawOlderY = 0d;
        _rawOlderYawUnwrapped = 0d;
        _rawPreviousX = 0d;
        _rawPreviousY = 0d;
        _rawPreviousYawNormalized = 0d;
        _rawPreviousYawUnwrapped = 0d;
        _rawPreviousHeadingNormalized = 0d;
        _velocityX = 0d;
        _velocityY = 0d;
        _accelerationX = 0d;
        _accelerationY = 0d;
        _jerkMagnitude = 0d;
        _viewYawUnwrapped = 0d;
        _headingUnwrapped = 0d;
        _viewYawRate = 0d;
        _headingRate = 0d;
        _estimatedPhysicsTickSeconds = InitialPhysicsTickSeconds;
        _tickConfidence = 0d;
        _lastInnovationRatio = 0d;
        _commandTicksSinceKinematicReset = 0;
        _hasCoherentLandingCarry = false;
        _coherentLandingCommandTick = -1;
        _preserveHorizontalPipelineForCurrentGroundSample = false;
        _snapCurrentKinematicsForCurrentSample = false;
        _velocityZ = 0d;
        _isOnGround = null;
        _hasEnvironmentTelemetry = false;
        _hasTerrainTelemetry = false;
        _hasStaminaTelemetry = false;
        _hasOriginTelemetry = false;
        _usesExactCommandTick = false;
        _wasSurfing = false;
        _isJumpBoundary = false;
        _surfaceFriction = 0d;
        _groundSlopeDegrees = 0d;
        _stamina = 0d;
        _originX = 0d;
        _originY = 0d;
        _commandTick = -1;
        _lastLandedFraction = 0d;
        _lastJumpFraction = 0d;
        _landingTimingConfidence = 0d;
        _verticalPhase = GameMovementVerticalPhase.Unknown;

        if (preserveTickSynchronization && hadCommandTick)
        {
            _hasCommandTick = true;
            _lastCommandTick = lastCommandTick;
            _lastLandedTick = lastLandedTick;
            _lastJumpTick = lastJumpTick;
            _lastCommandTickTimestamp = lastCommandTickTimestamp;
            _estimatedPhysicsTickSeconds = estimatedPhysicsTickSeconds;
            _tickConfidence = tickConfidence;
        }
        else
        {
            _hasCommandTick = false;
            _lastCommandTick = -1;
            _lastLandedTick = -1;
            _lastJumpTick = -1;
            _lastCommandTickTimestamp = 0;
            _wasAirborne = false;
        }
    }

    private static TimeSpan Elapsed(long startTimestamp, long endTimestamp) =>
        TimeSpan.FromSeconds((endTimestamp - startTimestamp) / (double)Stopwatch.Frequency);

    private static bool NearlyEqual(double left, double right) =>
        Math.Abs(left - right) <= 0.000_001d;

    private static double Median(double first, double second, double third) =>
        first > second
            ? second > third ? second : Math.Min(first, third)
            : first > third ? first : Math.Min(second, third);

    private static double Lerp(double from, double to, double amount) => from + ((to - from) * amount);

    private static double Magnitude(double x, double y) => Math.Sqrt((x * x) + (y * y));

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
