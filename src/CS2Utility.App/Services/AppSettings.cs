using CS2Utility.Core.Models;

namespace CS2Utility.Services;

/// <summary>Cấu hình người dùng được nhớ giữa các lần mở app.</summary>
public sealed record AppSettings
{
    /// <summary>Tối đa bao nhiêu server gần đây được nhớ.</summary>
    public const int MaxRecentServers = 6;

    public string LastServer { get; set; } = string.Empty;

    public List<string> RecentServers { get; set; } = [];

    public AutoConnectMode Mode { get; set; } = AutoConnectMode.Auto;

    public double RetryDelaySeconds { get; set; } = 5;

    public double AttemptTimeoutSeconds { get; set; } = 60;

    public double ProbeIntervalSeconds { get; set; } = 12;

    public int MaxAttempts { get; set; }

    public bool StayConnected { get; set; }

    public bool BeepOnJoin { get; set; } = true;

    public bool GuardSteamPopups { get; set; } = true;

    public bool ShowGameOutput { get; set; }

    /// <summary>
    /// Bấm nút đóng thì thu xuống khay hệ thống thay vì thoát hẳn. Mặc định TẮT: đổi
    /// hành vi của nút đóng mà không hỏi sẽ làm người đang dùng quen tay bối rối.
    /// </summary>
    public bool MinimizeToTrayOnClose { get; set; }
}
