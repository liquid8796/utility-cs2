namespace CS2Utility.Services;

/// <summary>Đọc/ghi cấu hình người dùng. Hỏng file cũng không được làm app chết.</summary>
public interface IAppSettingsStore
{
    AppSettings Load();

    void Save(AppSettings settings);

    /// <summary>
    /// Ghi một bản sao lưu có dấu thời gian bên cạnh settings.json và trả về đường dẫn của nó.
    /// Trả về <see langword="null"/> khi không ghi được: mất bản sao lưu không đáng để app chết.
    /// </summary>
    string? SaveBackup(AppSettings settings);
}
