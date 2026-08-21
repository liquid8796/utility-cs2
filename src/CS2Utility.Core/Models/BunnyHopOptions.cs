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

    internal void Validate()
    {
        if (!Enum.IsDefined(ActivationKey))
        {
            throw new ArgumentOutOfRangeException(nameof(ActivationKey));
        }

        ValidateRange(JumpInterval, TimeSpan.FromMilliseconds(4), TimeSpan.FromMilliseconds(50), nameof(JumpInterval));
        ValidateRange(PollInterval, TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(20), nameof(PollInterval));
        ValidateRange(ProgressInterval, TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(5), nameof(ProgressInterval));
    }

    private static void ValidateRange(TimeSpan value, TimeSpan minimum, TimeSpan maximum, string name)
    {
        if (value < minimum || value > maximum)
        {
            throw new ArgumentOutOfRangeException(name, value, $"Giá trị phải nằm trong khoảng {minimum}–{maximum}.");
        }
    }
}
