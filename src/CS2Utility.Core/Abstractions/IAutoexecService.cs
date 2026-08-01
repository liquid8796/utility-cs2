using CS2Utility.Core.Models;

namespace CS2Utility.Core.Abstractions;

/// <summary>
/// Ghi/gỡ các "managed section" trong file cfg của CS2.
/// Mỗi section được bao bởi cặp marker riêng nên áp dụng lại nhiều lần
/// không làm trùng lặp, và không đụng vào phần config người dùng tự viết.
/// </summary>
public interface IAutoexecService
{
    /// <summary>Ghi (hoặc thay thế) một section trong file cfg. Tự backup trước khi ghi.</summary>
    OperationResult WriteSection(string cfgFilePath, string sectionId, IReadOnlyList<string> lines);

    /// <summary>Gỡ một section đã ghi trước đó, giữ nguyên phần còn lại của file.</summary>
    OperationResult RemoveSection(string cfgFilePath, string sectionId);

    /// <summary>Ghi một file cfg độc lập (ghi đè toàn bộ, có backup nếu file đã tồn tại).</summary>
    OperationResult WriteStandaloneConfig(string cfgFilePath, IReadOnlyList<string> lines);
}
