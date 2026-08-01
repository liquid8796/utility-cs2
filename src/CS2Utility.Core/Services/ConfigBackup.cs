namespace CS2Utility.Core.Services;

/// <summary>Tạo bản sao lưu có dấu thời gian trước mỗi lần ghi đè file config.</summary>
internal static class ConfigBackup
{
    /// <returns>Đường dẫn file backup vừa tạo.</returns>
    public static string Create(string filePath)
    {
        var backupPath = $"{filePath}.{DateTime.Now:yyyyMMdd-HHmmss}.bak";
        File.Copy(filePath, backupPath, overwrite: true);
        return backupPath;
    }
}
