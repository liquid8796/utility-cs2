using CS2Utility.Services;
using CS2Utility.ViewModels;
using Xunit;

namespace CS2Utility.Tests;

/// <summary>Store giả: giữ trong bộ nhớ, đếm số lần ghi. Không đụng %APPDATA% thật.</summary>
internal sealed class FakeAppSettingsStore : IAppSettingsStore
{
    public AppSettings Current { get; set; } = new();

    public int SaveCount { get; private set; }

    public int BackupCount { get; private set; }

    public AppSettings Load() => Current;

    public void Save(AppSettings settings)
    {
        Current = settings;
        SaveCount++;
    }

    public string? SaveBackup(AppSettings settings)
    {
        Current = settings;
        BackupCount++;
        return $"settings-backup-{BackupCount}.json";
    }
}

public sealed class SettingsViewModelTests
{
    [Fact]
    public void NewInstall_DefaultsToClosingTheApp()
    {
        // Mặc định phải giữ nguyên hành vi cũ của nút đóng: đổi ngầm sẽ làm người đang
        // dùng quen tay tưởng app bị treo vì bấm đóng mà nó không tắt.
        var store = new FakeAppSettingsStore();

        var viewModel = new SettingsViewModel(store, store.Current);

        Assert.False(viewModel.MinimizeToTrayOnClose);
        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public void SavedChoice_IsRestoredOnNextLaunch()
    {
        var settings = new AppSettings { MinimizeToTrayOnClose = true };
        var store = new FakeAppSettingsStore { Current = settings };

        var viewModel = new SettingsViewModel(store, settings);

        Assert.True(viewModel.MinimizeToTrayOnClose);
    }

    [Fact]
    public void TogglingOn_PersistsImmediately()
    {
        // Tab Cài đặt không có nút "Lưu". Nếu đợi tới lúc thoát mới ghi thì đúng lần thoát
        // đầu tiên — lần duy nhất người dùng muốn thử — vẫn chạy bằng giá trị cũ.
        var store = new FakeAppSettingsStore();
        var viewModel = new SettingsViewModel(store, store.Current);

        viewModel.MinimizeToTrayOnClose = true;

        Assert.Equal(1, store.SaveCount);
        Assert.True(store.Current.MinimizeToTrayOnClose);
    }

    [Fact]
    public void TogglingOff_PersistsImmediately()
    {
        var settings = new AppSettings { MinimizeToTrayOnClose = true };
        var store = new FakeAppSettingsStore { Current = settings };
        var viewModel = new SettingsViewModel(store, settings);

        viewModel.MinimizeToTrayOnClose = false;

        Assert.Equal(1, store.SaveCount);
        Assert.False(store.Current.MinimizeToTrayOnClose);
    }

    [Fact]
    public void SettingSameValue_DoesNotRewriteFile()
    {
        // ObservableProperty chỉ báo khi giá trị đổi thật — gán lại y nguyên không được
        // sinh ra lượt ghi đĩa thừa.
        var store = new FakeAppSettingsStore();
        var viewModel = new SettingsViewModel(store, store.Current);

        viewModel.MinimizeToTrayOnClose = false;

        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public void SharedSettingsInstance_KeepsOtherTabsChanges()
    {
        // Cả app dùng CHUNG một AppSettings. Nếu mỗi ViewModel tự Load() một bản riêng thì
        // lượt Save() của tab Cài đặt sẽ ghi đè lên thứ tab "Vào server" vừa đổi.
        var settings = new AppSettings();
        var store = new FakeAppSettingsStore { Current = settings };
        var viewModel = new SettingsViewModel(store, settings);

        // Tab khác đổi cấu hình của nó trên cùng một instance...
        settings.LastServer = "74.91.124.21:27015";
        settings.Mode = CS2Utility.Core.Models.AutoConnectMode.Steam;

        // ...rồi tab Cài đặt ghi.
        viewModel.MinimizeToTrayOnClose = true;

        Assert.True(store.Current.MinimizeToTrayOnClose);
        Assert.Equal("74.91.124.21:27015", store.Current.LastServer);
        Assert.Equal(CS2Utility.Core.Models.AutoConnectMode.Steam, store.Current.Mode);
    }
}
