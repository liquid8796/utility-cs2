using CS2Utility.Core.Models;

namespace CS2Utility.Services;

/// <summary>Cấu hình người dùng được nhớ giữa các lần mở app.</summary>
public sealed record AppSettings
{
    /// <summary>Tối đa bao nhiêu server gần đây được nhớ.</summary>
    public const int MaxRecentServers = 6;

    /// <summary>Phiên bản schema hiện tại của danh sách Auto Combo profile.</summary>
    public const int CurrentBunnyHopProfilesSchemaVersion = 1;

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
    /// Bằng 0 đối với settings.json từ bản cũ. Migration chỉ thêm schema, tuyệt đối
    /// không tự bật hoặc tự tạo profile có thể phát input.
    /// </summary>
    public int BunnyHopProfilesSchemaVersion { get; set; }

    /// <summary>
    /// Các Auto Combo profile do người dùng tạo. Danh sách rỗng là trạng thái hợp lệ
    /// và phải được giữ nguyên qua những lần load/save.
    /// </summary>
    public List<BunnyHopComboProfileSettings> BunnyHopComboProfiles { get; set; } = [];

    /// <summary>Profile được chọn gần nhất trong editor, không phải profile runtime đang chạy.</summary>
    public Guid? SelectedBunnyHopComboProfileId { get; set; }

    /// <summary>Overlay là tùy chọn toàn cục, không thuộc riêng một profile.</summary>
    public bool BunnyHopOverlayEnabled { get; set; }

    /// <summary>
    /// Bấm nút đóng thì thu xuống khay hệ thống thay vì thoát hẳn. Mặc định TẮT: đổi
    /// hành vi của nút đóng mà không hỏi sẽ làm người đang dùng quen tay bối rối.
    /// </summary>
    public bool MinimizeToTrayOnClose { get; set; }
}
