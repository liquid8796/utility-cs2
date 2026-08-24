namespace CS2Utility.Core.Models;

/// <summary>
/// Khoảng trống đã sweep bằng player hull, tính theo world unit. Khi không gặp vật cản
/// trong probe horizon, clearance bằng chính độ dài probe thay vì vô cực. Observation
/// không hợp lệ tuyệt đối không được dùng để thay đổi A/D, mouse hoặc nhịp Space.
/// </summary>
public sealed record MapObstacleObservation
{
    private const double LegacyForwardCorridorClearance = 1_000_000d;

    public MapObstacleObservation(
        string? currentMapName,
        bool isSupported,
        bool isValid,
        string diagnosticCode,
        long timestamp,
        double leftClearance,
        double rightClearance,
        double forwardClearance,
        double overheadObstacleClearance,
        double leftOverheadClearance,
        double rightOverheadClearance,
        int? sourceCommandTick = null,
        ulong? sourceSnapshotIdentity = null,
        double? forwardLeftClearance = null,
        double? forwardRightClearance = null,
        double? sourceOriginX = null,
        double? sourceOriginY = null,
        double? probeForwardX = null,
        double? probeForwardY = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(diagnosticCode);
        if (timestamp < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(timestamp));
        }

        ValidateClearance(leftClearance, nameof(leftClearance));
        ValidateClearance(rightClearance, nameof(rightClearance));
        ValidateClearance(forwardClearance, nameof(forwardClearance));
        ValidateClearance(overheadObstacleClearance, nameof(overheadObstacleClearance));
        ValidateClearance(leftOverheadClearance, nameof(leftOverheadClearance));
        ValidateClearance(rightOverheadClearance, nameof(rightOverheadClearance));
        // Estimators compiled against the original six-probe contract do not know
        // these two optional corridors. Keep that compatibility path fail-open;
        // center-forward and pure lateral probes still retain their old authority.
        var resolvedForwardLeftClearance =
            forwardLeftClearance ?? LegacyForwardCorridorClearance;
        var resolvedForwardRightClearance =
            forwardRightClearance ?? LegacyForwardCorridorClearance;
        ValidateClearance(resolvedForwardLeftClearance, nameof(forwardLeftClearance));
        ValidateClearance(resolvedForwardRightClearance, nameof(forwardRightClearance));
        ValidateOptionalFinite(sourceOriginX, nameof(sourceOriginX));
        ValidateOptionalFinite(sourceOriginY, nameof(sourceOriginY));
        ValidateOptionalFinite(probeForwardX, nameof(probeForwardX));
        ValidateOptionalFinite(probeForwardY, nameof(probeForwardY));

        CurrentMapName = string.IsNullOrWhiteSpace(currentMapName) ? null : currentMapName.Trim();
        IsSupported = isSupported;
        IsValid = isValid;
        DiagnosticCode = diagnosticCode;
        Timestamp = timestamp;
        LeftClearance = leftClearance;
        RightClearance = rightClearance;
        ForwardClearance = forwardClearance;
        OverheadObstacleClearance = overheadObstacleClearance;
        LeftOverheadClearance = leftOverheadClearance;
        RightOverheadClearance = rightOverheadClearance;
        ForwardLeftClearance = resolvedForwardLeftClearance;
        ForwardRightClearance = resolvedForwardRightClearance;
        SourceCommandTick = sourceCommandTick;
        SourceSnapshotIdentity = sourceSnapshotIdentity;
        SourceOriginX = sourceOriginX;
        SourceOriginY = sourceOriginY;
        ProbeForwardX = probeForwardX;
        ProbeForwardY = probeForwardY;
    }

    public string? CurrentMapName { get; }

    public bool IsSupported { get; }

    public bool IsValid { get; }

    public string DiagnosticCode { get; }

    public long Timestamp { get; }

    public double LeftClearance { get; }

    public double RightClearance { get; }

    public double ForwardClearance { get; }

    /// <summary>Khoảng ngang tới va chạm overhead trên lane giữa của cung nhảy dự đoán.</summary>
    public double OverheadObstacleClearance { get; }

    /// <summary>Khoảng ngang tới va chạm overhead nếu quỹ đạo dịch sang trái.</summary>
    public double LeftOverheadClearance { get; }

    /// <summary>Khoảng ngang tới va chạm overhead nếu quỹ đạo dịch sang phải.</summary>
    public double RightOverheadClearance { get; }

    /// <summary>
    /// Khoảng tiến tới va chạm body trên cung strafe dự đoán sang trái. Estimator
    /// cũ không truyền field này sẽ fail-open riêng corridor mới để giữ hành vi cũ.
    /// </summary>
    public double ForwardLeftClearance { get; }

    /// <summary>
    /// Khoảng tiến tới va chạm body trên cung strafe dự đoán sang phải. Estimator
    /// cũ không truyền field này sẽ fail-open riêng corridor mới để giữ hành vi cũ.
    /// </summary>
    public double ForwardRightClearance { get; }

    /// <summary>
    /// Command tick của coherent pawn snapshot đã tạo ra phép sweep. Timestamp của
    /// observation là thời điểm poll nên không thể dùng để phân biệt hai poll cùng tick.
    /// </summary>
    public int? SourceCommandTick { get; }

    /// <summary>
    /// Identity ổn định suy ra từ old-origin, velocity và view. Nó luôn đi kèm observation
    /// của estimator hiện tại để phân biệt các refresh trong cùng command tick; với reader
    /// không có tick, nó cũng là khóa duy nhất của source sample. Đây là opaque identity,
    /// chỉ có ý nghĩa để so sánh equality trong cùng session.
    /// </summary>
    public ulong? SourceSnapshotIdentity { get; }

    /// <summary>
    /// World-space feet origin and normalized forward axis used by the sweeps. These
    /// values are optional for compatibility with external/legacy estimators.
    /// </summary>
    public double? SourceOriginX { get; }

    public double? SourceOriginY { get; }

    public double? ProbeForwardX { get; }

    public double? ProbeForwardY { get; }

    public static MapObstacleObservation Unknown(
        long timestamp,
        bool isSupported,
        string diagnosticCode,
        string? currentMapName = null) =>
        new(
            currentMapName,
            isSupported,
            isValid: false,
            diagnosticCode,
            timestamp,
            leftClearance: 0d,
            rightClearance: 0d,
            forwardClearance: 0d,
            overheadObstacleClearance: 0d,
            leftOverheadClearance: 0d,
            rightOverheadClearance: 0d);

    private static void ValidateClearance(double value, string name)
    {
        if (!double.IsFinite(value) || value < 0d)
        {
            throw new ArgumentOutOfRangeException(name, value, "Clearance phải hữu hạn và không âm.");
        }
    }

    private static void ValidateOptionalFinite(double? value, string name)
    {
        if (value.HasValue && !double.IsFinite(value.Value))
        {
            throw new ArgumentOutOfRangeException(name, value, "Probe frame phải hữu hạn khi được cung cấp.");
        }
    }
}
