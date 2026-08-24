using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services.BunnyHop;

/// <summary>
/// Open-loop air-strafe planner based on the Source AirAccelerate recurrence.
/// It carries predicted speed while recentering the unobserved velocity heading.
/// After a physical-steering hand-off it also compares mirrored orientations and
/// bounds predicted lateral route error. Delivered mouse steps are constrained by
/// angular-rate and absolute count caps.
/// </summary>
internal sealed class MomentumStrafePlanner
{
    internal const double DefaultMouseYawDegreesPerCount = 0.022d;
    internal static readonly TimeSpan DefaultPhysicsInterval = TimeSpan.FromMilliseconds(15.625d);

    private readonly double _mouseDegreesPerCount;
    private readonly int _maximumDeliveredMouseStep;
    private readonly int _stepsPerDirection;
    private readonly int _stepsPerHalfDirection;
    private readonly int _physicsTicksPerDirection;
    private readonly double _physicsSeconds;
    private readonly double _wishSpeed;
    private readonly double _airSpeedCap;
    private readonly double _airAcceleration;
    private readonly double _surfaceFriction;
    private readonly double _initialSpeed;

    private MomentumStrafeStep[] _cycle = [];
    private int _cycleIndex;
    private int _firstSide = -1;
    private bool _balanceLateralDrift;
    private double _pendingCycleEndSpeed;

    internal MomentumStrafePlanner(
        double sensitivity,
        TimeSpan directionHold,
        TimeSpan stepInterval,
        int maximumMouseStep,
        double maximumYawDegreesPerSecond = 48d,
        double initialSpeed = 250d,
        double wishSpeed = 250d,
        double airSpeedCap = 30d,
        double airAcceleration = 12d,
        double surfaceFriction = 1d,
        TimeSpan? physicsInterval = null,
        double mouseYawDegreesPerCount = DefaultMouseYawDegreesPerCount)
    {
        ValidateFiniteRange(sensitivity, 0.5d, 4d, nameof(sensitivity));
        ValidatePositive(initialSpeed, nameof(initialSpeed));
        ValidatePositive(wishSpeed, nameof(wishSpeed));
        ValidatePositive(airSpeedCap, nameof(airSpeedCap));
        ValidatePositive(airAcceleration, nameof(airAcceleration));
        ValidatePositive(surfaceFriction, nameof(surfaceFriction));
        ValidatePositive(mouseYawDegreesPerCount, nameof(mouseYawDegreesPerCount));
        ValidateFiniteRange(maximumYawDegreesPerSecond, 48d, 120d, nameof(maximumYawDegreesPerSecond));

        if (directionHold <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(directionHold));
        }

        if (stepInterval <= TimeSpan.Zero || stepInterval > directionHold / 2)
        {
            throw new ArgumentOutOfRangeException(nameof(stepInterval));
        }

        if (directionHold.Ticks % checked(stepInterval.Ticks * 2) != 0)
        {
            throw new ArgumentException(
                "Direction hold phải chia hết thành hai nửa có cùng số mouse step.",
                nameof(directionHold));
        }

