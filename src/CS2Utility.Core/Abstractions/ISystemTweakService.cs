using CS2Utility.Core.Models;

namespace CS2Utility.Core.Abstractions;

/// <summary>Các tinh chỉnh cấp Windows hỗ trợ gaming (chỉ chạy khi người dùng bấm nút).</summary>
public interface ISystemTweakService
{
    /// <summary>Kích hoạt power plan Ultimate/High Performance qua powercfg.</summary>
    OperationResult ActivateHighPerformancePowerPlan();

    /// <summary>Mở một trang Windows Settings (ms-settings:…).</summary>
    void OpenWindowsSettings(string settingsUri);

    /// <summary>Mở một thư mục trong File Explorer.</summary>
    void OpenFolder(string path);
}
