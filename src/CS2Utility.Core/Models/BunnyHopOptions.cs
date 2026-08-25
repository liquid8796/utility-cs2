namespace CS2Utility.Core.Models;

/// <summary>Phím người dùng giữ để bật nhịp bunny hop.</summary>
public enum BunnyHopActivationKey
{
    MiddleMouse = 0x04,
    Mouse4 = 0x05,
    Mouse5 = 0x06,
    C = 0x43,
    V = 0x56,
    X = 0x58,
    LeftShift = 0xA0,
    LeftAlt = 0xA4,
}

/// <summary>Chế độ điều khiển air-strafe của một phiên Bunny Hop.</summary>
public enum BunnyHopStrafeMode
{
    Off,
    FollowPhysicalMouse,
    AutomaticStraightLine,
}

/// <summary>Cơ chế điều khiển A/D + mouse của Auto Combo đường thẳng.</summary>
public enum StraightComboControlMode
{
    /// <summary>Quỹ đạo Source được dự đoán trước, không phụ thuộc memory game.</summary>
    PredictedTrajectory = 0,

    /// <summary>
    /// Điều khiển adaptive A/D + mouse bằng velocity/yaw và các tín hiệu
    /// environment/tick tùy khả dụng, chỉ đọc từ memory game.
    /// </summary>
    MemoryFeedback = 1,
}

/// <summary>Cấu hình một phiên Bunny Hop Assist.</summary>
public sealed record BunnyHopOptions
{
    private BunnyHopStrafeMode _strafeMode;

    public BunnyHopActivationKey ActivationKey { get; init; } = BunnyHopActivationKey.Mouse4;

    /// <summary>Khoảng cách giữa hai lần nhấn/nhả Space hoàn chỉnh.</summary>
    public TimeSpan JumpInterval { get; init; } = TimeSpan.FromMilliseconds(8);

    /// <summary>Nhịp đọc trạng thái phím kích hoạt và cửa sổ foreground.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(2);

    /// <summary>Khoảng cách tối đa giữa hai bản cập nhật bộ đếm gửi lên UI.</summary>
    public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Không phát Space khi người dùng đã Alt+Tab khỏi CS2.</summary>
    public bool RequireCs2Foreground { get; init; } = true;

    /// <summary>
    /// Duy trì reader telemetry khi phiên đang hoạt động ngay cả khi config không
    /// dùng landing/controller/terrain. Chỉ ảnh hưởng quan sát và overlay; không được
    /// phép thay đổi nhịp Space hoặc quyết định A/D + mouse.
    /// </summary>
    public bool ReadMemoryTelemetryContinuously { get; init; }

    /// <summary>Chọn theo chuột vật lý hoặc tự phát cả A/D và chuột cho đường thẳng.</summary>
    public BunnyHopStrafeMode StrafeMode
    {
        get => _strafeMode;
        init => _strafeMode = value;
    }

    /// <summary>Bridge tương thích cho consumer cũ; code mới nên dùng <see cref="StrafeMode"/>.</summary>
    [Obsolete("Dùng StrafeMode = BunnyHopStrafeMode.FollowPhysicalMouse.")]
    public bool AutoStrafeEnabled
    {
        get => _strafeMode == BunnyHopStrafeMode.FollowPhysicalMouse;
        init
        {
            if (value)
            {
                _strafeMode = BunnyHopStrafeMode.FollowPhysicalMouse;
            }
            else if (_strafeMode == BunnyHopStrafeMode.FollowPhysicalMouse)
            {
                _strafeMode = BunnyHopStrafeMode.Off;
            }
        }
    }

    /// <summary>Số raw-count ngang tối thiểu để đổi hướng strafe.</summary>
    public int StrafeDeadZone { get; init; } = 1;

    /// <summary>Nhả A/D khi chuột ngừng quay quá khoảng này.</summary>
    public TimeSpan StrafeReleaseDelay { get; init; } = TimeSpan.FromMilliseconds(30);

    /// <summary>
    /// Cho phép chuột vật lý tạm giành quyền A/D khi combo đường thẳng đang chạy.
    /// Chuột tự động dừng trong lúc người chơi rẽ rồi khởi động lại từ hướng nhìn mới.
    /// </summary>
    public bool StraightComboMouseSteeringEnabled { get; init; }

