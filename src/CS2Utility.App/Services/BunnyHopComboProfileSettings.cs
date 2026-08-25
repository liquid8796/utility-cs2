using CS2Utility.Core.Models;

namespace CS2Utility.Services;

/// <summary>Preset quỹ đạo dùng để trình bày profile trong UI.</summary>
public enum BunnyHopComboTrajectoryKind
{
    Tight = 0,
    Momentum = 1,
    Smooth = 2,
}

/// <summary>
/// Cấu hình bền vững của một Auto Combo profile. Kiểu này chỉ chứa dữ liệu người dùng;
/// runtime vẫn tạo snapshot bất biến và luôn chạy profile ở chế độ AutomaticStraightLine.
/// </summary>
public sealed record BunnyHopComboProfileSettings
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = "Profile 1";

    /// <summary>
    /// Nullable để settings hỏng hoặc có nhiều profile hơn số phím hỗ trợ có thể fail closed
    /// mà không phải xóa profile. Profile được đưa vào runtime luôn bắt buộc có phím hợp lệ.
    /// </summary>
    public BunnyHopActivationKey? ActivationKey { get; set; } = BunnyHopActivationKey.Mouse4;

    public TimeSpan JumpInterval { get; set; } = TimeSpan.FromMilliseconds(8);

    public BunnyHopComboTrajectoryKind TrajectoryKind { get; set; } =
        BunnyHopComboTrajectoryKind.Smooth;

    public bool StraightComboMouseSteeringEnabled { get; set; }

    public StraightComboControlMode StraightComboControlMode { get; set; } =
        StraightComboControlMode.PredictedTrajectory;

    public int StrafeDeadZone { get; set; } = 1;

    public TimeSpan StrafeReleaseDelay { get; set; } = TimeSpan.FromMilliseconds(30);

    public double StraightComboSensitivity { get; set; } = 1d;

    /// <summary>Xác nhận UI là trạng thái riêng của từng profile.</summary>
    public bool StraightComboSensitivityConfirmed { get; set; }

    public TimeSpan StraightComboDirectionHold { get; set; } = TimeSpan.FromMilliseconds(384);

    public TimeSpan StraightComboMouseStepInterval { get; set; } = TimeSpan.FromMilliseconds(4);

    public int StraightComboMaximumMouseStep { get; set; } = 64;

    public double StraightComboMaximumYawDegreesPerSecond { get; set; } = 48d;

    public TimeSpan StraightComboResumeDelay { get; set; } = TimeSpan.FromMilliseconds(16);

    public bool UseVisualLandingEstimate { get; set; }

    public bool UseSideObstacleAvoidance { get; set; }

    public bool UseLowHeadroomAvoidance { get; set; }

    public double MinimumVisualConfidence { get; set; } = 0.85d;

    public TimeSpan MaximumVisualAge { get; set; } = TimeSpan.FromMilliseconds(50);

    public TimeSpan MaximumAdaptiveAdvance { get; set; } = TimeSpan.FromMilliseconds(4);

    public TimeSpan VisualAdjustmentCooldown { get; set; } = TimeSpan.FromMilliseconds(90);
}
