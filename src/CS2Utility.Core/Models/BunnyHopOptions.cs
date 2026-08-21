namespace CS2Utility.Core.Models;

/// <summary>Phím người dùng giữ để bật nhịp bunny hop.</summary>
public enum BunnyHopActivationKey
{
    Mouse4 = 0x05,
    Mouse5 = 0x06,
}

/// <summary>Cấu hình một phiên Bunny Hop Assist.</summary>
public sealed record BunnyHopOptions
{
    public BunnyHopActivationKey ActivationKey { get; init; } = BunnyHopActivationKey.Mouse4;

    /// <summary>Khoảng cách giữa hai lần nhấn/nhả Space hoàn chỉnh.</summary>
    public TimeSpan JumpInterval { get; init; } = TimeSpan.FromMilliseconds(8);

    /// <summary>Nhịp đọc trạng thái phím kích hoạt và cửa sổ foreground.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(2);

    /// <summary>Khoảng cách tối đa giữa hai bản cập nhật bộ đếm gửi lên UI.</summary>
    public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Không phát Space khi người dùng đã Alt+Tab khỏi CS2.</summary>
    public bool RequireCs2Foreground { get; init; } = true;

    /// <summary>Ghép A/D với hướng quay chuột trong lúc nhảy; không tự nhả W.</summary>
    public bool AutoStrafeEnabled { get; init; }

    /// <summary>Số raw-count ngang tối thiểu để đổi hướng strafe.</summary>
    public int StrafeDeadZone { get; init; } = 1;

    /// <summary>Nhả A/D khi chuột ngừng quay quá khoảng này.</summary>
    public TimeSpan StrafeReleaseDelay { get; init; } = TimeSpan.FromMilliseconds(30);

    /// <summary>
    /// Bật bộ ước lượng tiếp đất bằng hình ảnh. Tín hiệu chỉ được kéo sớm một nhịp,
    /// không bao giờ trì hoãn hay bỏ nhịp cố định.
    /// </summary>
    public bool UseVisualLandingEstimate { get; init; }

    /// <summary>Độ tin cậy tối thiểu để tín hiệu hình ảnh được phép hỗ trợ.</summary>
    public double MinimumVisualConfidence { get; init; } = 0.85;

    /// <summary>Tuổi tối đa của một quan sát hình ảnh còn được xem là hợp lệ.</summary>
    public TimeSpan MaximumVisualAge { get; init; } = TimeSpan.FromMilliseconds(50);

    /// <summary>Mức tối đa một quan sát có thể kéo sớm nhịp Space kế tiếp.</summary>
    public TimeSpan MaximumAdaptiveAdvance { get; init; } = TimeSpan.FromMilliseconds(4);

    /// <summary>Khoảng nghỉ tối thiểu giữa hai lần hình ảnh can thiệp vào nhịp.</summary>
    public TimeSpan VisualAdjustmentCooldown { get; init; } = TimeSpan.FromMilliseconds(90);

    internal void Validate()
    {
        if (!Enum.IsDefined(ActivationKey))
        {
            throw new ArgumentOutOfRangeException(nameof(ActivationKey));
        }

        ValidateRange(JumpInterval, TimeSpan.FromMilliseconds(4), TimeSpan.FromMilliseconds(50), nameof(JumpInterval));
        ValidateRange(PollInterval, TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(20), nameof(PollInterval));
        ValidateRange(ProgressInterval, TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(5), nameof(ProgressInterval));
        if (StrafeDeadZone is < 1 or > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(StrafeDeadZone));
        }

        ValidateRange(StrafeReleaseDelay, TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(120), nameof(StrafeReleaseDelay));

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
