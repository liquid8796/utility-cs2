namespace CS2Utility.Services;

/// <summary>Đọc/ghi cấu hình người dùng. Hỏng file cũng không được làm app chết.</summary>
public interface IAppSettingsStore
{
    AppSettings Load();

    void Save(AppSettings settings);
}
