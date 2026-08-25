using System.Diagnostics;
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
    private readonly IBunnyHopOverlayService _overlayService;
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
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(PhaseText), nameof(PhaseDetail), nameof(CanConfigureStraightComboMouseSteering), nameof(CanConfigureStraightComboControl), nameof(CanConfigureTerrainAvoidance), nameof(SideObstacleAvoidanceStatus), nameof(LowHeadroomAvoidanceStatus))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand))]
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
    [NotifyPropertyChangedFor(nameof(StraightComboStatus))]
    private double _memoryHorizontalSpeed;

    [ObservableProperty]
    private double _memoryVerticalVelocity;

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

        // DI khởi tạo ViewModel trên UI thread, nên Progress<T> sẽ marshal cập nhật
        // từ vòng lặp nền về đúng dispatcher trước khi thay đổi property bind lên WPF.
        _progress = new Progress<BunnyHopUpdate>(Apply);
    }

    public IReadOnlyList<BunnyHopCadenceOption> CadenceOptions => Cadences;

    public IReadOnlyList<BunnyHopActivationOption> ActivationKeyOptions => ActivationKeys;

    public IReadOnlyList<StraightComboMouseProfile> StraightComboProfileOptions => StraightComboProfiles;

    public IReadOnlyList<StraightComboControlOption> StraightComboControlOptions => StraightComboControls;

    public string StraightComboCalibrationStatus =>
        $"sens {StraightComboSensitivity:0.00} · m_yaw 0.022 · yaw ≤ {SelectedStraightComboProfile.MaximumYawDegreesPerSecond:0}°/s · mô hình 64 Hz · " +
        (StraightComboSensitivityConfirmed ? "ĐÃ XÁC NHẬN" : "CHƯA XÁC NHẬN");

    public bool IsIdle => !IsRunning;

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
            var status = !AutoStraightComboEnabled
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
                                        StraightComboPhase.LeftArc when SelectedStraightComboControl.Mode ==
                                            StraightComboControlMode.MemoryFeedback =>
                                            $"ADAPTIVE A · ROUTE {MemoryRouteErrorDegrees:+0.0;-0.0;0.0}° · " +
                                            $"VIEW {MemoryViewRouteErrorDegrees:+0.0;-0.0;0.0}° · " +
                                            $"DX {MemoryMouseDeltaX:+0;-0;0}",
                                        StraightComboPhase.RightArc when SelectedStraightComboControl.Mode ==
                                            StraightComboControlMode.MemoryFeedback =>
                                            $"ADAPTIVE D · ROUTE {MemoryRouteErrorDegrees:+0.0;-0.0;0.0}° · " +
                                            $"VIEW {MemoryViewRouteErrorDegrees:+0.0;-0.0;0.0}° · " +
                                            $"DX {MemoryMouseDeltaX:+0;-0;0}",
                                        StraightComboPhase.LeftArc => $"VÒNG TRÁI · A + CHUỘT ← · X {SyntheticMouseOffsetX:+0;-0;0}",
                                        StraightComboPhase.RightArc => $"VÒNG PHẢI · D + CHUỘT → · X {SyntheticMouseOffsetX:+0;-0;0}",
                                        StraightComboPhase.Arming => "ĐANG CĂN TÂM QUỸ ĐẠO",
                                        _ => $"SẴN SÀNG · {StraightComboCycleCount:N0} CẶP QUÉT",
                                    };

            if (SelectedStraightComboControl.Mode != StraightComboControlMode.MemoryFeedback ||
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
        BunnyHopPhase.Ready when !IsActivationKeyDown => $"Giữ {SelectedActivationKey.Name} để bắt đầu nhảy.",
        BunnyHopPhase.Paused when !IsCs2Foreground =>
            "Đưa cửa sổ CS2 lên foreground; mọi input mô phỏng vẫn đang dừng.",
        BunnyHopPhase.Paused when RequiresStraightComboRearm =>
            $"Đã khóa auto-mouse sau khi mất focus; nhả rồi giữ lại {SelectedActivationKey.Name} để chạy tiếp.",
        BunnyHopPhase.Paused => "Phiên đang tạm dừng an toàn.",
        BunnyHopPhase.Failed => "Không thể khởi tạo hoặc mô phỏng Space/A/D/chuột.",
        BunnyHopPhase.Stopped => "Bạn có thể thay đổi cấu hình và bắt đầu phiên mới.",
        _ => $"Mở CS2, bấm Bắt đầu rồi giữ {SelectedActivationKey.Name} khi cần nhảy.",
    };

    private string ActivePhaseDetail()
    {
        var usesAnyMemory = VisualLandingEstimateEnabled ||
                            (AutoStraightComboEnabled &&
                             SelectedStraightComboControl.Mode == StraightComboControlMode.MemoryFeedback);
        var extras = (AutoStraightComboEnabled, StraightComboMouseSteeringEnabled, AutoStrafeEnabled, usesAnyMemory) switch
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
        return $"Đang giữ {SelectedActivationKey.Name} · nhịp {SelectedCadence.Interval.TotalMilliseconds:0} ms{extras}";
    }

    private bool CanStart => !IsRunning &&
                             (!AutoStraightComboEnabled || StraightComboSensitivityConfirmed);

    partial void OnAutoStrafeEnabledChanged(bool value)
    {
        if (value && AutoStraightComboEnabled)
        {
            AutoStraightComboEnabled = false;
        }
    }

    partial void OnAutoStraightComboEnabledChanged(bool value)
    {
        if (value && AutoStrafeEnabled)
        {
            AutoStrafeEnabled = false;
        }

        PublishOverlay();
    }

    partial void OnVisualLandingEstimateEnabledChanged(bool value) => PublishOverlay();

    partial void OnSideObstacleAvoidanceEnabledChanged(bool value) => PublishOverlay();

    partial void OnLowHeadroomAvoidanceEnabledChanged(bool value) => PublishOverlay();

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
        StraightComboSensitivityConfirmed = false;
    }

    partial void OnBunnyHopOverlayEnabledChanged(bool value) => PublishOverlay();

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

        var options = new BunnyHopOptions
        {
            ActivationKey = SelectedActivationKey.Key,
            JumpInterval = SelectedCadence.Interval,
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
                ? SelectedStraightComboControl.Mode
                : StraightComboControlMode.PredictedTrajectory,
            StrafeDeadZone = 1,
            StrafeReleaseDelay = TimeSpan.FromMilliseconds(30),
            StraightComboSensitivity = StraightComboSensitivity,
            StraightComboDirectionHold = SelectedStraightComboProfile.DirectionHold,
            StraightComboMouseStepInterval = SelectedStraightComboProfile.StepInterval,
            StraightComboMaximumMouseStep = SelectedStraightComboProfile.MaximumStep,
            StraightComboMaximumYawDegreesPerSecond = SelectedStraightComboProfile.MaximumYawDegreesPerSecond,
            StraightComboResumeDelay = TimeSpan.FromMilliseconds(16),
            UseVisualLandingEstimate = VisualLandingEstimateEnabled,
            UseSideObstacleAvoidance = EffectiveSideObstacleAvoidanceEnabled,
            UseLowHeadroomAvoidance = EffectiveLowHeadroomAvoidanceEnabled,
        };

        _cancellation = new CancellationTokenSource();
        JumpCount = 0;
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
        MemoryHorizontalSpeed = 0d;
        MemoryVerticalVelocity = 0d;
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
        SetStatus(true, $"Đã bật. Giữ {SelectedActivationKey.Name} để chạy cấu hình Bunny Hop đã chọn.");

        try
        {
            var session = _engine.RunAsync(options, _progress, _cancellation.Token);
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
        StraightComboPhase = update.StraightComboPhase;
        SyntheticMouseOffsetX = update.SyntheticMouseOffsetX;
        StraightComboCycleCount = update.StraightComboCycleCount;
        RequiresStraightComboRearm = update.RequiresStraightComboRearm;
        IsMemoryFeedbackActive = update.IsMemoryFeedbackActive;
        MemoryFeedbackState = update.MemoryFeedbackState;
        MemoryFilterStatus = update.MemoryFilterStatus;
        MemoryControllerStatus = update.MemoryControllerStatus;
        IsMemoryTelemetryValid = update.IsMemoryTelemetryValid;
        MemoryHorizontalSpeed = update.MemoryHorizontalSpeed;
        MemoryVerticalVelocity = update.MemoryVerticalVelocity;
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
        MapGeometryDiagnosticCode = update.MapGeometryDiagnosticCode;
        CurrentMapName = update.CurrentMapName;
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

    internal BunnyHopOverlayUpdate BuildOverlayUpdate() => new()
    {
        IsEnabled = BunnyHopOverlayEnabled,
        IsRunning = IsRunning,
        IsCs2Foreground = IsCs2Foreground,
        ActivationKeyName = SelectedActivationKey.Name,
        CadenceMilliseconds = SelectedCadence.Interval.TotalMilliseconds,
        JumpCount = JumpCount,
        ActivityText = AutoStraightComboEnabled
            ? StraightComboStatus
            : AutoStrafeEnabled
                ? AutoStrafeStatus
                : PhaseDetail,
        AutoStrafeEnabled = AutoStrafeEnabled,
        AutoComboEnabled = AutoStraightComboEnabled,
        AutoComboControlMode = SelectedStraightComboControl.Mode,
        AutoComboProfileName = SelectedStraightComboProfile.Name,
        AutoComboSensitivity = StraightComboSensitivity,
        PhysicalSteeringEnabled = AutoStraightComboEnabled && StraightComboMouseSteeringEnabled,
        LandingObservationEnabled = VisualLandingEstimateEnabled,
        SideObstacleAvoidanceEnabled = EffectiveSideObstacleAvoidanceEnabled,
        LowHeadroomAvoidanceEnabled = EffectiveLowHeadroomAvoidanceEnabled,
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
        IsMemoryTelemetryValid = IsMemoryTelemetryValid,
        IsMemoryFeedbackActive = IsMemoryFeedbackActive,
        MemoryFeedbackState = MemoryFeedbackState,
        MemoryFilterStatus = MemoryFilterStatus,
        MemoryControllerStatus = MemoryControllerStatus,
        MemoryHorizontalSpeed = MemoryHorizontalSpeed,
        MemoryVerticalVelocity = MemoryVerticalVelocity,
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
