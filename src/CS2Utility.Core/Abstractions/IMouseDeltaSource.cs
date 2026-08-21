using CS2Utility.Core.Models;

namespace CS2Utility.Core.Abstractions;

/// <summary>Nguồn raw mouse delta một producer/một consumer dành cho movement assist.</summary>
public interface IMouseDeltaSource : IDisposable
{
    /// <summary>
    /// Khởi động lazy và hoàn tất khi message-only window đã đăng ký Raw Input.
    /// Không đọc property này nếu auto-strafe đang tắt.
    /// </summary>
    Task Ready { get; }

    /// <summary>
    /// <see langword="true"/> sau khi Ready thành công và message pump vẫn sống.
    /// </summary>
    bool IsHealthy { get; }

    /// <summary>Lấy snapshot hiện tại và xóa accumulator trong cùng một thao tác.</summary>
    MouseDelta Drain();

    /// <summary>Bỏ mọi delta cũ, ví dụ khi CS2 mất foreground hoặc assist ngừng.</summary>
    void Clear();
}
