using System.IO;
using System.Text.Json;

namespace CS2Utility.Services;

/// <summary>
/// Lưu cấu hình dưới dạng JSON trong %APPDATA%\CS2Utility. Mọi lỗi IO đều bị nuốt
/// có chủ đích: mất cấu hình chỉ là bất tiện, không đáng để app crash.
/// </summary>
public sealed class JsonAppSettingsStore : IAppSettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
    };

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(AppPaths.SettingsFile))
            {
                return new AppSettings();
            }

            var json = File.ReadAllText(AppPaths.SettingsFile);
            return JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.SettingsFolder);
            File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(settings, Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Không ghi được cấu hình — lần sau mở app sẽ về mặc định, chấp nhận được.
        }
    }
}
