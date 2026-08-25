using CommunityToolkit.Mvvm.ComponentModel;
using CS2Utility.Core.Models;
using CS2Utility.Services;

namespace CS2Utility.ViewModels;

/// <summary>
/// Item nhẹ cho danh sách profile. Toàn bộ editor vẫn nằm ở ViewModel cha; item chỉ
/// phản chiếu DTO dùng chung để ListBox cập nhật ngay sau mỗi thay đổi.
/// </summary>
public sealed class BunnyHopComboProfileItem : ObservableObject
{
    internal BunnyHopComboProfileItem(BunnyHopComboProfileSettings settings)
    {
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    internal BunnyHopComboProfileSettings Settings { get; }

    public Guid Id => Settings.Id;

    public string Name => Settings.Name;

    public string ActivationKeyName => Settings.ActivationKey is { } key
        ? GetActivationKeyName(key)
        : "Chưa gán phím";

    public string Summary
    {
        get
        {
            var control = Settings.StraightComboControlMode == StraightComboControlMode.MemoryFeedback
                ? "Adaptive memory"
                : "Quỹ đạo cũ";
            var trajectory = Settings.TrajectoryKind switch
            {
                BunnyHopComboTrajectoryKind.Tight => "Kiểm soát",
                BunnyHopComboTrajectoryKind.Momentum => "Cân bằng",
                _ => "Lướt xa",
            };
            return $"{control} · {trajectory} · {Settings.JumpInterval.TotalMilliseconds:0} ms · " +
                   $"sens {Settings.StraightComboSensitivity:0.00}";
        }
    }

    internal void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(ActivationKeyName));
        OnPropertyChanged(nameof(Summary));
    }

    internal static string GetActivationKeyName(BunnyHopActivationKey key) => key switch
    {
        BunnyHopActivationKey.MiddleMouse => "Chuột giữa",
        BunnyHopActivationKey.Mouse4 => "Mouse 4",
        BunnyHopActivationKey.Mouse5 => "Mouse 5",
        BunnyHopActivationKey.LeftAlt => "Alt trái",
        BunnyHopActivationKey.LeftShift => "Shift trái",
        BunnyHopActivationKey.C => "C",
        BunnyHopActivationKey.V => "V",
        BunnyHopActivationKey.X => "X",
        _ => key.ToString(),
    };
}
