using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services;

/// <summary>
/// Cập nhật cs2_video.txt bằng cách thay giá trị của các khoá đã tồn tại.
/// Cố tình KHÔNG thêm khoá lạ vào file: nếu Valve đổi tên khoá sau update,
/// tool báo lại cho người dùng thay vì ghi rác vào config.
/// </summary>
public sealed class VideoConfigService : IVideoConfigService
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Func<bool> _isCs2Running;

    public VideoConfigService() : this(DefaultIsCs2Running)
    {
    }

    /// <param name="isCs2Running">Cho phép test thay thế check tiến trình game.</param>
    public VideoConfigService(Func<bool> isCs2Running)
    {
        _isCs2Running = isCs2Running;
    }

    public OperationResult Apply(IReadOnlyList<string> videoConfigFiles, IReadOnlyDictionary<string, string> settings)
    {
        if (videoConfigFiles.Count == 0)
        {
            return OperationResult.Fail(
                "Không tìm thấy cs2_video.txt. Hãy mở CS2 ít nhất một lần để game tạo file, rồi quét lại.");
        }

        if (_isCs2Running())
        {
            return OperationResult.Fail(
                "CS2 đang chạy. Hãy thoát game trước khi áp dụng — nếu không game sẽ ghi đè thiết lập khi tắt.");
        }

        var updatedFiles = 0;
        var missingKeys = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var filePath in videoConfigFiles)
            {
                var content = File.ReadAllText(filePath);
                var changed = false;

                foreach (var (key, value) in settings)
                {
                    // Dòng dạng:  "setting.xxx"		"value"
                    var pattern = new Regex($"(\"{Regex.Escape(key)}\"\\s+\")[^\"]*(\")");
                    if (pattern.IsMatch(content))
                    {
                        content = pattern.Replace(content, m => m.Groups[1].Value + value + m.Groups[2].Value);
                        changed = true;
                    }
                    else
                    {
                        missingKeys.Add(key);
                    }
                }

                if (changed)
                {
                    ConfigBackup.Create(filePath);
                    File.WriteAllText(filePath, content, Utf8NoBom);
                    updatedFiles++;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperationResult.Fail($"Không ghi được cs2_video.txt: {ex.Message}");
        }

        if (updatedFiles == 0)
        {
            return OperationResult.Fail(
                "Không có khoá nào khớp trong cs2_video.txt — có thể CS2 vừa đổi định dạng sau update.");
        }

        var message = $"Đã áp dụng cho {updatedFiles} tài khoản Steam (đã backup từng file).";
        if (missingKeys.Count > 0)
        {
            message += $" Lưu ý: {missingKeys.Count} khoá không có trong file nên được bỏ qua: {string.Join(", ", missingKeys)}.";
        }

        return OperationResult.Ok(message);
    }

    private static bool DefaultIsCs2Running() => Process.GetProcessesByName("cs2").Length > 0;
}
