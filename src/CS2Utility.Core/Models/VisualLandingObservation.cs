namespace CS2Utility.Core.Models;

/// <summary>
/// Kết quả cực bảo thủ của nguồn quan sát tiếp đất. <see cref="Unknown"/> bao gồm cả
/// trường hợp đang làm nóng, chưa có local player và lần đọc memory không hợp lệ.
/// </summary>
public enum VisualLandingState
{
    Unknown,
    ContactLikely,
}

/// <summary>
/// Các trường môi trường/tick tùy chọn được đọc từ movement-services của local pawn.
/// Toàn bộ layout mở rộng bị vô hiệu hóa khi build client.dll không khớp profile đã
/// xác minh; telemetry velocity/yaw cơ bản vẫn có thể tiếp tục hoạt động độc lập.
/// </summary>
public readonly record struct GameMovementEnvironmentTelemetry
{
    public GameMovementEnvironmentTelemetry(
        double fallVelocity,
        double groundNormalX,
        double groundNormalY,
        double groundNormalZ,
        double surfaceFriction,
        double stamina,
        double oldOriginZ,
        int commandTick,
        int lastLandedTick,
        double lastLandedFraction,
        int lastJumpTick,
        double lastJumpFraction,
        double maxJumpHeightLastJump,
        double velocityMultiplierAtJumpStart,
        bool wasSurfing,
        bool hasGroundSurface = true,
        bool hasStamina = true,
        bool hasTickTelemetry = true,
        bool hasOldOrigin = true,
        double oldOriginX = 0d,
        double oldOriginY = 0d)
    {
        ValidateFinite(fallVelocity, nameof(fallVelocity));
        ValidateFinite(groundNormalX, nameof(groundNormalX));
        ValidateFinite(groundNormalY, nameof(groundNormalY));
        ValidateFinite(groundNormalZ, nameof(groundNormalZ));
        ValidateFinite(surfaceFriction, nameof(surfaceFriction));
        ValidateFinite(stamina, nameof(stamina));
        ValidateFinite(oldOriginX, nameof(oldOriginX));
        ValidateFinite(oldOriginY, nameof(oldOriginY));
        ValidateFinite(oldOriginZ, nameof(oldOriginZ));
        ValidateFinite(lastLandedFraction, nameof(lastLandedFraction));
        ValidateFinite(lastJumpFraction, nameof(lastJumpFraction));
        ValidateFinite(maxJumpHeightLastJump, nameof(maxJumpHeightLastJump));
        ValidateFinite(velocityMultiplierAtJumpStart, nameof(velocityMultiplierAtJumpStart));

        FallVelocity = fallVelocity;
        GroundNormalX = groundNormalX;
        GroundNormalY = groundNormalY;
        GroundNormalZ = groundNormalZ;
        SurfaceFriction = surfaceFriction;
        Stamina = stamina;
        OldOriginX = oldOriginX;
        OldOriginY = oldOriginY;
        OldOriginZ = oldOriginZ;
        CommandTick = commandTick;
        LastLandedTick = lastLandedTick;
        LastLandedFraction = lastLandedFraction;
        LastJumpTick = lastJumpTick;
        LastJumpFraction = lastJumpFraction;
        MaxJumpHeightLastJump = maxJumpHeightLastJump;
        VelocityMultiplierAtJumpStart = velocityMultiplierAtJumpStart;
        WasSurfing = wasSurfing;
        HasGroundSurface = hasGroundSurface;
        HasStamina = hasStamina;
        HasTickTelemetry = hasTickTelemetry;
        HasOldOrigin = hasOldOrigin;
    }

    public double FallVelocity { get; }

    public double GroundNormalX { get; }

    public double GroundNormalY { get; }

    public double GroundNormalZ { get; }

    public double SurfaceFriction { get; }

    public double Stamina { get; }

    /// <summary>
    /// Previous simulation X coordinate from m_vOldOrigin. Consumers must account
    /// for the one-simulation-step lag before using it as a world-space anchor.
    /// </summary>
    public double OldOriginX { get; }

    /// <summary>
    /// Previous simulation Y coordinate from m_vOldOrigin. Consumers must account
    /// for the one-simulation-step lag before using it as a world-space anchor.
    /// </summary>
    public double OldOriginY { get; }

    /// <summary>
    /// Previous simulation origin from m_vOldOrigin. This is intentionally not named
    /// "origin": it must not be treated as the pawn's current world position.
    /// </summary>
    public double OldOriginZ { get; }

    public int CommandTick { get; }

    public int LastLandedTick { get; }

    public double LastLandedFraction { get; }

    public int LastJumpTick { get; }

    public double LastJumpFraction { get; }

    public double MaxJumpHeightLastJump { get; }

    public double VelocityMultiplierAtJumpStart { get; }

    public bool WasSurfing { get; }

    public bool HasGroundSurface { get; }

    public bool HasStamina { get; }

    public bool HasTickTelemetry { get; }

    public bool HasOldOrigin { get; }

    public double GroundSlopeDegrees
    {
        get
        {
            var length = Math.Sqrt(
                (GroundNormalX * GroundNormalX) +
                (GroundNormalY * GroundNormalY) +
                (GroundNormalZ * GroundNormalZ));
            if (!double.IsFinite(length) || length <= 1e-9)
            {
                return 0d;
            }

            var normalizedZ = GroundNormalZ / length;
            return Math.Acos(Math.Clamp(normalizedZ, -1d, 1d)) * (180d / Math.PI);
        }
    }

    private static void ValidateFinite(double value, string name)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(name);
        }
    }
}

