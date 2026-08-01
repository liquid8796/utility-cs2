using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.ViewModels;

/// <summary>
/// Trạng thái phát hiện CS2 dùng chung cho mọi trang (singleton qua DI).
/// </summary>
public partial class Cs2Context : ObservableObject
{
    private readonly ICs2Locator _locator;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFound), nameof(StatusText), nameof(VideoProfileCount))]
    private Cs2Installation? _installation;

    public Cs2Context(ICs2Locator locator)
    {
        _locator = locator;
        Rescan();
    }

    public bool IsFound => Installation is not null;

    public string StatusText => IsFound ? "Đã tìm thấy CS2" : "Không tìm thấy CS2";

    public int VideoProfileCount => Installation?.VideoConfigFiles.Count ?? 0;

    [RelayCommand]
    private void Rescan() => Installation = _locator.Locate();
}
