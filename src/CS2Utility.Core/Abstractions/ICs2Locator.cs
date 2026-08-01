using CS2Utility.Core.Models;

namespace CS2Utility.Core.Abstractions;

/// <summary>Tìm bản cài CS2 trên máy (qua registry Steam + libraryfolders.vdf).</summary>
public interface ICs2Locator
{
    /// <returns>Thông tin cài đặt, hoặc null nếu không tìm thấy CS2.</returns>
    Cs2Installation? Locate();
}