/// <summary>
/// Telemetry chuyển động tùy chọn đọc cùng mẫu on-ground. Reader chỉ tạo giá trị này
/// khi cả velocity ngang và camera yaw đều hữu hạn, nằm trong giới hạn hợp lý và thuộc
/// cùng một local-pawn snapshot ổn định.
/// </summary>
public readonly record struct GameMovementTelemetry
{
    public GameMovementTelemetry(double velocityX, double velocityY, double viewYawDegrees)
        : this(
            velocityX,
            velocityY,
            velocityZ: 0d,
            viewYawDegrees,
            isOnGround: null,
            environment: null)
    {
    }

    public GameMovementTelemetry(
        double velocityX,
        double velocityY,
        double velocityZ,
        double viewYawDegrees,
        bool? isOnGround,
        GameMovementEnvironmentTelemetry? environment = null)
    {
        if (!double.IsFinite(velocityX))
        {
            throw new ArgumentOutOfRangeException(nameof(velocityX));
        }

        if (!double.IsFinite(velocityY))
        {
            throw new ArgumentOutOfRangeException(nameof(velocityY));
        }

        if (!double.IsFinite(velocityZ))
        {
            throw new ArgumentOutOfRangeException(nameof(velocityZ));
        }

        if (!double.IsFinite(viewYawDegrees))
        {
            throw new ArgumentOutOfRangeException(nameof(viewYawDegrees));
        }

        VelocityX = velocityX;
        VelocityY = velocityY;
        VelocityZ = velocityZ;
        ViewYawDegrees = viewYawDegrees;
        IsOnGround = isOnGround;
        Environment = environment;
    }

    public double VelocityX { get; }

    public double VelocityY { get; }

    public double VelocityZ { get; }

    public double ViewYawDegrees { get; }

    public bool? IsOnGround { get; }

    public GameMovementEnvironmentTelemetry? Environment { get; }

    public bool HasEnvironmentTelemetry => Environment.HasValue;

    public double HorizontalSpeed => Math.Sqrt((VelocityX * VelocityX) + (VelocityY * VelocityY));

    public double VelocityHeadingDegrees => Math.Atan2(VelocityY, VelocityX) * (180d / Math.PI);

    public double HeadingErrorDegrees => NormalizeDegrees(VelocityHeadingDegrees - ViewYawDegrees);

    public double? Stamina => Environment is { HasStamina: true } environment
        ? environment.Stamina
        : null;

    public double? GroundSlopeDegrees => Environment is { HasGroundSurface: true } environment
        ? environment.GroundSlopeDegrees
        : null;

    public double? SurfaceFriction => Environment is { HasGroundSurface: true } environment
        ? environment.SurfaceFriction
        : null;

    public int? CommandTick => Environment is { HasTickTelemetry: true } environment
        ? environment.CommandTick
        : null;

    public int? LastLandedTick => Environment is { HasTickTelemetry: true } environment
        ? environment.LastLandedTick
        : null;

    public double? LastLandedFraction => Environment is { HasTickTelemetry: true } environment
        ? environment.LastLandedFraction
        : null;

    public int? LastJumpTick => Environment is { HasTickTelemetry: true } environment
        ? environment.LastJumpTick
        : null;

    public bool WasSurfing => Environment?.WasSurfing == true;

    private static double NormalizeDegrees(double value)
    {
        var normalized = Math.IEEERemainder(value, 360d);
        return normalized == -180d ? 180d : normalized;
    }
}

