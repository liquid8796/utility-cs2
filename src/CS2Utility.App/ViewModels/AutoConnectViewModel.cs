using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;
using CS2Utility.Services;

namespace CS2Utility.ViewModels;

/// <summary>Một lựa chọn chế độ kết nối kèm mô tả hiển thị trong ComboBox.</summary>
public sealed record AutoConnectModeOption(AutoConnectMode Mode, string Name, string Description)
{
    public override string ToString() => Name;
}

/// <summary>
/// Tab "Vào server": tự động gửi lại lệnh connect tới server community đang đầy
/// cho tới khi có chỗ, rồi báo bằng tiếng bíp.
/// </summary>
public partial class AutoConnectViewModel : ObservableObject
{
    /// <summary>Giữ nhật ký ở mức này để UI không phình bộ nhớ trong phiên chờ hàng giờ.</summary>
    private const int MaxLogEntries = 600;

    private const string LaunchOptions = "-vconsole -condebug";

    private static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(3);

    private readonly IAutoConnectEngine _engine;
    private readonly IClipboardService _clipboard;
    private readonly IAppSettingsStore _settingsStore;
    private readonly ISystemTweakService _systemTweaks;
    private readonly AppSettings _settings;
    private readonly IProgress<AutoConnectUpdate> _progress;
    private readonly DispatcherTimer _elapsedTimer;

