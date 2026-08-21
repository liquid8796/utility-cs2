using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.ViewModels;

/// <summary>Một mức nhịp Space, kèm mô tả dễ hiểu trên giao diện.</summary>
public sealed record BunnyHopCadenceOption(TimeSpan Interval, string Name, string Description)
{
    public override string ToString() => Name;
}

/// <summary>Một phím giữ để kích hoạt bunny hop.</summary>
public sealed record BunnyHopActivationOption(BunnyHopActivationKey Key, string Name, string Description)
{
    public override string ToString() => Name;
}

/// <summary>
/// Tab Bunny Hop: giữ phím kích hoạt để engine mô phỏng nhấn/nhả Space qua SendInput.
/// ViewModel chỉ điều phối phiên chạy và không đụng tới Win32 hay tiến trình game.
/// </summary>
public partial class BunnyHopViewModel : ObservableObject
{
    private static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(3);

    private static readonly IReadOnlyList<BunnyHopCadenceOption> Cadences =
    [
        new(TimeSpan.FromMilliseconds(6), "Phản hồi nhanh · 6 ms", "Nhịp dày nhất, ưu tiên độ nhạy trên máy ổn định."),
        new(TimeSpan.FromMilliseconds(8), "Tối ưu · 8 ms", "Cân bằng độ bám nhịp và độ ổn định; nên dùng mặc định."),
        new(TimeSpan.FromMilliseconds(12), "Ổn định · 12 ms", "Nhịp thưa hơn, nhẹ hơn cho máy yếu hoặc input không ổn định."),
    ];

    private static readonly IReadOnlyList<BunnyHopActivationOption> ActivationKeys =
    [
        new(BunnyHopActivationKey.Mouse4, "Mouse 4", "Giữ nút hông chuột số 1; phím kích hoạt mặc định."),
        new(BunnyHopActivationKey.Mouse5, "Mouse 5", "Giữ nút hông chuột số 2."),
    ];

    private readonly IBunnyHopEngine _engine;
    private readonly IProgress<BunnyHopUpdate> _progress;

