using System.IO;

namespace CS2Utility.Services;

/// <summary>Nơi tool cất cấu hình và nhật ký của chính nó (không đụng thư mục game).</summary>
public static class AppPaths
{
    private const string FolderName = "CS2Utility";

    /// <summary>%APPDATA%\CS2Utility — cấu hình người dùng.</summary>
    public static string SettingsFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        FolderName);

    public static string SettingsFile { get; } = Path.Combine(SettingsFolder, "settings.json");

    /// <summary>%LOCALAPPDATA%\CS2Utility\logs — nhật ký, có thể xoá thoải mái.</summary>
    public static string LogFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        FolderName,
        "logs");

    public static string AutoConnectLogFile { get; } = Path.Combine(LogFolder, "autoconnect.log");

    /// <summary>Stack trace của exception UI đã được dispatcher chặn để app không thoát.</summary>
    public static string UnhandledErrorLogFile { get; } = Path.Combine(LogFolder, "unhandled-errors.log");
}
