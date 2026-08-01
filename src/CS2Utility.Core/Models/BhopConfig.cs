namespace CS2Utility.Core.Models;

/// <summary>
/// Cấu hình bind phím nhảy hợp lệ (dùng lệnh bind chính thức của CS2 —
/// đúng cách các pro player thiết lập, không tự động hoá thao tác).
/// </summary>
public sealed record BhopConfig
{
    /// <summary>Bind con lăn chuột lên → +jump.</summary>
    public bool BindMouseWheelUp { get; init; } = true;

    /// <summary>Bind con lăn chuột xuống → +jump (cách phổ biến nhất).</summary>
    public bool BindMouseWheelDown { get; init; } = true;

    /// <summary>Giữ phím Space → +jump như mặc định.</summary>
    public bool KeepSpaceJump { get; init; } = true;

    /// <summary>Phím phụ tuỳ chọn (ví dụ MOUSE4), null nếu không dùng.</summary>
    public string? ExtraJumpKey { get; init; }
}
