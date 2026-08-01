using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CS2Utility.Core.Models;
using CS2Utility.Core.Services;

namespace CS2Utility.ViewModels;

/// <summary>
/// Bài luyện strafe sync chạy ngay trong CS2 Utility. View chịu trách nhiệm bắt
/// chuột/bàn phím rồi gọi <see cref="Tick"/>; ViewModel chỉ giữ engine và state.
/// </summary>
public partial class StrafeTrainerViewModel : ObservableObject
{
    private readonly StrafeTrainerEngine _engine = new();

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    private double _speed = StrafeTrainerEngine.RunSpeed;

    [ObservableProperty]
    private double _peakSpeed = StrafeTrainerEngine.RunSpeed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SyncGrade))]
    private double _syncPercent;

    [ObservableProperty]
    private StrafeVerdict _verdict = StrafeVerdict.Idle;

    [ObservableProperty]
    private TurnDirection _turn = TurnDirection.None;

    [ObservableProperty]
    private string _coaching = "Bấm \"Bắt đầu\" rồi quét chuột sang trái/phải, giữ A/D tương ứng.";

    [ObservableProperty]
    private bool _leftKeyHeld;

    [ObservableProperty]
    private bool _rightKeyHeld;

    public double SpeedFloor => StrafeTrainerEngine.RunSpeed;

    public double SpeedCeiling => StrafeTrainerEngine.MaxSpeed;

    public string SyncGrade => SyncPercent switch
    {
        >= 92 => "Ngang thao tác pro",
        >= 75 => "Tốt — gần tới đích",
        >= 50 => "Đang tiến bộ",
        > 0 => "Cần luyện thêm",
        _ => "Chưa có dữ liệu",
    };

    /// <summary>View gọi mỗi khung hình khi bài tập đang chạy.</summary>
    public void Tick(double deltaSeconds, double mouseDeltaX, bool leftKeyHeld, bool rightKeyHeld)
    {
        if (!IsActive)
        {
            return;
        }

        LeftKeyHeld = leftKeyHeld;
        RightKeyHeld = rightKeyHeld;
        Publish(_engine.Update(deltaSeconds, mouseDeltaX, leftKeyHeld, rightKeyHeld));
    }

    [RelayCommand]
    private void Start()
    {
        Publish(_engine.Reset());
        IsActive = true;
        Coaching = "Đang chạy — quét chuột và giữ A/D. Nhấn ESC để dừng.";
    }

    [RelayCommand]
    private void Stop()
    {
        IsActive = false;
        LeftKeyHeld = false;
        RightKeyHeld = false;
        Turn = TurnDirection.None;
        Verdict = StrafeVerdict.Idle;
        Coaching = $"Đã dừng. Tốc độ cao nhất: {PeakSpeed:F0} u/s — sync {SyncPercent:F0}%.";
    }

    [RelayCommand]
    private void ResetSession()
    {
        Publish(_engine.Reset());
        Coaching = IsActive
            ? "Đã reset — quét chuột và giữ A/D."
            : "Đã reset. Bấm \"Bắt đầu\" để tập tiếp.";
    }

    private void Publish(StrafeTrainerState state)
    {
        Speed = state.Speed;
        PeakSpeed = state.PeakSpeed;
        SyncPercent = state.SyncPercent;
        Verdict = state.Verdict;
        Turn = state.Turn;

        if (IsActive)
        {
            Coaching = state.Coaching;
        }
    }
}
