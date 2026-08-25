using System.Diagnostics;
using System.IO;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;
using CS2Utility.Services;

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

public enum StraightComboTrajectoryKind
{
    Tight,
    Momentum,
    Smooth,
}

/// <summary>Quỹ đạo tạo đà thử nghiệm, hiệu chỉnh theo sensitivity CS2.</summary>
public sealed record StraightComboMouseProfile(
    StraightComboTrajectoryKind Kind,
    TimeSpan DirectionHold,
    TimeSpan StepInterval,
    int MaximumStep,
    double MaximumYawDegreesPerSecond,
    string Name,
    string Description)
{
    public override string ToString() => Name;
}

/// <summary>Một cơ chế điều khiển chuột có thể chọn cho Auto Combo.</summary>
public sealed record StraightComboControlOption(
    StraightComboControlMode Mode,
    string Name,
    string Description)
{
    public override string ToString() => Name;
}

/// <summary>
/// Tab Bunny Hop: giữ phím kích hoạt để engine mô phỏng nhấn/nhả Space qua SendInput.
/// ViewModel chỉ điều phối phiên chạy và không đụng tới Win32 hay tiến trình game.
/// </summary>
public partial class BunnyHopViewModel : ObservableObject
{
    private const string DefaultProfileSaveStatus =
        "Cấu hình tự lưu vào settings.json. Bấm Lưu để tạo thêm bản sao lưu khôi phục được.";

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
        new(BunnyHopActivationKey.MiddleMouse, "Chuột giữa", "Giữ nút cuộn chuột."),
        new(BunnyHopActivationKey.LeftAlt, "Alt trái", "Giữ Alt trái; hãy kiểm tra bind trong game trước khi dùng."),
        new(BunnyHopActivationKey.LeftShift, "Shift trái", "Giữ Shift trái; hãy kiểm tra bind đi bộ trong game."),
        new(BunnyHopActivationKey.C, "C", "Giữ phím C; chỉ dùng khi không trùng bind CS2."),
        new(BunnyHopActivationKey.V, "V", "Giữ phím V; chỉ dùng khi không trùng bind CS2."),
        new(BunnyHopActivationKey.X, "X", "Giữ phím X; chỉ dùng khi không trùng bind CS2."),
    ];

    private static readonly IReadOnlyList<StraightComboMouseProfile> StraightComboProfiles =
    [
        new(StraightComboTrajectoryKind.Tight,
            TimeSpan.FromMilliseconds(256), TimeSpan.FromMilliseconds(4), 64, 48d,
            "Kiểm soát · chu kỳ S 512 ms",
            "Mở đầu bằng nửa cung 128 ms để giữ tâm; sau đó mỗi phía A/D kéo dài 256 ms, yaw tối đa 48°/s."),
        new(StraightComboTrajectoryKind.Momentum,
            TimeSpan.FromMilliseconds(320), TimeSpan.FromMilliseconds(4), 64, 48d,
            "Cân bằng · chu kỳ S 640 ms",
            "Mở đầu bằng nửa cung 160 ms; nhịp ổn định giữ mỗi phía 320 ms và phản hồi sớm hơn."),
        new(StraightComboTrajectoryKind.Smooth,
            TimeSpan.FromMilliseconds(384), TimeSpan.FromMilliseconds(4), 64, 48d,
            "Lướt xa · chu kỳ S 768 ms",
            "Mặc định: mở đầu nửa cung 192 ms để giữ tâm; sau đó mỗi phía kéo dài 384 ms theo nhịp bay."),
    ];

    private static readonly IReadOnlyList<StraightComboControlOption> StraightComboControls =
    [
        new(
            StraightComboControlMode.PredictedTrajectory,
            "1 · Cơ chế cũ · quỹ đạo dự đoán (mặc định)",
            "Giữ nguyên planner open-loop hiện tại; không cần đọc velocity hoặc view yaw."),
        new(
            StraightComboControlMode.MemoryFeedback,
            "2 · Adaptive read memory · A/D + mouse",
            "Đọc read-only velocity XYZ, vị trí, view yaw và command tick để gain controller chạy cung S thích nghi, khép cross-track và hướng tới 300+ trong điều kiện lý tưởng; tự fallback về cơ chế cũ khi telemetry chưa đủ tin cậy."),
    ];

    private readonly IBunnyHopEngine _engine;
    private readonly IBunnyHopProfileEngine? _profileEngine;
    private readonly IBunnyHopOverlayService _overlayService;
    private readonly IAppSettingsStore? _settingsStore;
    private readonly AppSettings? _settings;

    private CancellationTokenSource? _cancellation;
    private Task? _session;
    private long _sessionGeneration;
    private long _lastAppliedProfileSwitchSequence;
    private bool _loadingSelectedProfile;
    private bool _initializingProfileEditor;
    private bool _repairingProfileEditorSelections;
    private IReadOnlyDictionary<Guid, BunnyHopComboProfile> _runningProfileSnapshot =
        new Dictionary<Guid, BunnyHopComboProfile>();

    public ObservableCollection<BunnyHopComboProfileItem> ComboProfiles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedProfile), nameof(CanDeleteProfile), nameof(CanSaveProfile), nameof(AvailableActivationKeyOptions), nameof(PhaseDetail))]
    [NotifyCanExecuteChangedFor(nameof(DeleteProfileCommand), nameof(SaveProfileCommand), nameof(StartCommand))]
    private BunnyHopComboProfileItem? _selectedComboProfile;

    [ObservableProperty]
    private string _selectedProfileName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseDetail))]
    private Guid? _activeComboProfileId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseDetail))]
    private string _activeComboProfileName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseDetail))]
    private BunnyHopActivationKey? _activeComboProfileActivationKey;

    [ObservableProperty]
    private int _configuredProfileCount;

    /// <summary>
    /// Config vẫn tự ghi vào settings.json sau mỗi thay đổi; cờ này chỉ cho biết còn thay đổi
    /// chưa nằm trong bản sao lưu nào, để nút Lưu có việc rõ ràng để làm.
    /// </summary>
    [ObservableProperty]
    private bool _hasUnsavedProfileChanges;

    [ObservableProperty]
    private string _profileSaveStatus = DefaultProfileSaveStatus;

    [ObservableProperty]
    private long _profileSwitchSequence;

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
    [NotifyPropertyChangedFor(nameof(PhaseDetail), nameof(StraightComboStatus), nameof(StraightComboMouseSteeringHint), nameof(CanConfigureStraightComboMouseSteering), nameof(CanConfigureStraightComboControl), nameof(CanConfigureTerrainAvoidance), nameof(EffectiveSideObstacleAvoidanceEnabled), nameof(EffectiveLowHeadroomAvoidanceEnabled), nameof(SideObstacleAvoidanceStatus), nameof(LowHeadroomAvoidanceStatus))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private bool _autoStraightComboEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseDetail), nameof(StraightComboStatus), nameof(StraightComboMouseSteeringHint))]
    private bool _straightComboMouseSteeringEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseDetail), nameof(StraightComboStatus), nameof(StraightComboCalibrationStatus))]
    private StraightComboMouseProfile _selectedStraightComboProfile = StraightComboProfiles.Single(
        static profile => profile.Kind == StraightComboTrajectoryKind.Smooth);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseDetail), nameof(StraightComboStatus))]
    private StraightComboControlOption _selectedStraightComboControl = StraightComboControls[0];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StraightComboCalibrationStatus))]
    private double _straightComboSensitivity = 1d;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StraightComboCalibrationStatus))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private bool _straightComboSensitivityConfirmed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseDetail), nameof(VisualLandingStatus), nameof(ShowTerrainAvoidanceOptions), nameof(CanConfigureTerrainAvoidance), nameof(EffectiveSideObstacleAvoidanceEnabled), nameof(EffectiveLowHeadroomAvoidanceEnabled), nameof(SideObstacleAvoidanceStatus), nameof(LowHeadroomAvoidanceStatus))]
    private bool _visualLandingEstimateEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveSideObstacleAvoidanceEnabled), nameof(SideObstacleAvoidanceStatus))]
    private bool _sideObstacleAvoidanceEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveLowHeadroomAvoidanceEnabled), nameof(LowHeadroomAvoidanceStatus))]
    private bool _lowHeadroomAvoidanceEnabled;

    [ObservableProperty]
    private bool _bunnyHopOverlayEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(CanAddProfile), nameof(CanDeleteProfile), nameof(PhaseText), nameof(PhaseDetail), nameof(CanConfigureStraightComboMouseSteering), nameof(CanConfigureStraightComboControl), nameof(CanConfigureTerrainAvoidance), nameof(SideObstacleAvoidanceStatus), nameof(LowHeadroomAvoidanceStatus))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(AddProfileCommand), nameof(DeleteProfileCommand))]
    private bool _isRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseText), nameof(PhaseDetail), nameof(AutoStrafeStatus), nameof(StraightComboStatus), nameof(VisualLandingStatus))]
    private BunnyHopPhase? _phase;

    [ObservableProperty]
    private long _jumpCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseDetail))]
    private bool _isActivationKeyDown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseDetail), nameof(StraightComboStatus))]
    private bool _isCs2Foreground;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoStrafeStatus), nameof(StraightComboStatus), nameof(PhaseDetail))]
    private bool _isForwardKeyDown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoStrafeStatus), nameof(StraightComboStatus))]
    private MovementKeys _movementKeys;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StraightComboStatus))]
    private StraightComboPhase _straightComboPhase;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StraightComboStatus))]
    private int _syntheticMouseOffsetX;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StraightComboStatus))]
    private long _straightComboCycleCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StraightComboStatus), nameof(PhaseDetail))]
    private bool _requiresStraightComboRearm;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StraightComboStatus), nameof(PhaseDetail))]
    private bool _isMemoryFeedbackActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StraightComboStatus))]
    private MemoryFeedbackState _memoryFeedbackState;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StraightComboStatus))]
    private string _memoryFilterStatus = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StraightComboStatus))]
    private string _memoryControllerStatus = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StraightComboStatus))]
    private bool _isMemoryTelemetryValid;

    [ObservableProperty]
    private bool _isMemoryTelemetryMonitorActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StraightComboStatus))]
    private double _memoryHorizontalSpeed;

    [ObservableProperty]
    private double _memoryVelocityX;

    [ObservableProperty]
    private double _memoryVelocityY;

    [ObservableProperty]
    private double _memoryVerticalVelocity;

    [ObservableProperty]
    private double _memoryViewYawDegrees;

    [ObservableProperty]
    private double _memoryVelocityHeadingDegrees;

    [ObservableProperty]
    private double _memoryHeadingErrorDegrees;

    [ObservableProperty]
    private double _memoryTelemetryConfidence;

    [ObservableProperty]
    private double _memoryTickConfidence;

    [ObservableProperty]
    private double _memoryRouteErrorDegrees;

    [ObservableProperty]
    private double _memoryViewRouteErrorDegrees;

    [ObservableProperty]
    private int _memoryMouseDeltaX;

    [ObservableProperty]
    private bool _isMemoryTickSynchronized;

    [ObservableProperty]
    private bool _hasMemoryEnvironmentTelemetry;

    [ObservableProperty]
    private bool _hasMemoryTerrainTelemetry;

    [ObservableProperty]
    private bool _hasMemoryStaminaTelemetry;

    [ObservableProperty]
    private double? _memoryStamina;

    [ObservableProperty]
    private double? _memoryGroundSlopeDegrees;

    [ObservableProperty]
    private double? _memorySurfaceFriction;

    [ObservableProperty]
    private int? _memoryCommandTick;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SideObstacleAvoidanceStatus), nameof(LowHeadroomAvoidanceStatus))]
    private bool _isMapGeometrySupported;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SideObstacleAvoidanceStatus), nameof(LowHeadroomAvoidanceStatus))]
    private bool _isMapGeometryValid;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SideObstacleAvoidanceStatus), nameof(LowHeadroomAvoidanceStatus))]
    private string _mapGeometryDiagnosticCode = string.Empty;

    [ObservableProperty]
    private string _currentMapName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SideObstacleAvoidanceStatus))]
    private double _leftObstacleClearance;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SideObstacleAvoidanceStatus))]
    private double _rightObstacleClearance;

    [ObservableProperty]
    private double _forwardObstacleClearance;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LowHeadroomAvoidanceStatus))]
    private double _overheadObstacleClearance;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SideObstacleAvoidanceStatus))]
    private SideObstacleAvoidanceState _sideObstacleAvoidanceState =
        SideObstacleAvoidanceState.WaitingForGeometry;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LowHeadroomAvoidanceStatus))]
    private LowHeadroomAvoidanceState _lowHeadroomAvoidanceState =
        LowHeadroomAvoidanceState.WaitingForGeometry;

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
        : this(engine, NullBunnyHopOverlayService.Instance)
    {
    }

    public BunnyHopViewModel(IBunnyHopEngine engine, IBunnyHopOverlayService overlayService)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _overlayService = overlayService ?? throw new ArgumentNullException(nameof(overlayService));

    }

    /// <summary>Constructor production: bộ profile dùng supervisor, settings chung và overlay.</summary>
    public BunnyHopViewModel(
        IBunnyHopEngine engine,
        IBunnyHopProfileEngine profileEngine,
        IBunnyHopOverlayService overlayService,
        IAppSettingsStore settingsStore,
        AppSettings settings)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _profileEngine = profileEngine ?? throw new ArgumentNullException(nameof(profileEngine));
        _overlayService = overlayService ?? throw new ArgumentNullException(nameof(overlayService));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _ = BunnyHopProfileSettingsNormalizer.Normalize(_settings);
        var selectedProfileId = _settings.SelectedBunnyHopComboProfileId;
        _initializingProfileEditor = true;
        try
        {
            BunnyHopOverlayEnabled = _settings.BunnyHopOverlayEnabled;
            foreach (var profile in _settings.BunnyHopComboProfiles)
            {
                ComboProfiles.Add(new BunnyHopComboProfileItem(profile));
            }

            SelectedComboProfile = ComboProfiles.FirstOrDefault(
                                       item => item.Id == selectedProfileId) ??
                                   ComboProfiles.FirstOrDefault();
        }
        finally
        {
            _initializingProfileEditor = false;
        }

        LoadSelectedProfile(SelectedComboProfile);
        NotifyProfileCollectionChanged();
    }

    public IReadOnlyList<BunnyHopCadenceOption> CadenceOptions => Cadences;

    public IReadOnlyList<BunnyHopActivationOption> ActivationKeyOptions => ActivationKeys;

    public IReadOnlyList<BunnyHopActivationOption> AvailableActivationKeyOptions
    {
        get
        {
            var selectedId = SelectedComboProfile?.Id;
            var used = ComboProfiles
                .Where(item => item.Id != selectedId)
                .Select(item => item.Settings.ActivationKey)
                .OfType<BunnyHopActivationKey>()
                .ToHashSet();
            return ActivationKeys.Where(option => !used.Contains(option.Key)).ToArray();
        }
    }

    public IReadOnlyList<StraightComboMouseProfile> StraightComboProfileOptions => StraightComboProfiles;

    public IReadOnlyList<StraightComboControlOption> StraightComboControlOptions => StraightComboControls;

    private BunnyHopCadenceOption EffectiveSelectedCadence => SelectedCadence ?? Cadences[1];

    private BunnyHopActivationOption EffectiveSelectedActivationKey =>
        SelectedActivationKey ?? ActivationKeys[0];

    private StraightComboMouseProfile EffectiveSelectedStraightComboProfile =>
        SelectedStraightComboProfile ?? StraightComboProfiles.Single(static profile =>
            profile.Kind == StraightComboTrajectoryKind.Smooth);

    private StraightComboControlOption EffectiveSelectedStraightComboControl =>
        SelectedStraightComboControl ?? StraightComboControls[0];

    public string StraightComboCalibrationStatus =>
        $"sens {StraightComboSensitivity:0.00} · m_yaw 0.022 · yaw ≤ {EffectiveSelectedStraightComboProfile.MaximumYawDegreesPerSecond:0}°/s · mô hình 64 Hz · " +
        (StraightComboSensitivityConfirmed ? "ĐÃ XÁC NHẬN" : "CHƯA XÁC NHẬN");

    public bool IsIdle => !IsRunning;

    public bool HasSelectedProfile => SelectedComboProfile is not null;

    public bool CanAddProfile => IsIdle && AvailableActivationKeyOptions.Count > 0;

    public bool CanDeleteProfile => IsIdle && SelectedComboProfile is not null;

    /// <summary>
    /// Sao lưu được cả khi bộ profile đang chạy: ghi file không đụng vào vòng lặp input,
    /// và người dùng thường muốn chốt bản sao ngay sau khi vừa chỉnh xong config.
    /// </summary>
    public bool CanSaveProfile =>
        _settings is not null && _settingsStore is not null && SelectedComboProfile is not null;

    public bool CanConfigureStraightComboMouseSteering => IsIdle && AutoStraightComboEnabled;

    public bool CanConfigureStraightComboControl => IsIdle && AutoStraightComboEnabled;

    public bool ShowTerrainAvoidanceOptions => VisualLandingEstimateEnabled;

    public bool CanConfigureTerrainAvoidance =>
        IsIdle && AutoStraightComboEnabled && VisualLandingEstimateEnabled;

    public bool EffectiveSideObstacleAvoidanceEnabled =>
        AutoStraightComboEnabled && VisualLandingEstimateEnabled && SideObstacleAvoidanceEnabled;

    public bool EffectiveLowHeadroomAvoidanceEnabled =>
        AutoStraightComboEnabled && VisualLandingEstimateEnabled && LowHeadroomAvoidanceEnabled;

    public string SideObstacleAvoidanceStatus => !SideObstacleAvoidanceEnabled
        ? "Đang tắt"
        : !VisualLandingEstimateEnabled
            ? "Cần bật quan sát địa hình qua memory game"
            : !AutoStraightComboEnabled
                ? "Cần bật Auto Combo · chưa điều khiển A/D + mouse"
                : !IsRunning
                    ? "READ WAIT · chờ bắt đầu phiên"
                    : FormatSideObstacleAvoidanceStatus();

    public string LowHeadroomAvoidanceStatus => !LowHeadroomAvoidanceEnabled
        ? "Đang tắt"
        : !VisualLandingEstimateEnabled
            ? "Cần bật quan sát địa hình qua memory game"
            : !AutoStraightComboEnabled
                ? "Cần bật Auto Combo · chưa điều khiển A/D + mouse"
                : !IsRunning
                    ? "READ WAIT · chờ bắt đầu phiên"
                    : FormatLowHeadroomAvoidanceStatus();

    private string FormatSideObstacleAvoidanceStatus()
    {
        if (SideObstacleAvoidanceState == SideObstacleAvoidanceState.Unsupported)
        {
            return "UNSUPPORTED · không có geometry map";
        }

        if (SideObstacleAvoidanceState == SideObstacleAvoidanceState.Stale)
        {
            return "STALE · READ WAIT";
        }

        if (!IsMapGeometryValid ||
            SideObstacleAvoidanceState is SideObstacleAvoidanceState.Disabled or
                SideObstacleAvoidanceState.WaitingForGeometry)
        {
            return FormatGeometryWaitStatus();
        }

        return SideObstacleAvoidanceState switch
        {
            SideObstacleAvoidanceState.Clear =>
                $"CLEAR · L {FormatClearance(LeftObstacleClearance)} · R {FormatClearance(RightObstacleClearance)}",
            SideObstacleAvoidanceState.AvoidingLeft => "AVOID L · đang né sang trái",
            SideObstacleAvoidanceState.AvoidingRight => "AVOID R · đang né sang phải",
            SideObstacleAvoidanceState.Blocked => "BLOCKED · giữ neutral an toàn",
            _ => FormatGeometryWaitStatus(),
        };
    }

    private string FormatLowHeadroomAvoidanceStatus()
    {
        if (LowHeadroomAvoidanceState == LowHeadroomAvoidanceState.Unsupported)
        {
            return "UNSUPPORTED · không có geometry map";
        }

        if (LowHeadroomAvoidanceState == LowHeadroomAvoidanceState.Stale)
        {
            return "STALE · READ WAIT";
        }

        if (!IsMapGeometryValid ||
            LowHeadroomAvoidanceState is LowHeadroomAvoidanceState.Disabled or
                LowHeadroomAvoidanceState.WaitingForGeometry)
        {
            return FormatGeometryWaitStatus();
        }

        return LowHeadroomAvoidanceState switch
        {
            LowHeadroomAvoidanceState.Clear =>
                $"CLEAR · HEAD {FormatClearance(OverheadObstacleClearance)}",
            LowHeadroomAvoidanceState.AvoidingLeft => "LOW HEADROOM · né trái",
            LowHeadroomAvoidanceState.AvoidingRight => "LOW HEADROOM · né phải",
            LowHeadroomAvoidanceState.HoldingJump => "LOW HEADROOM · tạm ngắt nhịp Space",
            _ => FormatGeometryWaitStatus(),
        };
    }

    private string FormatGeometryWaitStatus()
    {
        var diagnostic = string.IsNullOrWhiteSpace(MapGeometryDiagnosticCode)
            ? string.Empty
            : $" · {MapGeometryDiagnosticCode.Trim().ToUpperInvariant()}";
        return $"READ WAIT{diagnostic}";
    }

    private static string FormatClearance(double clearance) =>
        double.IsFinite(clearance) && clearance >= 0d ? $"{clearance:0} u" : "—";

    public string StraightComboMouseSteeringHint => !AutoStraightComboEnabled
        ? "Bật auto combo để dùng chế độ rẽ theo chuột vật lý."
        : StraightComboMouseSteeringEnabled
            ? "Lia chuột trái/phải để tạm ưu tiên A/D; khi dừng lia, tool nhả A/D, chờ nhịp neutral rồi nối lại cung S quanh hướng hiện tại mà không kéo ngược camera."
            : "Giữ chuột ổn định để planner tự chạy cung S đường thẳng.";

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

    public string StraightComboStatus
    {
        get
        {
            var activeProfile = GetActiveRuntimeProfile();
            var controlMode = activeProfile?.StraightComboControlMode ??
                              EffectiveSelectedStraightComboControl.Mode;
            var comboConfigured = _profileEngine is not null
                ? SelectedComboProfile is not null
                : AutoStraightComboEnabled;
            var status = !comboConfigured
                ? "Đang tắt"
                : !IsCs2Foreground && Phase is BunnyHopPhase.WaitingForGame or BunnyHopPhase.Paused
                    ? "CHỜ CS2 Ở FOREGROUND"
                    : RequiresStraightComboRearm
                        ? "NHẢ RỒI GIỮ LẠI PHÍM KÍCH HOẠT"
                        : Phase is BunnyHopPhase.WaitingForGame or BunnyHopPhase.Paused
                            ? "ĐANG TẠM DỪNG"
                            : Phase != BunnyHopPhase.Active
                                ? "CHỜ BẠN GIỮ PHÍM KÍCH HOẠT"
                                : IsForwardKeyDown
                                    ? "CHỜ THẢ W · CHỈ ĐANG PHÁT SPACE"
                                    : StraightComboPhase switch
                                    {
                                        StraightComboPhase.PhysicalSteeringLeft => "BẠN ĐANG RẼ TRÁI · A THEO CHUỘT",
                                        StraightComboPhase.PhysicalSteeringRight => "BẠN ĐANG RẼ PHẢI · D THEO CHUỘT",
                                        StraightComboPhase.ResumingAutomatic => "ĐANG NỐI LẠI QUỸ ĐẠO",
                                        StraightComboPhase.RouteAligning =>
                                            $"CĂN ROUTE · VIEW {MemoryViewRouteErrorDegrees:+0.0;-0.0;0.0}° · " +
                                            $"DX {MemoryMouseDeltaX:+0;-0;0}",
                                        StraightComboPhase.LeftArc when controlMode ==
                                            StraightComboControlMode.MemoryFeedback =>
                                            $"ADAPTIVE A · ROUTE {MemoryRouteErrorDegrees:+0.0;-0.0;0.0}° · " +
                                            $"VIEW {MemoryViewRouteErrorDegrees:+0.0;-0.0;0.0}° · " +
                                            $"DX {MemoryMouseDeltaX:+0;-0;0}",
                                        StraightComboPhase.RightArc when controlMode ==
                                            StraightComboControlMode.MemoryFeedback =>
                                            $"ADAPTIVE D · ROUTE {MemoryRouteErrorDegrees:+0.0;-0.0;0.0}° · " +
                                            $"VIEW {MemoryViewRouteErrorDegrees:+0.0;-0.0;0.0}° · " +
                                            $"DX {MemoryMouseDeltaX:+0;-0;0}",
                                        StraightComboPhase.LeftArc => $"VÒNG TRÁI · A + CHUỘT ← · X {SyntheticMouseOffsetX:+0;-0;0}",
                                        StraightComboPhase.RightArc => $"VÒNG PHẢI · D + CHUỘT → · X {SyntheticMouseOffsetX:+0;-0;0}",
                                        StraightComboPhase.Arming => "ĐANG CĂN TÂM QUỸ ĐẠO",
                                        _ => $"SẴN SÀNG · {StraightComboCycleCount:N0} CẶP QUÉT",
                                    };

            if (controlMode != StraightComboControlMode.MemoryFeedback ||
                Phase != BunnyHopPhase.Active ||
                IsForwardKeyDown ||
                StraightComboPhase is StraightComboPhase.PhysicalSteeringLeft or StraightComboPhase.PhysicalSteeringRight)
            {
                return status;
            }

            var memory = MemoryFeedbackState switch
            {
                MemoryFeedbackState.Active => $"ADAPTIVE MEMORY · ACTIVE · {MemoryHorizontalSpeed:0} u/s",
                MemoryFeedbackState.LandingSynchronized =>
                    $"ADAPTIVE MEMORY · CONTACT SYNC · {MemoryHorizontalSpeed:0} u/s",
                MemoryFeedbackState.Filtering =>
                    $"ADAPTIVE MEMORY · FILTER {DisplayPipelineStatus(MemoryFilterStatus)} · FALLBACK CƠ CHẾ CŨ",
                MemoryFeedbackState.SafetyFallback =>
                    $"ADAPTIVE MEMORY · SAFETY {DisplayPipelineStatus(MemoryControllerStatus)} · FALLBACK CƠ CHẾ CŨ",
                MemoryFeedbackState.PhysicalOverride => "ADAPTIVE MEMORY · ƯU TIÊN CHUỘT VẬT LÝ",
                MemoryFeedbackState.WaitingForHandoffAnchor =>
                    "ADAPTIVE MEMORY · CHỜ MẪU SAU CÚ RẼ · GIỮ NEUTRAL",
                MemoryFeedbackState.YawOnlyRecovery =>
                    "ADAPTIVE MEMORY · YAW-ONLY · ĐANG ĐÓNG CAMERA VỀ ROUTE",
                MemoryFeedbackState.StaleHold =>
                    "ADAPTIVE MEMORY · MẪU CŨ · GIỮ NEUTRAL",
                MemoryFeedbackState.WaitingForTelemetry => "ADAPTIVE MEMORY · CHỜ TELEMETRY · FALLBACK CƠ CHẾ CŨ",
                _ => IsMemoryTelemetryValid
                    ? "ADAPTIVE MEMORY · CHƯA ĐỦ ĐIỀU KIỆN · FALLBACK CƠ CHẾ CŨ"
                    : "ADAPTIVE MEMORY · CHƯA HỢP LỆ · FALLBACK CƠ CHẾ CŨ",
            };
            return $"{memory} · {status}";
        }
    }

    private static string DisplayPipelineStatus(string status) =>
        string.IsNullOrWhiteSpace(status) ? "ĐANG KHỞI TẠO" : status.Trim().ToUpperInvariant();

    public string VisualLandingStatus => !VisualLandingEstimateEnabled
        ? "Đang tắt"
        : !IsVisualLandingSupported
            ? "Môi trường không hỗ trợ đọc memory · nhịp cố định"
            : Phase != BunnyHopPhase.Active
                ? "Chờ bạn giữ phím kích hoạt"
                : !IsVisualLandingSignalValid
                    ? "Chưa đọc được trạng thái game · nhịp cố định"
                    : VisualLandingState == VisualLandingState.ContactLikely
                        ? $"Đã đọc cạnh tiếp đất · tin cậy {VisualConfidence:P0}"
                        : "Đang đọc trạng thái on-ground · có fallback";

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
        BunnyHopPhase.Ready when _profileEngine is not null =>
            $"Đang nghe {ConfiguredProfileCount:N0} profile; giữ một phím profile để bắt đầu combo.",
        BunnyHopPhase.Ready when !IsActivationKeyDown => $"Giữ {EffectiveSelectedActivationKey.Name} để bắt đầu nhảy.",
        BunnyHopPhase.Paused when !IsCs2Foreground =>
            "Đưa cửa sổ CS2 lên foreground; mọi input mô phỏng vẫn đang dừng.",
        BunnyHopPhase.Paused when _profileEngine is not null && RequiresStraightComboRearm =>
            "Các phím giữ lúc mất focus đã bị khóa; nhả rồi nhấn lại profile cần dùng trong CS2.",
        BunnyHopPhase.Paused when RequiresStraightComboRearm =>
            $"Đã khóa auto-mouse sau khi mất focus; nhả rồi giữ lại {EffectiveSelectedActivationKey.Name} để chạy tiếp.",
        BunnyHopPhase.Paused => "Phiên đang tạm dừng an toàn.",
        BunnyHopPhase.Failed => "Không thể khởi tạo hoặc mô phỏng Space/A/D/chuột.",
        BunnyHopPhase.Stopped => "Bạn có thể thay đổi cấu hình và bắt đầu phiên mới.",
        _ when _profileEngine is not null =>
            "Tạo profile, xác nhận sensitivity rồi bật bộ lắng nghe; nút bật không tự phát input.",
        _ => $"Mở CS2, bấm Bắt đầu rồi giữ {EffectiveSelectedActivationKey.Name} khi cần nhảy.",
    };

    private string ActivePhaseDetail()
    {
        var activeProfile = GetActiveRuntimeProfile();
        if (activeProfile is not null)
        {
            var usesMemory = activeProfile.UseVisualLandingEstimate ||
                             activeProfile.StraightComboControlMode == StraightComboControlMode.MemoryFeedback;
            var extras = (activeProfile.StraightComboMouseSteeringEnabled, usesMemory) switch
            {
                (true, true) => " · rẽ theo chuột + memory",
                (true, false) => " · rẽ theo chuột",
                (false, true) => " · memory",
                _ => string.Empty,
            };
            return $"{activeProfile.Name} · " +
                   $"{BunnyHopComboProfileItem.GetActivationKeyName(activeProfile.ActivationKey)} · " +
                   $"nhịp {activeProfile.JumpInterval.TotalMilliseconds:0} ms{extras}";
        }

        var usesAnyMemory = VisualLandingEstimateEnabled ||
                            (AutoStraightComboEnabled &&
                             EffectiveSelectedStraightComboControl.Mode == StraightComboControlMode.MemoryFeedback);
        var legacyExtras = (AutoStraightComboEnabled, StraightComboMouseSteeringEnabled, AutoStrafeEnabled, usesAnyMemory) switch
        {
            (true, true, _, true) => " · combo + rẽ theo chuột + memory",
            (true, true, _, false) => " · combo + rẽ theo chuột",
            (true, _, _, true) => " · combo thẳng + memory",
            (true, _, _, false) => " · combo thẳng tự động",
            (_, _, true, true) => " · auto-strafe + memory",
            (_, _, true, false) => " · auto-strafe",
            (_, _, _, true) => " · thích ứng memory",
            _ => string.Empty,
        };
        return $"Đang giữ {EffectiveSelectedActivationKey.Name} · nhịp {EffectiveSelectedCadence.Interval.TotalMilliseconds:0} ms{legacyExtras}";
    }

    private BunnyHopComboProfile? GetActiveRuntimeProfile() =>
        ActiveComboProfileId is { } id && _runningProfileSnapshot.TryGetValue(id, out var profile)
            ? profile
            : null;

    private bool CanStart => !IsRunning && (_profileEngine is null
        ? !AutoStraightComboEnabled || StraightComboSensitivityConfirmed
        : CanStartProfileSession());

    private bool CanStartProfileSession()
    {
        if (ComboProfiles.Count == 0)
        {
            return false;
        }

        var ids = new HashSet<Guid>();
        var keys = new HashSet<BunnyHopActivationKey>();
        foreach (var item in ComboProfiles)
        {
            if (item is null)
            {
                return false;
            }

            var settings = item.Settings;
            if (settings.Id == Guid.Empty ||
                !ids.Add(settings.Id) ||
                settings.ActivationKey is not { } key ||
                !keys.Add(key) ||
                !settings.StraightComboSensitivityConfirmed ||
                string.IsNullOrWhiteSpace(settings.Name) ||
                settings.Name.Trim().Length > 64 ||
                settings.Name.Any(char.IsControl))
            {
                return false;
            }
        }

        return true;
    }

    [RelayCommand(CanExecute = nameof(CanAddProfile))]
    private void AddProfile()
    {
        if (_settings is null || _settingsStore is null || !CanAddProfile)
        {
            return;
        }

        PersistSelectedProfile();
        var key = AvailableActivationKeyOptions.First().Key;
        var source = SelectedComboProfile?.Settings;
        var settings = source is null
            ? CreateDefaultProfileSettings(key)
            : CloneProfileSettings(source, key);
        settings.Name = CreateUniqueProfileName();

        _settings.BunnyHopComboProfiles.Add(settings);
        var item = new BunnyHopComboProfileItem(settings);
        ComboProfiles.Add(item);
        SelectedComboProfile = item;
        NotifyProfileCollectionChanged();
        SaveProfileSettings();
        SetStatus(true, $"Đã tạo {settings.Name} với phím {item.ActivationKeyName}.");
    }

    [RelayCommand(CanExecute = nameof(CanDeleteProfile))]
    private void DeleteProfile()
    {
        if (_settings is null || _settingsStore is null || SelectedComboProfile is not { } selected)
        {
            return;
        }

        var index = ComboProfiles.IndexOf(selected);
        _ = ComboProfiles.Remove(selected);
        _ = _settings.BunnyHopComboProfiles.Remove(selected.Settings);
        SelectedComboProfile = ComboProfiles.Count == 0
            ? null
            : ComboProfiles[Math.Clamp(index, 0, ComboProfiles.Count - 1)];
        NotifyProfileCollectionChanged();
        SaveProfileSettings();
        SetStatus(true, $"Đã xóa profile {selected.Name}.");
    }

    /// <summary>
    /// Chốt trạng thái editor xuống settings.json rồi ghi thêm một bản sao lưu có dấu thời gian,
    /// để mỗi lần chỉnh config combo đều có điểm khôi phục riêng thay vì chỉ một file duy nhất.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSaveProfile))]
    private void SaveProfile()
    {
        if (_settings is null || _settingsStore is null || SelectedComboProfile is not { } selected)
        {
            return;
        }

        PersistSelectedProfile();

        // PersistSelectedProfile bỏ qua khi editor đang nạp lại; save ở đây để nút luôn ghi thật.
        SaveProfileSettings();

        var backupFile = _settingsStore.SaveBackup(_settings);
        var timestamp = DateTime.Now.ToString("HH:mm:ss");
        if (backupFile is null)
        {
            ProfileSaveStatus = $"Đã lưu {timestamp} · KHÔNG tạo được bản sao lưu (kiểm tra quyền ghi %APPDATA%).";
            SetStatus(false, $"Đã lưu {selected.Name} nhưng không ghi được bản sao lưu.");
            return;
        }

        HasUnsavedProfileChanges = false;
        ProfileSaveStatus = $"Đã lưu {timestamp} · sao lưu {Path.GetFileName(backupFile)}";
        SetStatus(true, $"Đã lưu {selected.Name} và sao lưu vào {Path.GetFileName(backupFile)}.");
    }

    partial void OnSelectedComboProfileChanged(
        BunnyHopComboProfileItem? oldValue,
        BunnyHopComboProfileItem? newValue)
    {
        if (_profileEngine is null || _initializingProfileEditor)
        {
            return;
        }

        if (oldValue is not null)
        {
            PersistSelectedProfile(oldValue);
        }

        if (_settings is not null)
        {
            _settings.SelectedBunnyHopComboProfileId = newValue?.Id;
        }

        LoadSelectedProfile(newValue);
        NotifyProfileCollectionChanged();
        SaveProfileSettings();
    }

    partial void OnSelectedProfileNameChanged(string value)
    {
        // WPF có thể phát một giá trị null tạm thời khi đổi focus/disable editor.
        // Nullable annotations không ngăn được giá trị runtime đó đi qua binding.
        if (value is null)
        {
            RepairProfileEditorSelections();
            return;
        }

        if (_loadingSelectedProfile || SelectedComboProfile is not { } selected)
        {
            return;
        }

        var normalized = value.Trim();
        selected.Settings.Name = normalized;
        selected.Refresh();
        if (!string.IsNullOrWhiteSpace(normalized))
        {
            if (!string.Equals(value, normalized, StringComparison.Ordinal))
            {
                _loadingSelectedProfile = true;
                try
                {
                    SelectedProfileName = normalized;
                }
                finally
                {
                    _loadingSelectedProfile = false;
                }
            }

            SaveProfileSettings();
        }

        StartCommand.NotifyCanExecuteChanged();
    }

    private void LoadSelectedProfile(BunnyHopComboProfileItem? item)
    {
        _loadingSelectedProfile = true;
        try
        {
            AutoStrafeEnabled = false;
            AutoStraightComboEnabled = item is not null;
            if (item is null)
            {
                SelectedProfileName = string.Empty;
                return;
            }

            var settings = item.Settings;
            SelectedProfileName = settings.Name;
            SelectedActivationKey = ActivationKeys.FirstOrDefault(option =>
                                        option.Key == settings.ActivationKey) ??
                                    ActivationKeys[0];
            SelectedCadence = Cadences.OrderBy(option =>
                                  Math.Abs((option.Interval - settings.JumpInterval).TotalMilliseconds))
                              .First();
            SelectedStraightComboProfile = StraightComboProfiles.First(profile =>
                (int)profile.Kind == (int)settings.TrajectoryKind);
            SelectedStraightComboControl = StraightComboControls.First(option =>
                option.Mode == settings.StraightComboControlMode);
            StraightComboSensitivity = settings.StraightComboSensitivity;
            StraightComboSensitivityConfirmed = settings.StraightComboSensitivityConfirmed;
            StraightComboMouseSteeringEnabled = settings.StraightComboMouseSteeringEnabled;
            VisualLandingEstimateEnabled = settings.UseVisualLandingEstimate;
            SideObstacleAvoidanceEnabled = settings.UseSideObstacleAvoidance;
            LowHeadroomAvoidanceEnabled = settings.UseLowHeadroomAvoidance;
        }
        finally
        {
            _loadingSelectedProfile = false;
        }
    }

    private void PersistSelectedProfile(BunnyHopComboProfileItem? item = null)
    {
        if (_profileEngine is null || _loadingSelectedProfile || (item ?? SelectedComboProfile) is not { } selected)
        {
            return;
        }

        RepairProfileEditorSelections();
        if (SelectedActivationKey is not { } activationKey ||
            SelectedCadence is not { } cadence ||
            SelectedStraightComboProfile is not { } trajectory ||
            SelectedStraightComboControl is not { } control)
        {
            SetStatus(false, "Editor profile chưa nạp đủ lựa chọn. Hãy chọn lại profile rồi thử bật lại.");
            StartCommand.NotifyCanExecuteChanged();
            return;
        }

        var settings = selected.Settings;
        if (ReferenceEquals(selected, SelectedComboProfile))
        {
            if (!string.IsNullOrWhiteSpace(SelectedProfileName))
            {
                settings.Name = SelectedProfileName;
            }

            if (ComboProfiles.All(candidate =>
                    candidate.Id == selected.Id ||
                    candidate.Settings.ActivationKey != activationKey.Key))
            {
                settings.ActivationKey = activationKey.Key;
            }
            settings.JumpInterval = cadence.Interval;
            settings.TrajectoryKind = (BunnyHopComboTrajectoryKind)(int)trajectory.Kind;
            settings.StraightComboMouseSteeringEnabled = StraightComboMouseSteeringEnabled;
            settings.StraightComboControlMode = control.Mode;
            settings.StraightComboSensitivity = StraightComboSensitivity;
            settings.StraightComboSensitivityConfirmed = StraightComboSensitivityConfirmed;
            settings.StraightComboDirectionHold = trajectory.DirectionHold;
            settings.StraightComboMouseStepInterval = trajectory.StepInterval;
            settings.StraightComboMaximumMouseStep = trajectory.MaximumStep;
            settings.StraightComboMaximumYawDegreesPerSecond =
                trajectory.MaximumYawDegreesPerSecond;
            settings.UseVisualLandingEstimate = VisualLandingEstimateEnabled;
            settings.UseSideObstacleAvoidance = SideObstacleAvoidanceEnabled;
            settings.UseLowHeadroomAvoidance = LowHeadroomAvoidanceEnabled;
        }

        selected.Refresh();
        SaveProfileSettings();
    }

    /// <summary>
    /// ComboBox.SelectedItem của WPF có thể về null trong một nhịp khi ItemsSource/focus đổi.
    /// Khôi phục từ profile bền vững để binding tạm thời không thể làm hỏng bước arm listener.
    /// </summary>
    private void RepairProfileEditorSelections()
    {
        if (_repairingProfileEditorSelections)
        {
            return;
        }

        var settings = SelectedComboProfile?.Settings;
        if (SelectedProfileName is not null &&
            SelectedActivationKey is not null &&
            SelectedCadence is not null &&
            SelectedStraightComboProfile is not null &&
            SelectedStraightComboControl is not null)
        {
            return;
        }

        _repairingProfileEditorSelections = true;
        var wasLoading = _loadingSelectedProfile;
        _loadingSelectedProfile = true;
        try
        {
            SelectedProfileName ??= settings?.Name ?? string.Empty;
            SelectedActivationKey ??= ActivationKeys.FirstOrDefault(option =>
                                          option.Key == settings?.ActivationKey) ??
                                      ActivationKeys[0];
            SelectedCadence ??= settings is null
                ? Cadences[1]
                : Cadences.OrderBy(option =>
                        Math.Abs((option.Interval - settings.JumpInterval).TotalMilliseconds))
                    .First();
            SelectedStraightComboProfile ??= StraightComboProfiles.FirstOrDefault(profile =>
                                                   (int)profile.Kind == (int?)settings?.TrajectoryKind) ??
                                               StraightComboProfiles.Single(static profile =>
                                                   profile.Kind == StraightComboTrajectoryKind.Smooth);
            SelectedStraightComboControl ??= StraightComboControls.FirstOrDefault(option =>
                                                   option.Mode == settings?.StraightComboControlMode) ??
                                               StraightComboControls[0];
        }
        finally
        {
            _loadingSelectedProfile = wasLoading;
            _repairingProfileEditorSelections = false;
        }
    }

    private static BunnyHopComboProfileSettings CreateDefaultProfileSettings(
        BunnyHopActivationKey key) => new()
        {
            Id = Guid.NewGuid(),
            ActivationKey = key,
        };

    private static BunnyHopComboProfileSettings CloneProfileSettings(
        BunnyHopComboProfileSettings source,
        BunnyHopActivationKey key) => source with
        {
            Id = Guid.NewGuid(),
            ActivationKey = key,
        };

    private static BunnyHopComboProfile ToRuntimeProfile(BunnyHopComboProfileItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var settings = item.Settings;
        var name = settings.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidOperationException("Có profile chưa có tên hợp lệ.");
        }

        return new BunnyHopComboProfile
        {
            Id = settings.Id,
            Name = name,
            ActivationKey = settings.ActivationKey ??
                throw new InvalidOperationException($"Profile {settings.Name} chưa có phím kích hoạt."),
            JumpInterval = settings.JumpInterval,
            StrafeDeadZone = settings.StrafeDeadZone,
            StrafeReleaseDelay = settings.StrafeReleaseDelay,
            StraightComboMouseSteeringEnabled = settings.StraightComboMouseSteeringEnabled,
            StraightComboControlMode = settings.StraightComboControlMode,
            StraightComboSensitivity = settings.StraightComboSensitivity,
            StraightComboDirectionHold = settings.StraightComboDirectionHold,
            StraightComboMouseStepInterval = settings.StraightComboMouseStepInterval,
            StraightComboMaximumMouseStep = settings.StraightComboMaximumMouseStep,
            StraightComboMaximumYawDegreesPerSecond = settings.StraightComboMaximumYawDegreesPerSecond,
            StraightComboResumeDelay = settings.StraightComboResumeDelay,
            UseVisualLandingEstimate = settings.UseVisualLandingEstimate,
            UseSideObstacleAvoidance = settings.UseVisualLandingEstimate &&
                                       settings.UseSideObstacleAvoidance,
            UseLowHeadroomAvoidance = settings.UseVisualLandingEstimate &&
                                      settings.UseLowHeadroomAvoidance,
            MinimumVisualConfidence = settings.MinimumVisualConfidence,
            MaximumVisualAge = settings.MaximumVisualAge,
            MaximumAdaptiveAdvance = settings.MaximumAdaptiveAdvance,
            VisualAdjustmentCooldown = settings.VisualAdjustmentCooldown,
        };
    }

    private string CreateUniqueProfileName()
    {
        for (var index = 1; ; index++)
        {
            var candidate = $"Profile {index}";
            if (ComboProfiles.All(item =>
                    !string.Equals(item.Name, candidate, StringComparison.OrdinalIgnoreCase)))
            {
                return candidate;
            }
        }
    }

    private void SaveProfileSettings()
    {
        if (_settings is null || _settingsStore is null)
        {
            return;
        }

        _settings.SelectedBunnyHopComboProfileId = SelectedComboProfile?.Id;
        _settings.BunnyHopOverlayEnabled = BunnyHopOverlayEnabled;
        _settingsStore.Save(_settings);
        HasUnsavedProfileChanges = true;
        foreach (var item in ComboProfiles)
        {
            item.Refresh();
        }
    }

    private void NotifyProfileCollectionChanged()
    {
        ConfiguredProfileCount = ComboProfiles.Count;
        OnPropertyChanged(nameof(HasSelectedProfile));
        OnPropertyChanged(nameof(CanAddProfile));
        OnPropertyChanged(nameof(CanDeleteProfile));
        OnPropertyChanged(nameof(AvailableActivationKeyOptions));
        OnPropertyChanged(nameof(CanSaveProfile));
        StartCommand.NotifyCanExecuteChanged();
        AddProfileCommand.NotifyCanExecuteChanged();
        DeleteProfileCommand.NotifyCanExecuteChanged();
        SaveProfileCommand.NotifyCanExecuteChanged();
    }

    partial void OnAutoStrafeEnabledChanged(bool value)
    {
        if (_profileEngine is not null)
        {
            if (value)
            {
                AutoStrafeEnabled = false;
            }

            return;
        }

        if (value && AutoStraightComboEnabled)
        {
            AutoStraightComboEnabled = false;
        }
    }

    partial void OnAutoStraightComboEnabledChanged(bool value)
    {
        if (_profileEngine is not null && !_loadingSelectedProfile)
        {
            AutoStraightComboEnabled = SelectedComboProfile is not null;
            return;
        }

        if (value && AutoStrafeEnabled)
        {
            AutoStrafeEnabled = false;
        }

        PublishOverlay();
    }

    partial void OnSelectedCadenceChanged(BunnyHopCadenceOption value)
    {
        if (value is null)
        {
            RepairProfileEditorSelections();
            return;
        }

        if (_loadingSelectedProfile)
        {
            return;
        }

        PersistSelectedProfile();
    }

    partial void OnSelectedActivationKeyChanged(BunnyHopActivationOption value)
    {
        if (value is null)
        {
            RepairProfileEditorSelections();
            return;
        }

        if (_loadingSelectedProfile)
        {
            return;
        }

        if (_profileEngine is not null && SelectedComboProfile is { } selected)
        {
            var duplicate = ComboProfiles.FirstOrDefault(item =>
                item.Id != selected.Id && item.Settings.ActivationKey == value.Key);
            if (duplicate is not null)
            {
                _loadingSelectedProfile = true;
                try
                {
                    var rollback = ActivationKeys.FirstOrDefault(option =>
                        option.Key == selected.Settings.ActivationKey);
                    if (rollback is not null)
                    {
                        SelectedActivationKey = rollback;
                    }
                }
                finally
                {
                    _loadingSelectedProfile = false;
                }

                SetStatus(false, $"Phím {value.Name} đã thuộc profile {duplicate.Name}.");
                return;
            }
        }

        PersistSelectedProfile();
        NotifyProfileCollectionChanged();
    }

    partial void OnSelectedStraightComboProfileChanged(StraightComboMouseProfile value)
    {
        if (value is null)
        {
            RepairProfileEditorSelections();
            return;
        }

        if (_loadingSelectedProfile)
        {
            return;
        }

        PersistSelectedProfile();
    }

    partial void OnSelectedStraightComboControlChanged(StraightComboControlOption value)
    {
        if (value is null)
        {
            RepairProfileEditorSelections();
            return;
        }

        if (_loadingSelectedProfile)
        {
            return;
        }

        PersistSelectedProfile();
        PublishOverlay();
    }

    partial void OnStraightComboMouseSteeringEnabledChanged(bool value)
    {
        PersistSelectedProfile();
        PublishOverlay();
    }

    partial void OnStraightComboSensitivityConfirmedChanged(bool value)
    {
        PersistSelectedProfile();
        StartCommand.NotifyCanExecuteChanged();
    }

    partial void OnVisualLandingEstimateEnabledChanged(bool value)
    {
        PersistSelectedProfile();
        PublishOverlay();
    }

    partial void OnSideObstacleAvoidanceEnabledChanged(bool value)
    {
        PersistSelectedProfile();
        PublishOverlay();
    }

    partial void OnLowHeadroomAvoidanceEnabledChanged(bool value)
    {
        PersistSelectedProfile();
        PublishOverlay();
    }

    partial void OnStraightComboSensitivityChanging(double value)
    {
        if (!double.IsFinite(value) || value is < 0.5d or > 4d)
        {
            throw new ArgumentOutOfRangeException(
                nameof(StraightComboSensitivity),
                value,
                "Sensitivity CS2 phải nằm trong khoảng 0.5–4.0.");
        }
    }

    partial void OnStraightComboSensitivityChanged(double value)
    {
        if (!_loadingSelectedProfile)
        {
            if (StraightComboSensitivityConfirmed)
            {
                // Handler của confirmation sẽ persist cả sensitivity mới trong cùng một save.
                StraightComboSensitivityConfirmed = false;
            }
            else
            {
                PersistSelectedProfile();
            }
        }
    }

    partial void OnBunnyHopOverlayEnabledChanged(bool value)
    {
        if (_settings is not null && !_loadingSelectedProfile && !_initializingProfileEditor)
        {
            _settings.BunnyHopOverlayEnabled = value;
            SaveProfileSettings();
        }

        PublishOverlay();
    }

    partial void OnIsRunningChanged(bool value) => PublishOverlay();

    /// <summary>Dừng phiên đang chạy khi cửa sổ ứng dụng chuẩn bị đóng.</summary>
    public async Task ShutdownAsync()
    {
        try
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
        finally
        {
            TryHideOverlay();
        }
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        if (!CanStart)
        {
            return;
        }

        BunnyHopOptions? options = null;
        BunnyHopProfileSessionOptions? profileOptions = null;
        CancellationTokenSource? sessionCancellation = null;
        try
        {
            RepairProfileEditorSelections();
            if (_profileEngine is not null)
            {
                PersistSelectedProfile();
                var profiles = ComboProfiles.Select(ToRuntimeProfile).ToArray();
                _runningProfileSnapshot = profiles.ToDictionary(static profile => profile.Id);
                profileOptions = new BunnyHopProfileSessionOptions
                {
                    Profiles = profiles,
                    PollInterval = TimeSpan.FromMilliseconds(2),
                    RequireCs2Foreground = true,
                    ProgressInterval = TimeSpan.FromMilliseconds(250),
                };
            }
            else
            {
                var activationKey = SelectedActivationKey ??
                    throw new InvalidOperationException("Chưa nạp được phím kích hoạt.");
                var cadence = SelectedCadence ??
                    throw new InvalidOperationException("Chưa nạp được nhịp lệnh.");
                var control = SelectedStraightComboControl ??
                    throw new InvalidOperationException("Chưa nạp được cơ chế điều khiển.");
                var trajectory = SelectedStraightComboProfile ??
                    throw new InvalidOperationException("Chưa nạp được quỹ đạo combo.");
                options = new BunnyHopOptions
                {
                    ActivationKey = activationKey.Key,
                    JumpInterval = cadence.Interval,
                    PollInterval = TimeSpan.FromMilliseconds(2),
                    RequireCs2Foreground = true,
                    ProgressInterval = TimeSpan.FromMilliseconds(250),
                    StrafeMode = AutoStraightComboEnabled
                        ? BunnyHopStrafeMode.AutomaticStraightLine
                        : AutoStrafeEnabled
                            ? BunnyHopStrafeMode.FollowPhysicalMouse
                            : BunnyHopStrafeMode.Off,
                    StraightComboMouseSteeringEnabled = AutoStraightComboEnabled && StraightComboMouseSteeringEnabled,
                    StraightComboControlMode = AutoStraightComboEnabled
                        ? control.Mode
                        : StraightComboControlMode.PredictedTrajectory,
                    StrafeDeadZone = 1,
                    StrafeReleaseDelay = TimeSpan.FromMilliseconds(30),
                    StraightComboSensitivity = StraightComboSensitivity,
                    StraightComboDirectionHold = trajectory.DirectionHold,
                    StraightComboMouseStepInterval = trajectory.StepInterval,
                    StraightComboMaximumMouseStep = trajectory.MaximumStep,
                    StraightComboMaximumYawDegreesPerSecond = trajectory.MaximumYawDegreesPerSecond,
                    StraightComboResumeDelay = TimeSpan.FromMilliseconds(16),
                    UseVisualLandingEstimate = VisualLandingEstimateEnabled,
                    UseSideObstacleAvoidance = EffectiveSideObstacleAvoidanceEnabled,
                    UseLowHeadroomAvoidance = EffectiveLowHeadroomAvoidanceEnabled,
                };
                _runningProfileSnapshot = new Dictionary<Guid, BunnyHopComboProfile>();
            }

            var sessionGeneration = Interlocked.Increment(ref _sessionGeneration);
            _lastAppliedProfileSwitchSequence = 0;
            // Progress<T> được tạo trên UI thread cho từng phiên. Generation fence ngăn
            // callback còn xếp hàng từ phiên cũ ghi đè trạng thái của phiên mới.
            var sessionProgress = new Progress<BunnyHopUpdate>(update =>
                Apply(update, sessionGeneration));
            sessionCancellation = new CancellationTokenSource();
            _cancellation = sessionCancellation;
            JumpCount = 0;
            ActiveComboProfileId = null;
            ActiveComboProfileName = string.Empty;
            ActiveComboProfileActivationKey = null;
            ConfiguredProfileCount = profileOptions?.Profiles.Count ?? 0;
            ProfileSwitchSequence = 0;
            IsActivationKeyDown = false;
            IsCs2Foreground = false;
            IsForwardKeyDown = false;
            MovementKeys = MovementKeys.None;
            StraightComboPhase = StraightComboPhase.Inactive;
            SyntheticMouseOffsetX = 0;
            StraightComboCycleCount = 0;
            RequiresStraightComboRearm = false;
            IsMemoryFeedbackActive = false;
            MemoryFeedbackState = MemoryFeedbackState.Disabled;
            MemoryFilterStatus = string.Empty;
            MemoryControllerStatus = string.Empty;
            IsMemoryTelemetryValid = false;
            IsMemoryTelemetryMonitorActive = profileOptions is not null;
            MemoryHorizontalSpeed = 0d;
            MemoryVelocityX = 0d;
            MemoryVelocityY = 0d;
            MemoryVerticalVelocity = 0d;
            MemoryViewYawDegrees = 0d;
            MemoryVelocityHeadingDegrees = 0d;
            MemoryHeadingErrorDegrees = 0d;
            MemoryTelemetryConfidence = 0d;
            MemoryTickConfidence = 0d;
            MemoryRouteErrorDegrees = 0d;
            MemoryViewRouteErrorDegrees = 0d;
            MemoryMouseDeltaX = 0;
            IsMemoryTickSynchronized = false;
            HasMemoryEnvironmentTelemetry = false;
            HasMemoryTerrainTelemetry = false;
            HasMemoryStaminaTelemetry = false;
            MemoryStamina = null;
            MemoryGroundSlopeDegrees = null;
            MemorySurfaceFriction = null;
            MemoryCommandTick = null;
            IsMapGeometrySupported = false;
            IsMapGeometryValid = false;
            MapGeometryDiagnosticCode = string.Empty;
            CurrentMapName = string.Empty;
            LeftObstacleClearance = 0d;
            RightObstacleClearance = 0d;
            ForwardObstacleClearance = 0d;
            OverheadObstacleClearance = 0d;
            SideObstacleAvoidanceState = EffectiveSideObstacleAvoidanceEnabled
                ? SideObstacleAvoidanceState.WaitingForGeometry
                : SideObstacleAvoidanceState.Disabled;
            LowHeadroomAvoidanceState = EffectiveLowHeadroomAvoidanceEnabled
                ? LowHeadroomAvoidanceState.WaitingForGeometry
                : LowHeadroomAvoidanceState.Disabled;
            VisualLandingState = VisualLandingState.Unknown;
            VisualConfidence = 0;
            IsVisualLandingSupported = true;
            IsVisualLandingSignalValid = false;
            AdaptiveJumpCount = 0;
            Phase = BunnyHopPhase.Ready;
            IsRunning = true;
            SetStatus(true, profileOptions is not null
                ? $"Đã bật bộ lắng nghe {profileOptions.Profiles.Count:N0} profile; chưa phát input cho tới khi bạn giữ phím profile."
                : $"Đã bật. Giữ {EffectiveSelectedActivationKey.Name} để chạy cấu hình Bunny Hop đã chọn.");

            var session = profileOptions is not null
                ? _profileEngine!.RunAsync(profileOptions, sessionProgress, sessionCancellation.Token)
                : _engine.RunAsync(options!, sessionProgress, sessionCancellation.Token);
            _session = session;
            var outcome = await session.ConfigureAwait(true);

            if (outcome == BunnyHopOutcome.Failed)
            {
                Phase = BunnyHopPhase.Failed;
                var message = LastOperationSucceeded
                    ? "Không thể khởi tạo hoặc mô phỏng Space/A/D/chuột. Hãy thử chạy lại tool."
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
            SetStatus(false, _profileEngine is not null
                ? $"Không thể bật bộ profile: {ex.Message}"
                : $"Lỗi không mong muốn: {ex.Message}");
        }
        finally
        {
            IsRunning = false;
            _session = null;
            if (ReferenceEquals(_cancellation, sessionCancellation))
            {
                _cancellation = null;
            }

            sessionCancellation?.Dispose();
        }
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Stop()
    {
        _cancellation?.Cancel();
        SetStatus(true, "Đang dừng an toàn…");
    }

    private void Apply(BunnyHopUpdate update, long sessionGeneration)
    {
        if (sessionGeneration != Volatile.Read(ref _sessionGeneration))
        {
            return;
        }

        if (_profileEngine is not null)
        {
            if (update.ProfileSwitchSequence < _lastAppliedProfileSwitchSequence)
            {
                return;
            }

            _lastAppliedProfileSwitchSequence = update.ProfileSwitchSequence;
        }

        Phase = update.Phase;
        ActiveComboProfileId = update.ActiveProfileId;
        ActiveComboProfileName = update.ActiveProfileName ?? string.Empty;
        ActiveComboProfileActivationKey = update.ActiveProfileActivationKey;
        ConfiguredProfileCount = update.ConfiguredProfileCount;
        ProfileSwitchSequence = update.ProfileSwitchSequence;
        JumpCount = update.JumpCount;
        IsActivationKeyDown = update.IsActivationKeyDown;
        IsCs2Foreground = update.IsCs2Foreground;
        IsForwardKeyDown = update.IsForwardKeyDown;
        MovementKeys = update.MovementKeys;
        StraightComboPhase = update.StraightComboPhase;
        SyntheticMouseOffsetX = update.SyntheticMouseOffsetX;
        StraightComboCycleCount = update.StraightComboCycleCount;
        RequiresStraightComboRearm = update.RequiresStraightComboRearm;
        IsMemoryFeedbackActive = update.IsMemoryFeedbackActive;
        MemoryFeedbackState = update.MemoryFeedbackState;
        MemoryFilterStatus = update.MemoryFilterStatus ?? string.Empty;
        MemoryControllerStatus = update.MemoryControllerStatus ?? string.Empty;
        IsMemoryTelemetryValid = update.IsMemoryTelemetryValid;
        IsMemoryTelemetryMonitorActive = update.IsMemoryTelemetryMonitorActive;
        MemoryHorizontalSpeed = update.MemoryHorizontalSpeed;
        MemoryVelocityX = update.MemoryVelocityX;
        MemoryVelocityY = update.MemoryVelocityY;
        MemoryVerticalVelocity = update.MemoryVerticalVelocity;
        MemoryViewYawDegrees = update.MemoryViewYawDegrees;
        MemoryVelocityHeadingDegrees = update.MemoryVelocityHeadingDegrees;
        MemoryHeadingErrorDegrees = update.MemoryHeadingErrorDegrees;
        MemoryTelemetryConfidence = update.MemoryTelemetryConfidence;
        MemoryTickConfidence = update.MemoryTickConfidence;
        MemoryRouteErrorDegrees = update.MemoryRouteErrorDegrees;
        MemoryViewRouteErrorDegrees = update.MemoryViewRouteErrorDegrees;
        MemoryMouseDeltaX = update.MemoryMouseDeltaX;
        IsMemoryTickSynchronized = update.IsMemoryTickSynchronized;
        HasMemoryEnvironmentTelemetry = update.HasMemoryEnvironmentTelemetry;
        HasMemoryTerrainTelemetry = update.HasMemoryTerrainTelemetry;
        HasMemoryStaminaTelemetry = update.HasMemoryStaminaTelemetry;
        MemoryStamina = update.MemoryStamina;
        MemoryGroundSlopeDegrees = update.MemoryGroundSlopeDegrees;
        MemorySurfaceFriction = update.MemorySurfaceFriction;
        MemoryCommandTick = update.MemoryCommandTick;
        IsMapGeometrySupported = update.IsMapGeometrySupported;
        IsMapGeometryValid = update.IsMapGeometryValid;
        MapGeometryDiagnosticCode = update.MapGeometryDiagnosticCode ?? string.Empty;
        CurrentMapName = update.CurrentMapName ?? string.Empty;
        LeftObstacleClearance = update.LeftObstacleClearance;
        RightObstacleClearance = update.RightObstacleClearance;
        ForwardObstacleClearance = update.ForwardObstacleClearance;
        OverheadObstacleClearance = update.OverheadObstacleClearance;
        SideObstacleAvoidanceState = update.SideObstacleAvoidanceState;
        LowHeadroomAvoidanceState = update.LowHeadroomAvoidanceState;
        VisualLandingState = update.VisualLandingState;
        VisualConfidence = update.VisualConfidence;
        IsVisualLandingSupported = update.IsVisualLandingSupported;
        IsVisualLandingSignalValid = update.IsVisualLandingSignalValid;
        AdaptiveJumpCount = update.AdaptiveJumpCount;

        if (!string.IsNullOrWhiteSpace(update.Message))
        {
            SetStatus(update.Phase != BunnyHopPhase.Failed, update.Message);
        }

        PublishOverlay();
    }

    internal BunnyHopOverlayUpdate BuildOverlayUpdate()
    {
        BunnyHopComboProfile? activeProfile = null;
        if (ActiveComboProfileId is { } activeId)
        {
            _ = _runningProfileSnapshot.TryGetValue(activeId, out activeProfile);
        }

        var usesProfiles = _profileEngine is not null;
        var hasActiveProfile = usesProfiles && activeProfile is not null;
        var activationKeyName = hasActiveProfile
            ? BunnyHopComboProfileItem.GetActivationKeyName(activeProfile!.ActivationKey)
            : EffectiveSelectedActivationKey.Name;
        var trajectoryName = hasActiveProfile
            ? StraightComboProfiles.OrderBy(profile =>
                    Math.Abs((profile.DirectionHold - activeProfile!.StraightComboDirectionHold).TotalMilliseconds))
                .First().Name
            : EffectiveSelectedStraightComboProfile.Name;
        var autoComboEnabled = usesProfiles ? hasActiveProfile : AutoStraightComboEnabled;
        var landingEnabled = usesProfiles
            ? hasActiveProfile && activeProfile!.UseVisualLandingEstimate
            : VisualLandingEstimateEnabled;

        return new BunnyHopOverlayUpdate
        {
            IsEnabled = BunnyHopOverlayEnabled,
            IsRunning = IsRunning,
            IsCs2Foreground = IsCs2Foreground,
            ActiveProfileId = hasActiveProfile ? activeProfile!.Id : null,
            ActiveProfileName = hasActiveProfile ? activeProfile!.Name : string.Empty,
            ActiveActivationKeyName = hasActiveProfile ? activationKeyName : string.Empty,
            ConfiguredProfileCount = usesProfiles
                ? Math.Max(ConfiguredProfileCount, _runningProfileSnapshot.Count)
                : 0,
            ProfileSwitchSequence = ProfileSwitchSequence,
            ActivationKeyName = activationKeyName,
            CadenceMilliseconds = hasActiveProfile
                ? activeProfile!.JumpInterval.TotalMilliseconds
                : EffectiveSelectedCadence.Interval.TotalMilliseconds,
            JumpCount = JumpCount,
            ActivityText = usesProfiles
                ? hasActiveProfile
                    ? "PROFILE ĐANG ACTIVE"
                    : "CHỜ PHÍM PROFILE"
                : AutoStraightComboEnabled
                    ? StraightComboStatus
                    : AutoStrafeEnabled
                        ? AutoStrafeStatus
                        : PhaseDetail,
            AutoStrafeEnabled = !usesProfiles && AutoStrafeEnabled,
            AutoComboEnabled = autoComboEnabled,
            AutoComboControlMode = hasActiveProfile
                ? activeProfile!.StraightComboControlMode
                : EffectiveSelectedStraightComboControl.Mode,
            AutoComboProfileName = trajectoryName,
            AutoComboSensitivity = hasActiveProfile
                ? activeProfile!.StraightComboSensitivity
                : StraightComboSensitivity,
            PhysicalSteeringEnabled = hasActiveProfile
                ? activeProfile!.StraightComboMouseSteeringEnabled
                : !usesProfiles && AutoStraightComboEnabled && StraightComboMouseSteeringEnabled,
            LandingObservationEnabled = landingEnabled,
            SideObstacleAvoidanceEnabled = hasActiveProfile
                ? activeProfile!.UseSideObstacleAvoidance
                : !usesProfiles && EffectiveSideObstacleAvoidanceEnabled,
            LowHeadroomAvoidanceEnabled = hasActiveProfile
                ? activeProfile!.UseLowHeadroomAvoidance
                : !usesProfiles && EffectiveLowHeadroomAvoidanceEnabled,
            IsMapGeometrySupported = IsMapGeometrySupported,
            IsMapGeometryValid = IsMapGeometryValid,
            MapGeometryDiagnosticCode = MapGeometryDiagnosticCode,
            CurrentMapName = CurrentMapName,
            LeftObstacleClearance = LeftObstacleClearance,
            RightObstacleClearance = RightObstacleClearance,
            ForwardObstacleClearance = ForwardObstacleClearance,
            OverheadObstacleClearance = OverheadObstacleClearance,
            SideObstacleAvoidanceState = SideObstacleAvoidanceState,
            LowHeadroomAvoidanceState = LowHeadroomAvoidanceState,
            IsVisualLandingSupported = IsVisualLandingSupported,
            IsVisualLandingSignalValid = IsVisualLandingSignalValid,
            VisualLandingState = VisualLandingState,
            VisualLandingConfidence = VisualConfidence,
            AdaptiveJumpCount = AdaptiveJumpCount,
            IsMemoryTelemetryMonitorActive = usesProfiles && IsRunning,
            IsMemoryTelemetryValid = IsMemoryTelemetryValid,
            IsMemoryFeedbackActive = IsMemoryFeedbackActive,
            MemoryFeedbackState = MemoryFeedbackState,
            MemoryFilterStatus = MemoryFilterStatus,
            MemoryControllerStatus = MemoryControllerStatus,
            MemoryHorizontalSpeed = MemoryHorizontalSpeed,
            MemoryVelocityX = MemoryVelocityX,
            MemoryVelocityY = MemoryVelocityY,
            MemoryVerticalVelocity = MemoryVerticalVelocity,
            MemoryViewYawDegrees = MemoryViewYawDegrees,
            MemoryVelocityHeadingDegrees = MemoryVelocityHeadingDegrees,
            MemoryHeadingErrorDegrees = MemoryHeadingErrorDegrees,
            MemoryTelemetryConfidence = MemoryTelemetryConfidence,
            MemoryTickConfidence = MemoryTickConfidence,
            MemoryRouteErrorDegrees = MemoryRouteErrorDegrees,
            MemoryViewRouteErrorDegrees = MemoryViewRouteErrorDegrees,
            MemoryMouseDeltaX = MemoryMouseDeltaX,
            IsMemoryTickSynchronized = IsMemoryTickSynchronized,
            HasMemoryEnvironmentTelemetry = HasMemoryEnvironmentTelemetry,
            HasMemoryTerrainTelemetry = HasMemoryTerrainTelemetry,
            HasMemoryStaminaTelemetry = HasMemoryStaminaTelemetry,
            MemoryStamina = MemoryStamina,
            MemoryGroundSlopeDegrees = MemoryGroundSlopeDegrees,
            MemorySurfaceFriction = MemorySurfaceFriction,
            MemoryCommandTick = MemoryCommandTick,
            StatusTimestamp = Stopwatch.GetTimestamp(),
        };
    }

    private void PublishOverlay()
    {
        try
        {
            _overlayService.Publish(BuildOverlayUpdate());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Overlay chỉ là UI phụ; lỗi render/dispatcher không được làm gián đoạn input.
        }
    }

    private void TryHideOverlay()
    {
        try
        {
            _overlayService.Hide();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // App đang dọn dẹp; overlay lỗi không được chặn việc nhả input/thoát.
        }
    }

    private void SetStatus(bool succeeded, string message)
    {
        LastOperationSucceeded = succeeded;
        StatusMessage = message;
    }
}
