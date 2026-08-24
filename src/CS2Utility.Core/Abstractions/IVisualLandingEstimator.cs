using CS2Utility.Core.Models;

namespace CS2Utility.Core.Abstractions;

/// <summary>
/// Cung cấp dấu hiệu tiếp đất cho nhịp Bunny Hop thích ứng. Tên interface được giữ để
/// tương thích với consumer cũ; implementation Windows hiện đọc trạng thái on-ground
/// của local player từ memory game và phải fail-safe về Unknown khi không đọc chắc chắn.
/// </summary>
public interface IVisualLandingEstimator
{
    /// <summary>
    /// Lấy quan sát mới nhất. Mọi lỗi attach, resolve offset hoặc đọc memory phải được
    /// trả về dưới dạng Unknown thay vì làm hỏng vòng lặp input.
    /// </summary>
    VisualLandingObservation Analyze();

    /// <summary>
    /// Lấy mẫu thuộc đúng generation của phiên engine. Implementation có tài nguyên
    /// ngoài tiến trình nên override để một work item cũ không thể attach sau Reset.
    /// Consumer cũ vẫn dùng được overload không tham số.
    /// </summary>
    VisualLandingObservation Analyze(long sessionGeneration) => Analyze();

    /// <summary>
    /// Xóa lịch sử chuyển trạng thái và đóng phiên đọc sau mất focus hoặc bắt đầu phiên mới.
    /// Phải trả về nhanh và không chờ một lần đọc đang chạy.
    /// </summary>
    void Reset();

    /// <summary>
    /// Reset đồng thời chuyển quyền sở hữu sang generation mới. Default giữ tương thích;
    /// implementation đọc memory override để từ chối mọi Analyze của generation cũ.
    /// </summary>
    void Reset(long sessionGeneration) => Reset();
}
