using CS2Utility.Core.Models;

namespace CS2Utility.Core.Abstractions;

/// <summary>Đọc input người dùng và trạng thái foreground; tách riêng để engine test được.</summary>
public interface IBunnyHopInputState
{
    bool IsActivationKeyDown(BunnyHopActivationKey key);

    bool IsCs2Foreground();

    /// <summary>
    /// Kiểm tra W vật lý. Auto-strafe chỉ được giữ A/D sau khi người chơi tự thả W,
    /// đúng với kỹ thuật air-strafe và tránh gửi W-UP làm lệch trạng thái bàn phím.
    /// </summary>
    bool IsForwardKeyDown();
}
