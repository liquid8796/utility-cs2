using CommunityToolkit.Mvvm.ComponentModel;
using CS2Utility.Services;

namespace CS2Utility.ViewModels;

/// <summary>Tab "Cài đặt": các tuỳ chọn của bản thân app, nhớ lại giữa các lần mở.</summary>
public partial class SettingsViewModel : ObservableObject
{
    private readonly IAppSettingsStore _settingsStore;
    private readonly AppSettings _settings;

    [ObservableProperty]
    private bool _minimizeToTrayOnClose;

    public SettingsViewModel(IAppSettingsStore settingsStore, AppSettings settings)
    {
        _settingsStore = settingsStore;
        _settings = settings;
        _minimizeToTrayOnClose = settings.MinimizeToTrayOnClose;
    }

    /// <summary>
    /// Ghi ngay khi người dùng gạt công tắc. Tab này không có nút "Lưu", mà chờ tới lúc
    /// thoát mới ghi thì đúng lần thoát đầu tiên đã dùng giá trị cũ rồi.
    /// </summary>
    partial void OnMinimizeToTrayOnCloseChanged(bool value)
    {
        _settings.MinimizeToTrayOnClose = value;
        _settingsStore.Save(_settings);
    }
}