        if (maximumMouseStep is < 1 or > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumMouseStep));
        }

        var resolvedPhysicsInterval = physicsInterval ?? DefaultPhysicsInterval;
        if (resolvedPhysicsInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(physicsInterval));
        }

        _mouseDegreesPerCount = checked(sensitivity * mouseYawDegreesPerCount);
        var rateLimitedMouseStep = checked((int)Math.Floor(
            (maximumYawDegreesPerSecond * stepInterval.TotalSeconds) / _mouseDegreesPerCount));
        if (rateLimitedMouseStep < 1)
        {
            throw new ArgumentException(
                "Yaw-rate cap quá thấp để phát một raw mouse count ở sensitivity và mouse-step interval đã chọn.",
                nameof(maximumYawDegreesPerSecond));
        }

        _maximumDeliveredMouseStep = Math.Min(maximumMouseStep, rateLimitedMouseStep);
        _stepsPerDirection = checked((int)(directionHold.Ticks / stepInterval.Ticks));
        _stepsPerHalfDirection = _stepsPerDirection / 2;
        _physicsTicksPerDirection = checked(2 * Math.Max(1, (int)Math.Round(
            directionHold.TotalSeconds / (2d * resolvedPhysicsInterval.TotalSeconds),
            MidpointRounding.AwayFromZero)));
        _physicsSeconds = resolvedPhysicsInterval.TotalSeconds;
        _wishSpeed = wishSpeed;
        _airSpeedCap = airSpeedCap;
        _airAcceleration = airAcceleration;
        _surfaceFriction = surfaceFriction;
        _initialSpeed = initialSpeed;

        RebaseAtCurrentView();
    }

    internal int OffsetX { get; private set; }

    internal int CompletedCycles { get; private set; }

    internal double PredictedSpeed { get; private set; }

    internal double CurrentCycleExtremumDegrees { get; private set; }

    /// <summary>One means the ideal path fit both delivery caps; lower values are a reduced-gain fallback.</summary>
    internal double CurrentCycleGainScale { get; private set; }

    internal double CurrentCyclePredictedForwardDistance { get; private set; }

    internal double CurrentCycleUnassistedForwardDistance { get; private set; }

    internal double CurrentCyclePredictedLateralDistance { get; private set; }

    /// <summary>
    /// Lateral displacement tích lũy tương đối với baseline hiện tại. Sau physical
    /// hand-off, planner dùng giá trị này để giữ route error bị chặn.
    /// </summary>
    internal double PredictedLateralOffset { get; private set; }

    internal int StepsPerCycle => checked(_stepsPerDirection * 2);

    internal void Reset() => RebaseAtCurrentView();

    /// <summary>
    /// Bỏ quỹ đạo đang dở và xem hướng camera hiện tại là mốc count 0 mới.
    /// Phương thức này chỉ thay đổi planner; nó không phát mouse MOVE bù offset cũ.
    /// Vì không quan sát được velocity thật sau khi người chơi rẽ, dự đoán tốc độ
    /// được đưa về mức ban đầu bảo thủ trước khi dựng một S-curve mới.
    /// </summary>
    internal void RebaseAtCurrentView()
    {
        RebaseAtCurrentView(firstSide: -1, balanceLateralDrift: false);
    }

    /// <summary>
    /// Lấy hướng camera cuối làm baseline mới và bắt đầu S-curve ở phía đối diện
    /// với A/D vật lý cuối. Cung đối ứng hấp thụ lateral momentum còn sót lại thay
    /// vì luôn cộng thêm một nửa cung trái sau mỗi lần người chơi trả tay.
    /// </summary>
    internal void RebaseAfterPhysicalSteering(MovementKeys physicalDirection)
    {
        var physicalSide = physicalDirection switch
        {
            MovementKeys.Left => -1,
            MovementKeys.Right => 1,
            _ => throw new ArgumentOutOfRangeException(nameof(physicalDirection)),
        };

        RebaseAtCurrentView(firstSide: -physicalSide, balanceLateralDrift: true);
    }

    private void RebaseAtCurrentView(int firstSide, bool balanceLateralDrift)
    {
        if (firstSide is not (-1 or 1))
        {
            throw new ArgumentOutOfRangeException(nameof(firstSide));
        }

        _firstSide = firstSide;
        _balanceLateralDrift = balanceLateralDrift;
        OffsetX = 0;
        CompletedCycles = 0;
        PredictedSpeed = _initialSpeed;
        PredictedLateralOffset = 0d;
        _cycleIndex = 0;
        BuildCycle();
    }

    internal MomentumStrafeStep NextStep()
    {
        var planned = PeekNextStep();
        CommitNextStep();
        return planned;
    }

    /// <summary>
    /// Returns the next planner step without consuming its phase. Memory handoff
    /// waits and stale-route holds use this so an outage cannot silently rotate
    /// the S-curve to an arbitrary side before actuation resumes.
    /// </summary>
    internal MomentumStrafeStep PeekNextStep()
    {
        if (_cycleIndex >= _cycle.Length)
        {
            if (_balanceLateralDrift)
            {
                _firstSide = SelectRouteCorrectingFirstSide();
            }

            BuildCycle();
        }

        var planned = _cycle[_cycleIndex];
        var prospectiveOffsetX = checked(OffsetX + planned.MouseDeltaX);
        var prospectiveSpeed = planned.CompletesCycle
            ? _pendingCycleEndSpeed
            : PredictedSpeed;
        return planned with
        {
            OffsetX = prospectiveOffsetX,
            PredictedSpeed = prospectiveSpeed,
        };
    }

    /// <summary>Consumes exactly the step most recently available through PeekNextStep.</summary>
    internal void CommitNextStep()
    {
        if (_cycleIndex >= _cycle.Length)
        {
            if (_balanceLateralDrift)
            {
                _firstSide = SelectRouteCorrectingFirstSide();
            }

            BuildCycle();
        }

        var planned = _cycle[_cycleIndex++];
        OffsetX = checked(OffsetX + planned.MouseDeltaX);
        if (planned.CompletesCycle)
        {
            if (OffsetX != 0)
            {
                throw new InvalidOperationException("Momentum cycle không khép về count 0.");
            }

            PredictedSpeed = _pendingCycleEndSpeed;
            PredictedLateralOffset += CurrentCyclePredictedLateralDistance;
            CompletedCycles++;
        }
    }

    private int SelectRouteCorrectingFirstSide()
    {
        // Ở speed cao, count quantization có thể làm dấu lateral displacement đổi
        // ngay cả khi orientation không đổi. Vì vậy phải mô phỏng cả hai candidate
        // tại speed hiện tại, không suy dấu từ Left/Right. Chọn candidate có route
        // error sau cycle nhỏ nhất; tie thì đổi handedness để không giữ bias cố định.
        var previousFirstSide = _firstSide;
        var leftDistance = PredictLateralDistanceForFirstSide(-1);
        var rightDistance = PredictLateralDistanceForFirstSide(1);
        var leftError = Math.Abs(PredictedLateralOffset + leftDistance);
        var rightError = Math.Abs(PredictedLateralOffset + rightDistance);
        const double tieTolerance = 0.000_001d;

        if (Math.Abs(leftError - rightError) <= tieTolerance)
        {
            return -previousFirstSide;
        }

        return leftError < rightError ? -1 : 1;
    }

    private double PredictLateralDistanceForFirstSide(int firstSide)
    {
        var savedFirstSide = _firstSide;
        try
        {
            _firstSide = firstSide;
            var physicsSides = BuildPhysicsSides();
            var rawYaw = BuildIdealYawKeyframes(PredictedSpeed, physicsSides);
            var correctedYaw = InterpolateAndClose(rawYaw, StepsPerCycle);
            var (positions, _) = FitCountsToDeliveryCaps(correctedYaw);
            return SimulateDeliveredCycle(PredictedSpeed, positions, physicsSides).LateralDistance;
        }
        finally
        {
            _firstSide = savedFirstSide;
        }
    }

    private void BuildCycle()
    {
        if (OffsetX != 0)
        {
            throw new InvalidOperationException("Chỉ được dựng cycle mới từ offset 0.");
        }

        var physicsSides = BuildPhysicsSides();
        var rawYaw = BuildIdealYawKeyframes(PredictedSpeed, physicsSides);
        var correctedYaw = InterpolateAndClose(rawYaw, StepsPerCycle);
        var (positions, gainScale) = FitCountsToDeliveryCaps(correctedYaw);
        var prediction = SimulateDeliveredCycle(PredictedSpeed, positions, physicsSides);
        var unassistedForwardDistance = PredictedSpeed * physicsSides.Length * _physicsSeconds;
        if (!(prediction.EndSpeed > PredictedSpeed) ||
            !double.IsFinite(prediction.EndSpeed) ||
            !double.IsFinite(prediction.ForwardDistance) ||
            !double.IsFinite(prediction.LateralDistance))
        {
            throw new InvalidOperationException(
                "Cấu hình mouse hiện tại không tạo được predicted air-speed gain an toàn.");
        }

        var steps = new MomentumStrafeStep[StepsPerCycle];
        for (var index = 0; index < steps.Length; index++)
        {
            var movement = SideForOutputStep(index) < 0 ? MovementKeys.Left : MovementKeys.Right;
            var delta = checked(positions[index + 1] - positions[index]);
            steps[index] = new MomentumStrafeStep(
                movement,
                delta,
                movement == MovementKeys.Left ? StraightComboPhase.LeftArc : StraightComboPhase.RightArc,
                positions[index + 1],
                index == steps.Length - 1,
                PredictedSpeed,
                positions.Max(static value => Math.Abs(value)) * _mouseDegreesPerCount,
                gainScale);
        }

        _cycle = steps;
        _cycleIndex = 0;
        _pendingCycleEndSpeed = prediction.EndSpeed;
        CurrentCycleExtremumDegrees = positions.Max(static value => Math.Abs(value)) * _mouseDegreesPerCount;
        CurrentCycleGainScale = gainScale;
        CurrentCyclePredictedForwardDistance = prediction.ForwardDistance;
        CurrentCycleUnassistedForwardDistance = unassistedForwardDistance;
        CurrentCyclePredictedLateralDistance = prediction.LateralDistance;
    }

    private int[] BuildPhysicsSides()
    {
        var half = _physicsTicksPerDirection / 2;
        var sides = new int[checked(_physicsTicksPerDirection * 2)];
        for (var index = 0; index < sides.Length; index++)
        {
            sides[index] = index < half || index >= half + _physicsTicksPerDirection
                ? _firstSide
                : -_firstSide;
        }

        return sides;
    }

    private double[] BuildIdealYawKeyframes(double startingSpeed, int[] sides)
    {
        var velocityX = startingSpeed;
        var velocityY = 0d;
        var yaw = new double[sides.Length + 1];

        for (var index = 0; index < sides.Length; index++)
        {
            var speed = Magnitude(velocityX, velocityY);
            var heading = Math.Atan2(velocityY, velocityX);
            var accelerationBudget = AccelerationBudget();
            var optimalProjection = Math.Clamp(
                Math.Max(_airSpeedCap - accelerationBudget, 0d),
                0d,
                Math.Min(_airSpeedCap, speed));
            var cameraLead = speed > 0d ? Math.Asin(optimalProjection / speed) : 0d;
            var viewYaw = heading - (sides[index] * cameraLead);
            yaw[index] = RadiansToDegrees(viewYaw);

            ApplyAirAcceleration(
                ref velocityX,
                ref velocityY,
                viewYaw,
                sides[index],
                accelerationBudget);
        }

        var finalSpeed = Magnitude(velocityX, velocityY);
        var finalHeading = Math.Atan2(velocityY, velocityX);
        var finalProjection = Math.Clamp(
            Math.Max(_airSpeedCap - AccelerationBudget(), 0d),
            0d,
            Math.Min(_airSpeedCap, finalSpeed));
        // Cycle hiện tại kết thúc bằng cùng side mà nó bắt đầu.
        yaw[^1] = RadiansToDegrees(
            finalHeading - (_firstSide * Math.Asin(finalProjection / finalSpeed)));
        return yaw;
    }

    private static double[] InterpolateAndClose(double[] keyframes, int outputSteps)
    {
        var result = new double[outputSteps + 1];
        var start = keyframes[0];
        var endDrift = keyframes[^1] - start;

        for (var index = 0; index <= outputSteps; index++)
        {
            var progress = index / (double)outputSteps;
            var keyPosition = progress * (keyframes.Length - 1);
            var lower = Math.Min(keyframes.Length - 2, (int)Math.Floor(keyPosition));
            var fraction = keyPosition - lower;
            var raw = keyframes[lower] + ((keyframes[lower + 1] - keyframes[lower]) * fraction);
            var smoothClosure = progress * progress * (3d - (2d * progress));
            result[index] = (raw - start) - (smoothClosure * endDrift);
        }

        result[0] = 0d;
        result[^1] = 0d;
        return result;
    }

    private (int[] Positions, double GainScale) FitCountsToDeliveryCaps(double[] yawDegrees)
    {
        var full = QuantizePositions(yawDegrees, 1d);
        if (RequiredStep(full) <= _maximumDeliveredMouseStep)
        {
            return (full, 1d);
        }

        var lower = 0d;
        var upper = 1d;
        for (var iteration = 0; iteration < 56; iteration++)
        {
            var candidate = (lower + upper) / 2d;
            if (RequiredStep(QuantizePositions(yawDegrees, candidate)) <= _maximumDeliveredMouseStep)
            {
                lower = candidate;
            }
            else
            {
                upper = candidate;
            }
        }

        var reduced = QuantizePositions(yawDegrees, lower);
        if (RequiredStep(reduced) > _maximumDeliveredMouseStep)
        {
            throw new InvalidOperationException("Không thể fit momentum trajectory vào yaw-rate/count cap.");
        }

        return (reduced, lower);
    }

    private int[] QuantizePositions(double[] yawDegrees, double gainScale)
    {
        var positions = new int[yawDegrees.Length];
        for (var index = 1; index < positions.Length - 1; index++)
        {
            positions[index] = checked((int)Math.Round(
                (yawDegrees[index] * gainScale) / _mouseDegreesPerCount,
                MidpointRounding.AwayFromZero));
        }

        // Absolute positions make closure exact even after count quantization.
        positions[0] = 0;
        positions[^1] = 0;
        return positions;
    }

    private DeliveredCyclePrediction SimulateDeliveredCycle(
        double startingSpeed,
        int[] positions,
        int[] sides)
    {
        var velocityX = startingSpeed;
        var velocityY = 0d;
        var forwardDistance = 0d;
        var lateralDistance = 0d;
        var accelerationBudget = AccelerationBudget();

        for (var tick = 0; tick < sides.Length; tick++)
        {
            var normalizedOutputIndex = checked((int)Math.Round(
                tick * (StepsPerCycle / (double)sides.Length),
                MidpointRounding.AwayFromZero));
            normalizedOutputIndex = Math.Clamp(normalizedOutputIndex, 0, positions.Length - 1);
            var deliveredYaw = DegreesToRadians(positions[normalizedOutputIndex] * _mouseDegreesPerCount);
            ApplyAirAcceleration(
                ref velocityX,
                ref velocityY,
                deliveredYaw,
                sides[tick],
                accelerationBudget);
            forwardDistance += velocityX * _physicsSeconds;
            lateralDistance += velocityY * _physicsSeconds;
        }

        return new DeliveredCyclePrediction(
            Magnitude(velocityX, velocityY),
            forwardDistance,
            lateralDistance);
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
        if (addSpeed <= 0d)
        {
            return;
        }

        var applied = Math.Min(accelerationBudget, addSpeed);
        velocityX += applied * wishX;
        velocityY += applied * wishY;
    }

    private double AccelerationBudget() =>
        _airAcceleration * _wishSpeed * _physicsSeconds * _surfaceFriction;

    private int SideForOutputStep(int index) =>
        index < _stepsPerHalfDirection ||
        index >= _stepsPerHalfDirection + _stepsPerDirection
            ? _firstSide
            : -_firstSide;

    private static int RequiredStep(int[] positions)
    {
        var maximum = 0;
        for (var index = 1; index < positions.Length; index++)
        {
            maximum = Math.Max(maximum, Math.Abs(positions[index] - positions[index - 1]));
        }

        return maximum;
    }

    private static double DegreesToRadians(double value) => value * (Math.PI / 180d);

    private static double RadiansToDegrees(double value) => value * (180d / Math.PI);

    private static double Magnitude(double x, double y) => Math.Sqrt((x * x) + (y * y));

    private static void ValidatePositive(double value, string name)
    {
        if (!double.IsFinite(value) || value <= 0d)
        {
            throw new ArgumentOutOfRangeException(name);
        }
    }

    private static void ValidateFiniteRange(double value, double minimum, double maximum, string name)
    {
        if (!double.IsFinite(value) || value < minimum || value > maximum)
        {
            throw new ArgumentOutOfRangeException(name);
        }
    }

    private readonly record struct DeliveredCyclePrediction(
        double EndSpeed,
        double ForwardDistance,
        double LateralDistance);
}

internal readonly record struct MomentumStrafeStep(
    MovementKeys Movement,
    int MouseDeltaX,
    StraightComboPhase Phase,
    int OffsetX,
    bool CompletesCycle,
    double PredictedSpeed,
    double PredictedExtremumDegrees,
    double GainScale);
