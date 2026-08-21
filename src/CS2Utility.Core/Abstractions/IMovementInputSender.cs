using CS2Utility.Core.Models;

namespace CS2Utility.Core.Abstractions;

/// <summary>Giữ/nhả các phím movement do tool sở hữu qua hệ điều hành.</summary>
public interface IMovementInputSender
{
    /// <summary>
    /// Chuyển atomically nhất có thể sang tập phím mong muốn. Mọi cạnh UP được gửi
    /// trước cạnh DOWN, và Left + Right cùng lúc luôn bị từ chối.
    /// </summary>
    /// <returns><see langword="true"/> khi Windows nhận đủ toàn bộ batch.</returns>
    bool TrySet(MovementKeys desired);

    /// <summary>
    /// Cố gắng nhả mọi phím movement mà chính sender đã nhấn xuống trước đó.
    /// Phương thức idempotent và không tự nhả W của người dùng.
    /// </summary>
    void ReleaseAll();
}
