using CS2Utility.Core.Models;

namespace CS2Utility.Core.Abstractions;

/// <summary>Cập nhật các khoá đồ hoạ trong cs2_video.txt của từng tài khoản Steam.</summary>
public interface IVideoConfigService
{
    /// <summary>
    /// Áp bộ thiết lập vào tất cả file cs2_video.txt tìm được.
    /// Chỉ cập nhật khoá đã tồn tại trong file (khoá lạ được báo lại, không ghi bừa),
    /// tự backup trước khi ghi và từ chối chạy khi CS2 đang mở.
    /// </summary>
    OperationResult Apply(IReadOnlyList<string> videoConfigFiles, IReadOnlyDictionary<string, string> settings);
}