    private CancellationTokenSource? _cancellation;
    private Task<AutoConnectOutcome>? _session;
    private DateTimeOffset _startedAt;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ServerError), nameof(HasServerError))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private string _serverInput = string.Empty;

    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    private bool _showPassword;

    [ObservableProperty]
    private AutoConnectModeOption _selectedMode;

    [ObservableProperty]
    private double _retryDelaySeconds;

    [ObservableProperty]
    private double _attemptTimeoutSeconds;

    [ObservableProperty]
    private double _probeIntervalSeconds;

    [ObservableProperty]
    private int _maxAttempts;

    [ObservableProperty]
    private bool _stayConnected;

    [ObservableProperty]
    private bool _beepOnJoin;

    [ObservableProperty]
    private bool _guardSteamPopups;

    [ObservableProperty]
    private bool _showGameOutput;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(PhaseText), nameof(PhaseDetail))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand))]
    private bool _isRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseText), nameof(PhaseDetail))]
    private AutoConnectPhase _phase = AutoConnectPhase.Idle;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseDetail))]
    private int _attempt;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseDetail))]
    private string _transport = string.Empty;

    [ObservableProperty]
    private string _elapsedText = "00:00";

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _lastOperationSucceeded = true;

    public AutoConnectViewModel(
        IAutoConnectEngine engine,
        IClipboardService clipboard,
        IAppSettingsStore settingsStore,
        AppSettings settings,
        ISystemTweakService systemTweaks)
    {
        _engine = engine;
        _clipboard = clipboard;
        _settingsStore = settingsStore;
        _systemTweaks = systemTweaks;
        _settings = settings;

        // Được tạo trên thread UI (DI chạy trong OnStartup) nên Progress<T> tự
        // marshal mọi cập nhật về đúng thread — ViewModel không cần Dispatcher.
        _progress = new Progress<AutoConnectUpdate>(Apply);

        _elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _elapsedTimer.Tick += (_, _) => UpdateElapsed();

        _selectedMode = ModeOptions.FirstOrDefault(option => option.Mode == _settings.Mode) ?? ModeOptions[0];
        _serverInput = _settings.LastServer;
        _retryDelaySeconds = Clamp(_settings.RetryDelaySeconds, 1, 60, 5);
        _attemptTimeoutSeconds = Clamp(_settings.AttemptTimeoutSeconds, 5, 180, 60);
        _probeIntervalSeconds = Clamp(_settings.ProbeIntervalSeconds, 5, 60, 12);
        _maxAttempts = Math.Clamp(_settings.MaxAttempts, 0, 500);
        _stayConnected = _settings.StayConnected;
        _beepOnJoin = _settings.BeepOnJoin;
        _guardSteamPopups = _settings.GuardSteamPopups;
        _showGameOutput = _settings.ShowGameOutput;

        RecentServers = new ObservableCollection<string>(_settings.RecentServers);
    }

    public IReadOnlyList<AutoConnectModeOption> ModeOptions { get; } =
    [
        new(AutoConnectMode.Auto, "Tự động", "Thử VConsole → netcon, không được thì dùng Steam. Nên để mặc định."),
        new(AutoConnectMode.VConsole, "VConsole", "Cổng -vconsole. Bản CS2 bán lẻ trên Windows KHÔNG mở cổng này."),
        new(AutoConnectMode.Netcon, "netcon", "Cổng -netconport. CS2 trên Windows không mở cổng này."),
        new(AutoConnectMode.Steam, "Steam", "steam://connect + đọc console.log (-condebug). Cách chạy được trên Windows."),
    ];

    /// <summary>Nhật ký hiển thị, cũ nhất ở trên.</summary>
    public ObservableCollection<AutoConnectLogEntry> LogEntries { get; } = [];

    /// <summary>Các server đã dùng gần đây, mới nhất ở đầu.</summary>
    public ObservableCollection<string> RecentServers { get; }

    public string LaunchOptionsText => LaunchOptions;

    public bool IsIdle => !IsRunning;

    public string ServerError =>
        ServerInput.Length == 0 || ServerAddress.TryParse(ServerInput, out _, out var error)
            ? string.Empty
            : error;

    public bool HasServerError => ServerError.Length > 0;

    public string PhaseText => Phase switch
    {
        AutoConnectPhase.Preparing => "Đang mở console",
        AutoConnectPhase.Attempting => "Đang thử vào",
        AutoConnectPhase.Waiting => "Chờ thử lại",
        AutoConnectPhase.Joined => "Đã vào server",
        AutoConnectPhase.Holding => "Đang giữ kết nối",
        AutoConnectPhase.Stopped => "Đã dừng",
        AutoConnectPhase.Failed => "Đã kết thúc",
        _ => "Sẵn sàng",
    };

    public string PhaseDetail
    {
        get
        {
            if (Phase == AutoConnectPhase.Idle)
            {
                return "Nhập IP server rồi bấm Bắt đầu.";
            }

            var parts = new List<string>();
            if (Attempt > 0)
            {
                parts.Add($"lần thử {Attempt}");
            }

            if (Transport.Length > 0)
            {
                parts.Add($"kênh {Transport}");
            }

            return string.Join(" · ", parts);
        }
    }

    private bool CanStart => !IsRunning && ServerAddress.TryParse(ServerInput, out _, out _);

    /// <summary>Lưu cấu hình và dừng phiên đang chạy — gọi khi đóng cửa sổ.</summary>
    public async Task ShutdownAsync()
    {
        PersistSettings();

        if (_session is not { } session)
        {
            return;
        }

        if (_cancellation is { } cancellation)
        {
            await cancellation.CancelAsync().ConfigureAwait(true);
        }

        // Chờ có giới hạn: bộ chắn popup cần vài trăm ms để trả cửa sổ Steam về chỗ cũ,
        // nhưng không được để việc đóng app treo vì thế.
        await Task.WhenAny(session, Task.Delay(ShutdownGrace)).ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        if (!ServerAddress.TryParse(ServerInput, out var server, out var error))
        {
            SetStatus(false, error);
            return;
        }

        var options = new AutoConnectOptions
        {
            Server = server,
            Password = Password,
            Mode = SelectedMode.Mode,
            RetryDelay = TimeSpan.FromSeconds(RetryDelaySeconds),
            AttemptTimeout = TimeSpan.FromSeconds(AttemptTimeoutSeconds),
            ProbeInterval = TimeSpan.FromSeconds(ProbeIntervalSeconds),
            MaxAttempts = MaxAttempts,
            StayConnected = StayConnected,
            BeepOnJoin = BeepOnJoin,
            GuardSteamPopups = GuardSteamPopups,
            IncludeGameOutput = ShowGameOutput,
            SessionLogPath = AppPaths.AutoConnectLogFile,
        };

        ServerInput = server.ToString();
        RememberServer(server.ToString());
        PersistSettings();

        _cancellation = new CancellationTokenSource();
        _startedAt = DateTimeOffset.Now;
        Attempt = 0;
        Transport = string.Empty;
        Phase = AutoConnectPhase.Preparing;
        IsRunning = true;
        ElapsedText = "00:00";
        _elapsedTimer.Start();
        SetStatus(true, $"Đang thử vào {server}. Bạn có thể thu nhỏ app và làm việc khác.");

        _session = _engine.RunAsync(options, _progress, _cancellation.Token);

        try
        {
            var outcome = await _session.ConfigureAwait(true);
            SetStatus(
                outcome is AutoConnectOutcome.Joined or AutoConnectOutcome.Stopped,
                outcome switch
                {
                    AutoConnectOutcome.Joined => $"Đã vào được {server} sau {Attempt} lần thử. GLHF!",
                    AutoConnectOutcome.MaxAttemptsReached => "Đã chạm giới hạn số lần thử — dừng lại.",
                    AutoConnectOutcome.Stopped => "Đã dừng.",
                    _ => "Không mở được kênh tới CS2. Kiểm tra launch options rồi thử lại.",
                });
        }
        catch (OperationCanceledException)
        {
            Phase = AutoConnectPhase.Stopped;
            SetStatus(true, "Đã dừng.");
        }
        catch (Exception ex)
        {
            Phase = AutoConnectPhase.Failed;
            SetStatus(false, $"Lỗi không mong muốn: {ex.Message}");
        }
        finally
        {
            _elapsedTimer.Stop();
            UpdateElapsed();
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
        SetStatus(true, "Đang dừng...");
    }

    [RelayCommand]
    private void UseRecentServer(string? server)
    {
        if (!string.IsNullOrWhiteSpace(server))
        {
            ServerInput = server;
        }
    }

    [RelayCommand]
    private void ClearLog()
    {
        LogEntries.Clear();
        SetStatus(true, string.Empty);
    }

    [RelayCommand]
    private void CopyLaunchOptions()
    {
        var copied = _clipboard.TrySetText(LaunchOptions);
        SetStatus(copied, copied
            ? "Đã copy. Dán vào Steam → chuột phải CS2 → Properties → Launch Options, rồi khởi động lại game."
            : "Không copy được vào clipboard, thử lại.");
    }

    [RelayCommand]
    private void CopyLog()
    {
        if (LogEntries.Count == 0)
        {
            SetStatus(false, "Nhật ký đang trống.");
            return;
        }

        var text = string.Join(
            Environment.NewLine,
            LogEntries.Select(entry => $"[{entry.TimeText}] {entry.Text}"));

        var copied = _clipboard.TrySetText(text);
        SetStatus(copied, copied ? "Đã copy nhật ký vào clipboard." : "Không copy được vào clipboard, thử lại.");
    }

    [RelayCommand]
    private void OpenLogFolder()
    {
        Directory.CreateDirectory(AppPaths.LogFolder);
        _systemTweaks.OpenFolder(AppPaths.LogFolder);
    }

    /// <summary>Nhận cập nhật từ engine (đã ở trên thread UI nhờ <see cref="Progress{T}"/>).</summary>
    private void Apply(AutoConnectUpdate update)
    {
        Phase = update.Phase;
        Attempt = update.Attempt;
        Transport = update.Transport;

        if (update.Entry is not { } entry)
        {
            return;
        }

        LogEntries.Add(entry);
        while (LogEntries.Count > MaxLogEntries)
        {
            LogEntries.RemoveAt(0);
        }
    }

    private void UpdateElapsed()
    {
        var elapsed = DateTimeOffset.Now - _startedAt;
        ElapsedText = elapsed.TotalHours >= 1
            ? $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
            : $"{elapsed.Minutes:00}:{elapsed.Seconds:00}";
    }

    private void RememberServer(string server)
    {
        RecentServers.Remove(server);
        RecentServers.Insert(0, server);
        while (RecentServers.Count > AppSettings.MaxRecentServers)
        {
            RecentServers.RemoveAt(RecentServers.Count - 1);
        }
    }

    private void PersistSettings()
    {
        _settings.LastServer = ServerInput;
        _settings.RecentServers = [.. RecentServers];
        _settings.Mode = SelectedMode.Mode;
        _settings.RetryDelaySeconds = RetryDelaySeconds;
        _settings.AttemptTimeoutSeconds = AttemptTimeoutSeconds;
        _settings.ProbeIntervalSeconds = ProbeIntervalSeconds;
        _settings.MaxAttempts = MaxAttempts;
        _settings.StayConnected = StayConnected;
        _settings.BeepOnJoin = BeepOnJoin;
        _settings.GuardSteamPopups = GuardSteamPopups;
        _settings.ShowGameOutput = ShowGameOutput;
        _settingsStore.Save(_settings);
    }

    private void SetStatus(bool succeeded, string message)
    {
        LastOperationSucceeded = succeeded;
        StatusMessage = message;
    }

    private static double Clamp(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}
