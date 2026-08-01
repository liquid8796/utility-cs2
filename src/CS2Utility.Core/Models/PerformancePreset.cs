namespace CS2Utility.Core.Models;

/// <summary>
/// Một preset đồ hoạ trọn gói: các khoá trong cs2_video.txt cần chỉnh
/// và các dòng lệnh bổ sung cho autoexec.cfg.
/// </summary>
public sealed record PerformancePreset(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<string> Highlights,
    IReadOnlyDictionary<string, string> VideoSettings,
    IReadOnlyList<string> AutoexecLines);
