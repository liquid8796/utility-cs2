using CS2Utility.Core.Models;

namespace CS2Utility.Core.Abstractions;

/// <summary>
/// Quan sát khoảng trống quanh quỹ đạo local player bằng nguồn chỉ đọc. Implementation
/// không được gọi hàm trong tiến trình game, inject hoặc ghi memory/file game; mọi lỗi
/// nhận dạng map, đọc asset hay trace phải trả về observation không hợp lệ để caller
/// giữ nguyên cơ chế điều khiển hiện tại.
/// </summary>
public interface IMapObstacleEstimator
{
    /// <summary>Lấy snapshot obstacle cho telemetry chuyển động hiện tại.</summary>
    MapObstacleObservation Analyze(GameMovementTelemetry telemetry, long sessionGeneration);

    /// <summary>Hủy/cô lập mọi lần load geometry thuộc phiên cũ.</summary>
    void Reset(long sessionGeneration);
}
