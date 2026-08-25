namespace CS2Utility.Core.Models;

public enum BunnyHopPhase
{
    WaitingForGame,
    Ready,
    Active,
    Paused,
    Stopped,
    Failed,
}

public enum BunnyHopOutcome
{
    Stopped,
    Failed,
}

public enum StraightComboPhase
{
    Inactive,
    WaitingForForwardRelease,
    Arming,
    LeftArc,
    RightArc,
    RouteAligning,
    PhysicalSteeringLeft,
    PhysicalSteeringRight,
    ResumingAutomatic,
}

/// <summary>Trạng thái end-to-end của option Auto Combo đọc memory.</summary>
public enum MemoryFeedbackState
{
    Disabled,
    WaitingForTelemetry,
    Filtering,
    Active,
    LandingSynchronized,
    SafetyFallback,
    PhysicalOverride,
    WaitingForHandoffAnchor,
    YawOnlyRecovery,
    StaleHold,
}

/// <summary>Trạng thái can thiệp của option tránh vật cản hai bên.</summary>
public enum SideObstacleAvoidanceState
{
    Disabled,
    WaitingForGeometry,
    Clear,
    AvoidingLeft,
    AvoidingRight,
    Blocked,
    Stale,
    Unsupported,
}

/// <summary>Trạng thái can thiệp của option bảo vệ khoảng hở phía trên.</summary>
public enum LowHeadroomAvoidanceState
{
    Disabled,
    WaitingForGeometry,
    Clear,
    AvoidingLeft,
    AvoidingRight,
    HoldingJump,
    Stale,
    Unsupported,
}

/// <summary>Ảnh chụp trạng thái nhẹ để engine cập nhật giao diện.</summary>
public sealed record BunnyHopUpdate
{
    public required BunnyHopPhase Phase { get; init; }

    /// <summary>Profile Auto Combo đang sở hữu input; null khi phiên chỉ đang được arm.</summary>
    public Guid? ActiveProfileId { get; init; }

    public string? ActiveProfileName { get; init; }

    public BunnyHopActivationKey? ActiveProfileActivationKey { get; init; }

    /// <summary>Số profile bất biến đã được arm cho phiên hiện tại.</summary>
    public int ConfiguredProfileCount { get; init; }

    /// <summary>Tăng đơn điệu sau mỗi lần đổi profile sở hữu input.</summary>
    public long ProfileSwitchSequence { get; init; }

    public long JumpCount { get; init; }

    public bool IsActivationKeyDown { get; init; }

    public bool IsCs2Foreground { get; init; }

    public bool IsForwardKeyDown { get; init; }

    public MovementKeys MovementKeys { get; init; }

    public BunnyHopStrafeMode StrafeMode { get; init; }

    public StraightComboPhase StraightComboPhase { get; init; }

    public int SyntheticMouseOffsetX { get; init; }

    public long StraightComboCycleCount { get; init; }

    public bool RequiresStraightComboRearm { get; init; }

    public StraightComboControlMode StraightComboControlMode { get; init; }

    /// <summary>Snapshot đã qua lọc và controller adaptive đang điều khiển cả A/D + mouse.</summary>
    public bool IsMemoryFeedbackActive { get; init; }

    public MemoryFeedbackState MemoryFeedbackState { get; init; }

    /// <summary>Mã trạng thái ngắn của filter để UI/overlay giải thích success hoặc fallback.</summary>
    public string MemoryFilterStatus { get; init; } = string.Empty;

    /// <summary>Mã quyết định ngắn của gain controller.</summary>
    public string MemoryControllerStatus { get; init; } = string.Empty;

    /// <summary>Reader có trả về telemetry chuyển động hợp lệ trong snapshot gần nhất.</summary>
    public bool IsMemoryTelemetryValid { get; init; }

    /// <summary>Reader telemetry nền đang được arm, kể cả khi chưa có profile chạy.</summary>
    public bool IsMemoryTelemetryMonitorActive { get; init; }

    /// <summary>Timestamp đơn điệu của raw/filtered memory snapshot gần nhất.</summary>
    public long MemoryTelemetryTimestamp { get; init; }

    public double MemoryHorizontalSpeed { get; init; }

    public double MemoryVerticalVelocity { get; init; }

    public double MemoryVelocityX { get; init; }

    public double MemoryVelocityY { get; init; }

    public double MemoryViewYawDegrees { get; init; }

    public double MemoryVelocityHeadingDegrees { get; init; }

    public double MemoryHeadingErrorDegrees { get; init; }

    public double MemoryTelemetryConfidence { get; init; }

    public double MemoryTickConfidence { get; init; }

    /// <summary>Sai số hướng velocity so với route đã khóa, đơn vị độ.</summary>
    public double MemoryRouteErrorDegrees { get; init; }

    /// <summary>Sai số raw view yaw so với route đã khóa, đơn vị độ.</summary>
    public double MemoryViewRouteErrorDegrees { get; init; }

    /// <summary>Mouse count controller yêu cầu ở decision gần nhất.</summary>
    public int MemoryMouseDeltaX { get; init; }

    public bool IsMemoryTickSynchronized { get; init; }

    public bool HasMemoryEnvironmentTelemetry { get; init; }

    public bool HasMemoryTerrainTelemetry { get; init; }

    public bool HasMemoryStaminaTelemetry { get; init; }

    public double? MemoryStamina { get; init; }

    public double? MemoryGroundSlopeDegrees { get; init; }

    public double? MemorySurfaceFriction { get; init; }

    public int? MemoryCommandTick { get; init; }

    public bool IsMapGeometrySupported { get; init; }

    public bool IsMapGeometryValid { get; init; }

    public string MapGeometryDiagnosticCode { get; init; } = string.Empty;

    public string CurrentMapName { get; init; } = string.Empty;

    public double LeftObstacleClearance { get; init; }

    public double RightObstacleClearance { get; init; }

    public double ForwardObstacleClearance { get; init; }

    public double OverheadObstacleClearance { get; init; }

    public SideObstacleAvoidanceState SideObstacleAvoidanceState { get; init; }

    public LowHeadroomAvoidanceState LowHeadroomAvoidanceState { get; init; }

    public VisualLandingState VisualLandingState { get; init; }

    public double VisualConfidence { get; init; }

    public bool IsVisualLandingSupported { get; init; }

    public bool IsVisualLandingSignalValid { get; init; }

    public long AdaptiveJumpCount { get; init; }

    public string? Message { get; init; }
}
