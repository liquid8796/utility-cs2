using CommunityToolkit.Mvvm.ComponentModel;

namespace CS2Utility.ViewModels;

/// <summary>Điều hướng chính: giữ danh sách trang và trang đang chọn.</summary>
public partial class MainViewModel : ObservableObject
{
    [ObservableProperty]
    private NavPage _selectedPage;

    public MainViewModel(
        Cs2Context context,
        PerformanceViewModel performance,
        BunnyHopViewModel bunnyHop,
        AutoConnectViewModel autoConnect,
        SettingsViewModel settings,
        AboutViewModel about)
    {
        Context = context;
        BunnyHop = bunnyHop;
        AutoConnect = autoConnect;
        Settings = settings;
        Pages =
        [
            new NavPage("Hiệu năng", "", performance),      // LightningBolt
            new NavPage("Bunny Hop", "\uE74A", bunnyHop),   // Up
            new NavPage("Vào server", "", autoConnect),     // Globe
            new NavPage("Cài đặt", "", settings),        // Settings
            new NavPage("Giới thiệu", "", about),           // Info
        ];
        _selectedPage = Pages[0];
    }

    public Cs2Context Context { get; }

    public BunnyHopViewModel BunnyHop { get; }

    public AutoConnectViewModel AutoConnect { get; }

    public SettingsViewModel Settings { get; }

    public IReadOnlyList<NavPage> Pages { get; }

    /// <summary>Dừng mọi tác vụ nền trước khi cửa sổ đóng.</summary>
    public Task ShutdownAsync() => Task.WhenAll(AutoConnect.ShutdownAsync(), BunnyHop.ShutdownAsync());
}