    /// <summary>
    /// Cơ chế điều khiển Auto Combo. Giá trị mặc định giữ nguyên planner quỹ đạo dự đoán;
    /// MemoryFeedback chỉ là lựa chọn thứ hai do người dùng chủ động bật.
    /// </summary>
    public StraightComboControlMode StraightComboControlMode { get; init; } =
        StraightComboControlMode.PredictedTrajectory;

    /// <summary>Sensitivity ngang trong CS2, dùng để đổi quỹ đạo góc sang raw mouse count.</summary>
    public double StraightComboSensitivity { get; init; } = 1d;

    /// <summary>Thời gian giữ mỗi phe A hoặc D trong quỹ đạo momentum đối xứng.</summary>
    public TimeSpan StraightComboDirectionHold { get; init; } = TimeSpan.FromMilliseconds(384);

    /// <summary>Khoảng cách giữa các vi chuyển động chuột tự động.</summary>
    public TimeSpan StraightComboMouseStepInterval { get; init; } = TimeSpan.FromMilliseconds(4);

    /// <summary>Giới hạn tuyệt đối theo raw-count cho một vi chuyển động chuột.</summary>
    public int StraightComboMaximumMouseStep { get; init; } = 64;

    /// <summary>
    /// Giới hạn tốc độ góc của chuột tự động. Giới hạn này được áp dụng cùng giới hạn raw-count
    /// sau khi hiệu chỉnh sensitivity và lượng tử hóa count.
    /// </summary>
    public double StraightComboMaximumYawDegreesPerSecond { get; init; } = 48d;

    /// <summary>Khoảng neutral sau khi thả W trước khi combo bắt đầu phát A/D và chuột.</summary>
    public TimeSpan StraightComboResumeDelay { get; init; } = TimeSpan.FromMilliseconds(16);

    /// <summary>
    /// Bật nhận dạng cạnh tiếp đất bằng trạng thái on-ground của local player đọc từ
    /// memory game. Đây là contact context hiện tại, không phải geometry phía trước.
    /// Tín hiệu chỉ được kéo sớm một nhịp, không trì hoãn hoặc bỏ nhịp cố định.
    /// </summary>
    public bool UseVisualLandingEstimate { get; init; }

    /// <summary>
    /// Quét collision tĩnh của map theo hai hành lang A/D và can thiệp bảo thủ khi
    /// phía planner sắp chọn bị chặn. Đây là option con, mặc định tắt.
    /// </summary>
    public bool UseSideObstacleAvoidance { get; init; }

    /// <summary>
    /// Dự đoán khoảng hở phía trên theo quỹ đạo nhảy để né mép trên cửa/lối vào
    /// hoặc giữ nhịp Space khi không có hành lang an toàn. Đây là option con, mặc định tắt.
    /// </summary>
    public bool UseLowHeadroomAvoidance { get; init; }

    /// <summary>Độ tin cậy tối thiểu để tín hiệu tiếp đất được phép hỗ trợ.</summary>
    public double MinimumVisualConfidence { get; init; } = 0.85;

    /// <summary>Tuổi tối đa của một quan sát memory còn được xem là hợp lệ.</summary>
    public TimeSpan MaximumVisualAge { get; init; } = TimeSpan.FromMilliseconds(50);

    /// <summary>Mức tối đa một quan sát có thể kéo sớm nhịp Space kế tiếp.</summary>
    public TimeSpan MaximumAdaptiveAdvance { get; init; } = TimeSpan.FromMilliseconds(4);

    /// <summary>Khoảng nghỉ tối thiểu giữa hai lần tín hiệu memory can thiệp vào nhịp.</summary>
    public TimeSpan VisualAdjustmentCooldown { get; init; } = TimeSpan.FromMilliseconds(90);

