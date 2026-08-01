using System.Text;
using System.Text.RegularExpressions;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services;

/// <summary>
/// Quản lý các section do CS2 Utility ghi trong file cfg.
/// Section được bao bởi marker BEGIN/END nên có thể thay thế/gỡ bỏ sạch sẽ
/// mà không ảnh hưởng phần config người dùng tự viết.
/// </summary>
public sealed class AutoexecService : IAutoexecService
{
    // Cfg của Source 2 nên là ASCII/UTF-8 không BOM để console game đọc ổn định.
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public OperationResult WriteSection(string cfgFilePath, string sectionId, IReadOnlyList<string> lines)
    {
        try
        {
            var directory = Path.GetDirectoryName(cfgFilePath);
            if (directory is null || !Directory.Exists(directory))
            {
                return OperationResult.Fail($"Không tìm thấy thư mục cfg: {directory}");
            }

            var block = BuildBlock(sectionId, lines);
            string? backupPath = null;
            string content;

            if (File.Exists(cfgFilePath))
            {
                backupPath = ConfigBackup.Create(cfgFilePath);
                content = File.ReadAllText(cfgFilePath);
                var pattern = SectionPattern(sectionId);
                content = pattern.IsMatch(content)
                    ? pattern.Replace(content, _ => block, 1)
                    : AppendBlock(content, block);
            }
            else
            {
                content = block + Environment.NewLine;
            }

            File.WriteAllText(cfgFilePath, content, Utf8NoBom);

            var fileName = Path.GetFileName(cfgFilePath);
            return OperationResult.Ok(backupPath is null
                ? $"Đã tạo {fileName}."
                : $"Đã cập nhật {fileName} (backup: {Path.GetFileName(backupPath)}).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperationResult.Fail($"Không ghi được file: {ex.Message}");
        }
    }

    public OperationResult RemoveSection(string cfgFilePath, string sectionId)
    {
        try
        {
            if (!File.Exists(cfgFilePath))
            {
                return OperationResult.Ok("File cfg chưa tồn tại — không có gì để gỡ.");
            }

            var content = File.ReadAllText(cfgFilePath);
            var pattern = SectionPattern(sectionId);
            if (!pattern.IsMatch(content))
            {
                return OperationResult.Ok("Không có section nào của CS2 Utility trong file — không có gì để gỡ.");
            }

            var backupPath = ConfigBackup.Create(cfgFilePath);
            content = pattern.Replace(content, string.Empty);
            content = Regex.Replace(content, @"(\r?\n){3,}", Environment.NewLine + Environment.NewLine).TrimStart();
            File.WriteAllText(cfgFilePath, content, Utf8NoBom);

            return OperationResult.Ok(
                $"Đã gỡ section khỏi {Path.GetFileName(cfgFilePath)} (backup: {Path.GetFileName(backupPath)}).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperationResult.Fail($"Không ghi được file: {ex.Message}");
        }
    }

    public OperationResult WriteStandaloneConfig(string cfgFilePath, IReadOnlyList<string> lines)
    {
        try
        {
            var directory = Path.GetDirectoryName(cfgFilePath);
            if (directory is null || !Directory.Exists(directory))
            {
                return OperationResult.Fail($"Không tìm thấy thư mục cfg: {directory}");
            }

            if (File.Exists(cfgFilePath))
            {
                ConfigBackup.Create(cfgFilePath);
            }

            File.WriteAllText(cfgFilePath, string.Join(Environment.NewLine, lines) + Environment.NewLine, Utf8NoBom);
            return OperationResult.Ok($"Đã ghi {Path.GetFileName(cfgFilePath)}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperationResult.Fail($"Không ghi được file: {ex.Message}");
        }
    }

    internal static string SectionBegin(string sectionId) => $"// >>> CS2Utility:{sectionId} >>> (tu dong tao - dung sua tay)";

    internal static string SectionEnd(string sectionId) => $"// <<< CS2Utility:{sectionId} <<<";

    private static string BuildBlock(string sectionId, IReadOnlyList<string> lines) =>
        SectionBegin(sectionId) + Environment.NewLine +
        string.Join(Environment.NewLine, lines) + Environment.NewLine +
        SectionEnd(sectionId);

    private static Regex SectionPattern(string sectionId) => new(
        Regex.Escape(SectionBegin(sectionId)) + ".*?" + Regex.Escape(SectionEnd(sectionId)),
        RegexOptions.Singleline);

    private static string AppendBlock(string existingContent, string block)
    {
        if (existingContent.Length == 0)
        {
            return block + Environment.NewLine;
        }

        var separator = existingContent.EndsWith('\n') ? Environment.NewLine : Environment.NewLine + Environment.NewLine;
        return existingContent + separator + block + Environment.NewLine;
    }
}
