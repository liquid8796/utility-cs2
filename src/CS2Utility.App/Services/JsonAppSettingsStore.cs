using System.IO;
using System.Text.Json;

namespace CS2Utility.Services;

/// <summary>
/// Lưu cấu hình dưới dạng JSON trong %APPDATA%\CS2Utility. Mọi lỗi IO đều bị nuốt
/// có chủ đích: mất cấu hình chỉ là bất tiện, không đáng để app crash.
/// </summary>
public sealed class JsonAppSettingsStore : IAppSettingsStore
{
    /// <summary>Giữ lại bấy nhiêu bản sao lưu gần nhất; bản cũ hơn bị dọn sau mỗi lần ghi.</summary>
    internal const int MaxBackupFiles = 20;

    internal const string BackupFolderName = "backups";

    private const string BackupPrefix = "settings-";

    private const string BackupExtension = ".json";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
    };

    private readonly string _settingsFile;

    public JsonAppSettingsStore()
        : this(AppPaths.SettingsFile)
    {
    }

    /// <remarks>internal để test không bao giờ chạm settings thật trong %APPDATA%.</remarks>
    internal JsonAppSettingsStore(string settingsFile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsFile);
        _settingsFile = Path.GetFullPath(settingsFile);
    }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_settingsFile))
            {
                var defaults = new AppSettings();
                _ = BunnyHopProfileSettingsNormalizer.Normalize(defaults);
                return defaults;
            }

            var json = File.ReadAllText(_settingsFile);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
            if (BunnyHopProfileSettingsNormalizer.Normalize(settings))
            {
                Save(settings);
            }

            return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            var defaults = new AppSettings();
            _ = BunnyHopProfileSettingsNormalizer.Normalize(defaults);
            return defaults;
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        try
        {
            _ = BunnyHopProfileSettingsNormalizer.Normalize(settings);

            var settingsFolder = Path.GetDirectoryName(_settingsFile);
            if (!string.IsNullOrEmpty(settingsFolder))
            {
                Directory.CreateDirectory(settingsFolder);
            }

            WriteAtomic(_settingsFile, JsonSerializer.Serialize(settings, Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Không ghi được cấu hình — lần sau mở app sẽ về mặc định, chấp nhận được.
        }
    }

    /// <inheritdoc />
    public string? SaveBackup(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        try
        {
            _ = BunnyHopProfileSettingsNormalizer.Normalize(settings);

            var backupFolder = BackupFolder;
            Directory.CreateDirectory(backupFolder);

            var json = JsonSerializer.Serialize(settings, Options);
            var backupFile = CreateBackupFilePath(backupFolder, DateTime.Now);
            WriteAtomic(backupFile, json);
            PruneOldBackups(backupFolder);
            return backupFile;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Sao lưu là tiện ích thêm: hỏng thì UI báo lại, tuyệt đối không kéo app xuống.
            return null;
        }
    }

    /// <summary>%APPDATA%\CS2Utility\backups — nằm cạnh settings.json để lần rename cuối không đi qua volume khác.</summary>
    internal string BackupFolder =>
        Path.Combine(Path.GetDirectoryName(_settingsFile) ?? ".", BackupFolderName);

    private static string CreateBackupFilePath(string backupFolder, DateTime timestamp)
    {
        var stamp = timestamp.ToString("yyyyMMdd-HHmmss");
        var candidate = Path.Combine(backupFolder, $"{BackupPrefix}{stamp}{BackupExtension}");

        // Hai lần bấm Lưu trong cùng một giây không được ghi đè lên nhau.
        for (var index = 2; File.Exists(candidate) && index <= 999; index++)
        {
            candidate = Path.Combine(backupFolder, $"{BackupPrefix}{stamp}-{index}{BackupExtension}");
        }

        return candidate;
    }

    private static void PruneOldBackups(string backupFolder)
    {
        var stale = Directory
            .EnumerateFiles(backupFolder, $"{BackupPrefix}*{BackupExtension}")
            .OrderByDescending(static file => file, StringComparer.OrdinalIgnoreCase)
            .Skip(MaxBackupFiles)
            .ToArray();

        foreach (var file in stale)
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Dọn dẹp thất bại không được che mất bản sao lưu vừa ghi thành công.
            }
        }
    }

    private static void WriteAtomic(string targetFile, string content)
    {
        string? temporaryFile = null;
        try
        {
            // File tạm nằm cùng thư mục để lần rename cuối không đi qua volume khác.
            temporaryFile = $"{targetFile}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(temporaryFile, content);
            File.Move(temporaryFile, targetFile, overwrite: true);
            temporaryFile = null;
        }
        finally
        {
            if (temporaryFile is not null)
            {
                try
                {
                    File.Delete(temporaryFile);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // File tạm mồ côi không được làm app crash hoặc che lỗi ghi ban đầu.
                }
            }
        }
    }
}
