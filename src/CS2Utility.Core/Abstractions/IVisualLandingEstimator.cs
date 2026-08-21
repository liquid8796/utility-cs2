using CS2Utility.Core.Models;

namespace CS2Utility.Core.Abstractions;

/// <summary>
/// Ước lượng một dấu hiệu tiếp đất từ khung hình cửa sổ CS2. Đây không phải cảm biến
/// địa hình hay trạng thái nhân vật; phía gọi phải xem kết quả là gợi ý tùy chọn và
/// không được trì hoãn/bỏ nhịp Space nền chỉ vì quan sát này.
/// </summary>
public interface IVisualLandingEstimator
{
    /// <summary>
    /// Chụp và phân tích một khung hình. Thiết kế cho nhịp gọi khoảng 30 Hz; mọi lỗi
    /// capture được trả về dưới dạng Unknown thay vì làm hỏng vòng lặp input.
    /// </summary>
    VisualLandingObservation Analyze();

    /// <summary>
    /// Yêu cầu xóa lịch sử sau mất focus, scene cut hoặc bắt đầu phiên mới.
    /// Phải trả về nhanh và không chờ một capture đang chạy.
    /// </summary>
    void Reset();
}
