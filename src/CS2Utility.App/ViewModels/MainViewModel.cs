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
        BhopViewModel bhop,
        AboutViewModel about)
    {
        Context = context;
        Pages =
        [
            new NavPage("Hiệu năng", "", performance),   // LightningBolt
            new NavPage("Bunny hop", "", bhop),          // Up arrow
            new NavPage("Giới thiệu", "", about),        // Info
        ];
        _selectedPage = Pages[0];
    }

    public Cs2Context Context { get; }

    public IReadOnlyList<NavPage> Pages { get; }
}
