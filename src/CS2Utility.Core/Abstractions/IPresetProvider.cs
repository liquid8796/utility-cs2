using CS2Utility.Core.Models;

namespace CS2Utility.Core.Abstractions;

/// <summary>Cung cấp danh sách preset đồ hoạ (Strategy pattern — thêm preset mới không sửa UI).</summary>
public interface IPresetProvider
{
    IReadOnlyList<PerformancePreset> GetPresets();
}