/// <summary>
/// Snapshot trạng thái của nguồn quan sát. Timestamp dùng cùng miền đơn điệu với
/// <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/> để phía gọi tự loại quan sát
/// đã cũ trước khi cân nhắc điều chỉnh nhịp.
/// </summary>
public sealed record VisualLandingObservation
{
    public VisualLandingObservation(
        VisualLandingState state,
        double confidence,
        long timestamp,
        bool isSupported,
        bool isValid,
        string? diagnosticCode = null,
        GameMovementTelemetry? movementTelemetry = null,
        long readStartTimestamp = 0,
        long readEndTimestamp = 0)
    {
        if (!Enum.IsDefined(state))
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }

        if (!double.IsFinite(confidence) || confidence is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(confidence), confidence, "Độ tin cậy phải nằm trong khoảng 0–1.");
        }

        if (state == VisualLandingState.ContactLikely && (!isSupported || !isValid))
        {
            throw new ArgumentException("ContactLikely chỉ hợp lệ khi nguồn quan sát được hỗ trợ và mẫu đọc hợp lệ.");
        }

        if (readStartTimestamp < 0 || readEndTimestamp < 0 ||
            (readStartTimestamp == 0) != (readEndTimestamp == 0) ||
            readEndTimestamp < readStartTimestamp ||
            (readEndTimestamp > 0 && timestamp != readEndTimestamp))
        {
            throw new ArgumentException(
                "Read window phải là 0/0 hoặc start > 0, end >= start và timestamp == end.");
        }

        State = state;
        Confidence = confidence;
        Timestamp = timestamp;
        IsSupported = isSupported;
        IsValid = isValid;
        DiagnosticCode = diagnosticCode;
        MovementTelemetry = movementTelemetry;
        ReadStartTimestamp = readStartTimestamp;
        ReadEndTimestamp = readEndTimestamp;
    }

    public VisualLandingState State { get; }

    public double Confidence { get; }

    public long Timestamp { get; }

    public bool IsSupported { get; }

    public bool IsValid { get; }

    /// <summary>Mã ngắn ổn định để log/test; không phải chuỗi hiển thị trực tiếp cho người dùng.</summary>
    public string? DiagnosticCode { get; }

    /// <summary>
    /// Mốc đơn điệu ngay trước lần RPM đầu tiên tạo movement snapshot.
    /// Bằng 0 khi observation không đến từ một read window hoàn chỉnh.
    /// </summary>
    public long ReadStartTimestamp { get; }

    /// <summary>
    /// Mốc đơn điệu ngay sau khi toàn bộ RPM của movement snapshot kết thúc.
    /// Khi có read window, <see cref="Timestamp"/> bằng chính giá trị này.
    /// </summary>
    public long ReadEndTimestamp { get; }

    public bool HasReadWindow => ReadStartTimestamp > 0;

    /// <summary>
    /// Dữ liệu velocity/yaw chỉ có khi resolver và toàn bộ lần đọc tùy chọn thành công.
    /// Landing vẫn có thể <see cref="IsValid"/> khi các trường này không khả dụng.
    /// </summary>
    public GameMovementTelemetry? MovementTelemetry { get; }

    public bool HasMovementTelemetry => MovementTelemetry.HasValue;

    public double VelocityX => MovementTelemetry?.VelocityX ?? 0d;

    public double VelocityY => MovementTelemetry?.VelocityY ?? 0d;

    public double VelocityZ => MovementTelemetry?.VelocityZ ?? 0d;

    public double ViewYawDegrees => MovementTelemetry?.ViewYawDegrees ?? 0d;

    public double HorizontalSpeed => MovementTelemetry?.HorizontalSpeed ?? 0d;

    public double VelocityHeadingDegrees => MovementTelemetry?.VelocityHeadingDegrees ?? 0d;

    public double HeadingErrorDegrees => MovementTelemetry?.HeadingErrorDegrees ?? 0d;

    public bool HasEnvironmentTelemetry => MovementTelemetry?.HasEnvironmentTelemetry == true;

    public double? Stamina => MovementTelemetry?.Stamina;

    public double? GroundSlopeDegrees => MovementTelemetry?.GroundSlopeDegrees;

    public double? SurfaceFriction => MovementTelemetry?.SurfaceFriction;

    public int? CommandTick => MovementTelemetry?.CommandTick;

    public int? LastLandedTick => MovementTelemetry?.LastLandedTick;

    public bool IsContactLikely => State == VisualLandingState.ContactLikely;

    public static VisualLandingObservation Unknown(
        long timestamp,
        bool isSupported,
        bool isValid,
        string? diagnosticCode = null,
        GameMovementTelemetry? movementTelemetry = null,
        long readStartTimestamp = 0,
        long readEndTimestamp = 0) =>
        new(
            VisualLandingState.Unknown,
            0,
            timestamp,
            isSupported,
            isValid,
            diagnosticCode,
            movementTelemetry,
            readStartTimestamp,
            readEndTimestamp);
}
