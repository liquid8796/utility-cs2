namespace CS2Utility.Core.Models;

/// <summary>Giai đoạn hiện tại của phiên auto connect (dùng để hiển thị trạng thái).</summary>
public enum AutoConnectPhase
{
    /// <summary>Chưa chạy.</summary>
    Idle,

    /// <summary>Đang bắt tay với console của CS2.</summary>
    Preparing,

    /// <summary>Đã gửi connect, đang chờ kết quả.</summary>
    Attempting,

    /// <summary>Server đầy / lỗi — đang đếm ngược trước lần thử tiếp theo.</summary>
    Waiting,

    /// <summary>Đã vào được server.</summary>
    Joined,

    /// <summary>Đã vào server và đang canh chừng bị rớt (chế độ "ở lại").</summary>
    Holding,

    /// <summary>Người dùng bấm dừng.</summary>
    Stopped,

    /// <summary>Kết thúc do hết số lần thử hoặc lỗi không thể tiếp tục.</summary>
    Failed,
}

/// <summary>Mức độ của một dòng nhật ký, quyết định màu hiển thị.</summary>
public enum AutoConnectLogLevel
{
    Info,
    Success,
    Warning,
    Error,
    Muted,

    /// <summary>Dòng nguyên văn từ console CS2.</summary>
    Game,
}

/// <summary>Một dòng nhật ký của phiên auto connect.</summary>
public sealed record AutoConnectLogEntry(DateTimeOffset Timestamp, AutoConnectLogLevel Level, string Text)
{
    public string TimeText => Timestamp.ToString("HH:mm:ss");
}

/// <summary>
/// Ảnh chụp trạng thái sau mỗi biến động, kèm dòng nhật ký mới (nếu có).
/// Gộp chung để UI không bao giờ thấy trạng thái và nhật ký lệch nhau.
/// </summary>
public sealed record AutoConnectUpdate
{
    public required AutoConnectPhase Phase { get; init; }

    public int Attempt { get; init; }

    /// <summary>Kênh đang dùng để nói chuyện với game: vconsole / netcon / steam.</summary>
    public string Transport { get; init; } = string.Empty;

    public AutoConnectLogEntry? Entry { get; init; }
}

/// <summary>Kết quả cuối cùng của một phiên.</summary>
public enum AutoConnectOutcome
{
    /// <summary>Đã vào được server.</summary>
    Joined,

    /// <summary>Người dùng bấm dừng.</summary>
    Stopped,

    /// <summary>Chạm giới hạn số lần thử.</summary>
    MaxAttemptsReached,

    /// <summary>Không thể tiếp tục (không tìm được kênh nào tới game).</summary>
    Failed,
}