    internal void Validate()
    {
        if (!Enum.IsDefined(ActivationKey))
        {
            throw new ArgumentOutOfRangeException(nameof(ActivationKey));
        }

        if (!Enum.IsDefined(StrafeMode))
        {
            throw new ArgumentOutOfRangeException(nameof(StrafeMode));
        }

        if (!Enum.IsDefined(StraightComboControlMode))
        {
            throw new ArgumentOutOfRangeException(nameof(StraightComboControlMode));
        }

        if (StrafeMode == BunnyHopStrafeMode.AutomaticStraightLine && !RequireCs2Foreground)
        {
            throw new ArgumentException("Auto combo chuột bắt buộc bảo vệ foreground.", nameof(RequireCs2Foreground));
        }

        if (StraightComboMouseSteeringEnabled &&
            StrafeMode != BunnyHopStrafeMode.AutomaticStraightLine)
        {
            throw new ArgumentException(
                "Điều khiển combo theo chuột vật lý chỉ dùng với AutomaticStraightLine.",
                nameof(StraightComboMouseSteeringEnabled));
        }

        if (StraightComboControlMode == StraightComboControlMode.MemoryFeedback &&
            StrafeMode != BunnyHopStrafeMode.AutomaticStraightLine)
        {
            throw new ArgumentException(
                "Memory feedback chỉ dùng với AutomaticStraightLine.",
                nameof(StraightComboControlMode));
        }

        if ((UseSideObstacleAvoidance || UseLowHeadroomAvoidance) &&
            !UseVisualLandingEstimate)
        {
            throw new ArgumentException(
                "Tránh vật cản map chỉ dùng khi option cha quan sát địa hình được bật.",
                nameof(UseVisualLandingEstimate));
        }

        if ((UseSideObstacleAvoidance || UseLowHeadroomAvoidance) &&
            StrafeMode != BunnyHopStrafeMode.AutomaticStraightLine)
        {
            throw new ArgumentException(
                "Tránh vật cản map chỉ dùng với AutomaticStraightLine.",
                nameof(StrafeMode));
        }

        if (StrafeMode == BunnyHopStrafeMode.AutomaticStraightLine && PollInterval > StraightComboMouseStepInterval)
        {
            throw new ArgumentException(
                "Poll interval không được lớn hơn nhịp vi chuyển động chuột.",
                nameof(PollInterval));
        }

        ValidateRange(JumpInterval, TimeSpan.FromMilliseconds(4), TimeSpan.FromMilliseconds(50), nameof(JumpInterval));
        ValidateRange(PollInterval, TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(20), nameof(PollInterval));
        ValidateRange(ProgressInterval, TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(5), nameof(ProgressInterval));
        if (StrafeDeadZone is < 1 or > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(StrafeDeadZone));
        }

        ValidateRange(StrafeReleaseDelay, TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(120), nameof(StrafeReleaseDelay));

        if (!double.IsFinite(StraightComboSensitivity) ||
            StraightComboSensitivity is < 0.5d or > 4d)
        {
            throw new ArgumentOutOfRangeException(nameof(StraightComboSensitivity));
        }

        ValidateRange(StraightComboDirectionHold, TimeSpan.FromMilliseconds(32), TimeSpan.FromMilliseconds(400), nameof(StraightComboDirectionHold));
        ValidateRange(StraightComboMouseStepInterval, TimeSpan.FromMilliseconds(2), TimeSpan.FromMilliseconds(12), nameof(StraightComboMouseStepInterval));
        if (StraightComboDirectionHold.Ticks % checked(StraightComboMouseStepInterval.Ticks * 2) != 0)
        {
            throw new ArgumentException(
                "Direction hold phải chia hết cho hai lần mouse-step interval.",
                nameof(StraightComboDirectionHold));
        }

        if (StraightComboMaximumMouseStep is < 2 or > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(StraightComboMaximumMouseStep));
        }

        if (!double.IsFinite(StraightComboMaximumYawDegreesPerSecond) ||
            StraightComboMaximumYawDegreesPerSecond is < 48d or > 120d)
        {
            throw new ArgumentOutOfRangeException(nameof(StraightComboMaximumYawDegreesPerSecond));
        }

        ValidateRange(StraightComboResumeDelay, TimeSpan.Zero, TimeSpan.FromMilliseconds(50), nameof(StraightComboResumeDelay));

        if (!double.IsFinite(MinimumVisualConfidence) || MinimumVisualConfidence is < 0.5 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MinimumVisualConfidence));
        }

        ValidateRange(MaximumVisualAge, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(250), nameof(MaximumVisualAge));
        ValidateRange(MaximumAdaptiveAdvance, TimeSpan.Zero, TimeSpan.FromMilliseconds(4), nameof(MaximumAdaptiveAdvance));
        ValidateRange(VisualAdjustmentCooldown, TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(500), nameof(VisualAdjustmentCooldown));
    }

    private static void ValidateRange(TimeSpan value, TimeSpan minimum, TimeSpan maximum, string name)
    {
        if (value < minimum || value > maximum)
        {
            throw new ArgumentOutOfRangeException(name, value, $"Giá trị phải nằm trong khoảng {minimum}–{maximum}.");
        }
    }
}