    private CancellationTokenSource? _cancellation;
    private Task? _session;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseDetail))]
    private BunnyHopCadenceOption _selectedCadence = Cadences[1];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseDetail))]
    private BunnyHopActivationOption _selectedActivationKey = ActivationKeys[0];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseDetail), nameof(AutoStrafeStatus))]
    private bool _autoStrafeEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseDetail), nameof(VisualLandingStatus))]
    private bool _visualLandingEstimateEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(PhaseText), nameof(PhaseDetail))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand))]
    private bool _isRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseText), nameof(PhaseDetail), nameof(AutoStrafeStatus), nameof(VisualLandingStatus))]
    private BunnyHopPhase? _phase;

    [ObservableProperty]
    private long _jumpCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseDetail))]
    private bool _isActivationKeyDown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseDetail))]
    private bool _isCs2Foreground;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoStrafeStatus), nameof(PhaseDetail))]
    private bool _isForwardKeyDown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoStrafeStatus))]
    private MovementKeys _movementKeys;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisualLandingStatus))]
    private VisualLandingState _visualLandingState;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisualLandingStatus))]
    private double _visualConfidence;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisualLandingStatus))]
    private bool _isVisualLandingSupported = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisualLandingStatus))]
    private bool _isVisualLandingSignalValid;

    [ObservableProperty]
    private long _adaptiveJumpCount;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _lastOperationSucceeded = true;

    public BunnyHopViewModel(IBunnyHopEngine engine)
    {
        _engine = engine;

        // DI khởi tạo ViewModel trên UI thread, nên Progress<T> sẽ marshal cập nhật
        // từ vòng lặp nền về đúng dispatcher trước khi thay đổi property bind lên WPF.
        _progress = new Progress<BunnyHopUpdate>(Apply);
    }

    public IReadOnlyList<BunnyHopCadenceOption> CadenceOptions => Cadences;

    public IReadOnlyList<BunnyHopActivationOption> ActivationKeyOptions => ActivationKeys;

    public bool IsIdle => !IsRunning;

    public string AutoStrafeStatus => !AutoStrafeEnabled
        ? "Đang tắt"
        : Phase is BunnyHopPhase.WaitingForGame or BunnyHopPhase.Paused
            ? "Chờ CS2 ở foreground"
            : Phase != BunnyHopPhase.Active
                ? "Chờ bạn giữ phím kích hoạt"
                : IsForwardKeyDown
                    ? "Hãy thả W để ghép strafe"
                    : MovementKeys switch
                    {
                        MovementKeys.Left => "Chuột trái + A",
                        MovementKeys.Right => "Chuột phải + D",
                        _ => "Chờ bạn xoay chuột",
                    };

    public string VisualLandingStatus => !VisualLandingEstimateEnabled
        ? "Đang tắt"
        : !IsVisualLandingSupported
            ? "Thiết bị không hỗ trợ · nhịp cố định"
            : Phase != BunnyHopPhase.Active
                ? "Chờ bạn giữ phím kích hoạt"
                : !IsVisualLandingSignalValid
                    ? "Tín hiệu không chắc · nhịp cố định"
                    : VisualLandingState == VisualLandingState.ContactLikely
                        ? $"Tín hiệu tiếp đất · điểm heuristic {VisualConfidence:P0}"
                        : "Đang ước lượng · có fallback";

    public string PhaseText => Phase switch
    {
        BunnyHopPhase.WaitingForGame => "Đang chờ CS2",
        BunnyHopPhase.Ready => "Sẵn sàng nhận phím",
        BunnyHopPhase.Active => "Đang bunny hop",
        BunnyHopPhase.Paused => "Đang tạm nghỉ",
        BunnyHopPhase.Stopped => "Đã dừng",
        BunnyHopPhase.Failed => "Không thể chạy",
        _ => "Sẵn sàng",
    };

    public string PhaseDetail => Phase switch
    {
        BunnyHopPhase.Active => ActivePhaseDetail(),
        BunnyHopPhase.WaitingForGame => "Đưa cửa sổ CS2 lên foreground để tool sẵn sàng.",
        BunnyHopPhase.Ready when !IsActivationKeyDown => $"Giữ {SelectedActivationKey.Name} để bắt đầu nhảy.",
        BunnyHopPhase.Paused => "CS2 không ở foreground — nhịp nhảy đã tự dừng.",
        BunnyHopPhase.Failed => "Không thể khởi tạo input hoặc mô phỏng Space/A/D.",
        BunnyHopPhase.Stopped => "Bạn có thể thay đổi cấu hình và bắt đầu phiên mới.",
        _ => $"Mở CS2, bấm Bắt đầu rồi giữ {SelectedActivationKey.Name} khi cần nhảy.",
    };

    private string ActivePhaseDetail()
    {
        var extras = AutoStrafeEnabled && VisualLandingEstimateEnabled
            ? " · auto-strafe + hình ảnh"
            : AutoStrafeEnabled
                ? " · auto-strafe"
                : VisualLandingEstimateEnabled
                    ? " · thích ứng hình ảnh"
                    : string.Empty;
        return $"Đang giữ {SelectedActivationKey.Name} · nhịp {SelectedCadence.Interval.TotalMilliseconds:0} ms{extras}";
    }

    private bool CanStart => !IsRunning;

    /// <summary>Dừng phiên đang chạy khi cửa sổ ứng dụng chuẩn bị đóng.</summary>
    public async Task ShutdownAsync()
    {
        if (_session is not { } session)
        {
            return;
        }

        if (_cancellation is { } cancellation)
        {
            await cancellation.CancelAsync().ConfigureAwait(true);
        }

        // Không giữ cửa sổ vô thời hạn nếu vòng lặp input đang kẹt lúc thoát app.
        await Task.WhenAny(session, Task.Delay(ShutdownGrace)).ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        var options = new BunnyHopOptions
        {
            ActivationKey = SelectedActivationKey.Key,
            JumpInterval = SelectedCadence.Interval,
            PollInterval = TimeSpan.FromMilliseconds(2),
            RequireCs2Foreground = true,
            ProgressInterval = TimeSpan.FromMilliseconds(250),
            AutoStrafeEnabled = AutoStrafeEnabled,
            StrafeDeadZone = 1,
            StrafeReleaseDelay = TimeSpan.FromMilliseconds(30),
            UseVisualLandingEstimate = VisualLandingEstimateEnabled,
        };

        _cancellation = new CancellationTokenSource();
        JumpCount = 0;
        IsActivationKeyDown = false;
        IsCs2Foreground = false;
        IsForwardKeyDown = false;
        MovementKeys = MovementKeys.None;
        VisualLandingState = VisualLandingState.Unknown;
        VisualConfidence = 0;
        IsVisualLandingSupported = true;
        IsVisualLandingSignalValid = false;
        AdaptiveJumpCount = 0;
        Phase = BunnyHopPhase.Ready;
        IsRunning = true;
        SetStatus(true, $"Đã bật. Giữ {SelectedActivationKey.Name} để tool mô phỏng các nhịp Space.");

        try
        {
            var session = _engine.RunAsync(options, _progress, _cancellation.Token);
            _session = session;
            var outcome = await session.ConfigureAwait(true);

            if (outcome == BunnyHopOutcome.Failed)
            {
                Phase = BunnyHopPhase.Failed;
                var message = LastOperationSucceeded
                    ? "Không thể khởi tạo input hoặc mô phỏng Space/A/D. Hãy thử chạy lại tool."
                    : StatusMessage;
                SetStatus(false, message);
            }
            else
            {
                Phase = BunnyHopPhase.Stopped;
                SetStatus(true, $"Đã dừng sau {JumpCount:N0} nhịp nhảy.");
            }
        }
        catch (OperationCanceledException)
        {
            Phase = BunnyHopPhase.Stopped;
            SetStatus(true, $"Đã dừng sau {JumpCount:N0} nhịp nhảy.");
        }
        catch (Exception ex)
        {
            Phase = BunnyHopPhase.Failed;
            SetStatus(false, $"Lỗi không mong muốn: {ex.Message}");
        }
        finally
        {
            IsRunning = false;
            _session = null;
            _cancellation?.Dispose();
            _cancellation = null;
        }
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Stop()
    {
        _cancellation?.Cancel();
        SetStatus(true, "Đang dừng an toàn…");
    }

    private void Apply(BunnyHopUpdate update)
    {
        Phase = update.Phase;
        JumpCount = update.JumpCount;
        IsActivationKeyDown = update.IsActivationKeyDown;
        IsCs2Foreground = update.IsCs2Foreground;
        IsForwardKeyDown = update.IsForwardKeyDown;
        MovementKeys = update.MovementKeys;
        VisualLandingState = update.VisualLandingState;
        VisualConfidence = update.VisualConfidence;
        IsVisualLandingSupported = update.IsVisualLandingSupported;
        IsVisualLandingSignalValid = update.IsVisualLandingSignalValid;
        AdaptiveJumpCount = update.AdaptiveJumpCount;

        if (!string.IsNullOrWhiteSpace(update.Message))
        {
            SetStatus(update.Phase != BunnyHopPhase.Failed, update.Message);
        }
    }

    private void SetStatus(bool succeeded, string message)
    {
        LastOperationSucceeded = succeeded;
        StatusMessage = message;
    }
}
