using CS2Utility.Core.Models;

namespace CS2Utility.Core.Abstractions;

/// <summary>Lộ trình luyện bhop theo giai đoạn (Strategy — thêm giai đoạn không cần sửa UI).</summary>
public interface IBhopTrainingProvider
{
    IReadOnlyList<BhopTrainingStage> GetStages();
}
