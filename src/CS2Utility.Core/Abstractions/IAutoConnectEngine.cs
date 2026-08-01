using CS2Utility.Core.Models;

namespace CS2Utility.Core.Abstractions;

/// <summary>
/// Tự động gửi lại lệnh <c>connect</c> tới một server CS2 cho tới khi vào được
/// (thường là chờ server hết đầy).
/// </summary>
public interface IAutoConnectEngine
{
    /// <param name="progress">Nhận trạng thái + từng dòng nhật ký. Gọi trên thread UI nếu tạo bằng <c>Progress&lt;T&gt;</c>.</param>
    /// <param name="cancellationToken">Huỷ để dừng phiên; hàm trả về <see cref="AutoConnectOutcome.Stopped"/>.</param>
    Task<AutoConnectOutcome> RunAsync(
        AutoConnectOptions options,
        IProgress<AutoConnectUpdate> progress,
        CancellationToken cancellationToken);
}
