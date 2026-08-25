using System.Diagnostics;
using CS2Utility.Core.Models;

namespace CS2Utility.Services;

/// <summary>
/// Snapshot bất biến mà shell/ViewModel gửi sang overlay. Timestamp dùng miền đơn điệu
/// Stopwatch để overlay có thể báo trạng thái UI đã cũ ngay cả khi engine bị kẹt.
/// </summary>
public sealed record BunnyHopOverlayUpdate
{
    public bool IsEnabled { get; init; }

    public bool IsRunning { get; init; }

    public bool IsCs2Foreground { get; init; }

    /// <summary>Profile thực sự đang sở hữu phiên combo, không phải profile đang mở trong editor.</summary>
    public Guid? ActiveProfileId { get; init; }

    public string ActiveProfileName { get; init; } = string.Empty;

    public string ActiveActivationKeyName { get; init; } = string.Empty;

    public int ConfiguredProfileCount { get; init; }

    /// <summary>Bộ đếm đơn điệu tăng sau mỗi lần một profile mới giành quyền chạy.</summary>
    public long ProfileSwitchSequence { get; init; }

    public string ActivationKeyName { get; init; } = string.Empty;

    public double CadenceMilliseconds { get; init; }

    public long JumpCount { get; init; }

    public string ActivityText { get; init; } = string.Empty;

    public bool AutoStrafeEnabled { get; init; }

    public bool AutoComboEnabled { get; init; }

    public StraightComboControlMode AutoComboControlMode { get; init; } =
        StraightComboControlMode.PredictedTrajectory;

    public string AutoComboProfileName { get; init; } = string.Empty;

    public double AutoComboSensitivity { get; init; } = 1d;

    public bool PhysicalSteeringEnabled { get; init; }

    public bool LandingObservationEnabled { get; init; }

    public bool SideObstacleAvoidanceEnabled { get; init; }

    public bool LowHeadroomAvoidanceEnabled { get; init; }

    public bool IsMapGeometrySupported { get; init; }

    public bool IsMapGeometryValid { get; init; }

    public string MapGeometryDiagnosticCode { get; init; } = string.Empty;

    public string CurrentMapName { get; init; } = string.Empty;

    public double LeftObstacleClearance { get; init; }

    public double RightObstacleClearance { get; init; }

    public double ForwardObstacleClearance { get; init; }

    public double OverheadObstacleClearance { get; init; }

    public SideObstacleAvoidanceState SideObstacleAvoidanceState { get; init; }

    public LowHeadroomAvoidanceState LowHeadroomAvoidanceState { get; init; }

    public bool IsVisualLandingSupported { get; init; } = true;

    public bool IsVisualLandingSignalValid { get; init; }

    public VisualLandingState VisualLandingState { get; init; }

    public double VisualLandingConfidence { get; init; }

    public long AdaptiveJumpCount { get; init; }

    public bool IsMemoryTelemetryValid { get; init; }

    /// <summary>Reader vẫn chạy khi listener được arm dù chưa có profile active.</summary>
    public bool IsMemoryTelemetryMonitorActive { get; init; }

    public bool IsMemoryFeedbackActive { get; init; }

    public MemoryFeedbackState MemoryFeedbackState { get; init; }

    public string MemoryFilterStatus { get; init; } = string.Empty;

    public string MemoryControllerStatus { get; init; } = string.Empty;

    public double MemoryHorizontalSpeed { get; init; }

    public double MemoryVelocityX { get; init; }

    public double MemoryVelocityY { get; init; }

    public double MemoryVerticalVelocity { get; init; }

    public double MemoryViewYawDegrees { get; init; }

    public double MemoryVelocityHeadingDegrees { get; init; }

    public double MemoryHeadingErrorDegrees { get; init; }

    public double MemoryTelemetryConfidence { get; init; }

    public double MemoryTickConfidence { get; init; }

    public double MemoryRouteErrorDegrees { get; init; }

    public double MemoryViewRouteErrorDegrees { get; init; }

    public int MemoryMouseDeltaX { get; init; }

    public bool IsMemoryTickSynchronized { get; init; }

    public bool HasMemoryEnvironmentTelemetry { get; init; }

    public bool HasMemoryTerrainTelemetry { get; init; }

    public bool HasMemoryStaminaTelemetry { get; init; }

    public double? MemoryStamina { get; init; }

    public double? MemoryGroundSlopeDegrees { get; init; }

    public double? MemorySurfaceFriction { get; init; }

    public int? MemoryCommandTick { get; init; }

    public long StatusTimestamp { get; init; } = Stopwatch.GetTimestamp();
}

/// <summary>Model trình bày thuần, tách khỏi Window để test được mapping và freshness.</summary>
internal sealed record BunnyHopOverlayPresentation(
    string Heading,
    string CounterText,
    string ActivityText,
    IReadOnlyList<string> ConfigurationLines,
    bool ShowAutoComboHealth,
    bool UsesMemoryFeedback,
    bool IsMemoryHealthy,
    string MemoryHealthText,
    string MemoryPipelineText,
    string MemoryConfidenceTickText,
    bool ShowMemoryEnvironment,
    string MemoryEnvironmentText)
{
    private static readonly TimeSpan MaximumStatusAge = TimeSpan.FromMilliseconds(750);

    internal static BunnyHopOverlayPresentation Create(
        BunnyHopOverlayUpdate update,
        long nowTimestamp)
    {
        ArgumentNullException.ThrowIfNull(update);

        var age = GetStatusAge(update.StatusTimestamp, nowTimestamp);
        var statusIsFresh = age <= MaximumStatusAge;

        var configurations = new List<string>();
        var hasActiveProfile = update.ActiveProfileId.HasValue;
        var configuredProfileCount = Math.Max(0, update.ConfiguredProfileCount);
        var isProfileListener = hasActiveProfile ||
                                configuredProfileCount > 0 ||
                                update.IsMemoryTelemetryMonitorActive;
        if (isProfileListener && hasActiveProfile)
        {
            configurations.Add(
                $"PROFILE ACTIVE · {NormalizeProfileName(update.ActiveProfileName)}");
        }
        else if (isProfileListener)
        {
            configurations.Add("CHƯA CÓ PROFILE ACTIVE");
        }
        else
        {
            // Bridge cho consumer cũ chưa biết profile.
            configurations.Add($"Space · {update.CadenceMilliseconds:0} ms · giữ {update.ActivationKeyName}");
        }

        if (!isProfileListener && update.AutoComboEnabled)
        {
            var control = update.AutoComboControlMode == StraightComboControlMode.MemoryFeedback
                ? "Adaptive memory · A/D + mouse"
                : "Quỹ đạo dự đoán";
            configurations.Add($"Auto Combo · {control}");
            configurations.Add($"{update.AutoComboProfileName} · sens {update.AutoComboSensitivity:0.00}");

            if (update.PhysicalSteeringEnabled)
            {
                configurations.Add("Rẽ theo chuột vật lý");
            }
        }
        else if (!isProfileListener && update.AutoStrafeEnabled)
        {
            configurations.Add("Auto-strafe theo chuột");
        }

        if (!isProfileListener && update.LandingObservationEnabled)
        {
            var landingHealth = !update.IsVisualLandingSupported
                ? "UNSUPPORTED · nhịp cố định"
                : !update.IsVisualLandingSignalValid
                    ? "READ WAIT · nhịp cố định"
                    : update.VisualLandingState == VisualLandingState.ContactLikely
                        ? $"CONTACT {FormatConfidence(update.VisualLandingConfidence)} · sync {update.AdaptiveJumpCount:N0}"
                        : $"READ OK · sync {update.AdaptiveJumpCount:N0}";
            configurations.Add($"Căn nhịp on-ground · {landingHealth}");
        }

        if (!isProfileListener && update.LandingObservationEnabled && update.SideObstacleAvoidanceEnabled)
        {
            configurations.Add(
                $"Vật cản L/R · {BuildSideObstacleStatus(update, statusIsFresh)}");
        }

        if (!isProfileListener && update.LandingObservationEnabled && update.LowHeadroomAvoidanceEnabled)
        {
            configurations.Add(
                $"Khoảng hở cửa · {BuildLowHeadroomStatus(update, statusIsFresh)}");
        }

        var usesMemoryFeedback = update.AutoComboEnabled &&
                                 update.AutoComboControlMode == StraightComboControlMode.MemoryFeedback;
        var memoryMonitoringEnabled = update.IsMemoryTelemetryMonitorActive || usesMemoryFeedback;

        string health;
        string pipeline;
        string confidenceTick;
        var healthy = false;
        if (!memoryMonitoringEnabled)
        {
            health = "READ MEMORY · KHÔNG DÙNG";
            pipeline = "READ OFF · FILTER — · CTRL LEGACY";
            confidenceTick = "CONF — · TICK — · cơ chế quỹ đạo dự đoán";
        }
        else if (!usesMemoryFeedback)
        {
            healthy = statusIsFresh && update.IsMemoryTelemetryValid;
            health = healthy
                ? $"READ MEMORY · LIVE · {update.MemoryHorizontalSpeed:0} u/s"
                : "READ MEMORY · WAIT";
            pipeline = healthy
                ? "READ OK · MONITOR ALWAYS-ON"
                : "READ WAIT · MONITOR ALWAYS-ON";
            confidenceTick = BuildConfidenceTickText(update, age, statusIsFresh);
        }
        else if (update.MemoryFeedbackState == MemoryFeedbackState.WaitingForHandoffAnchor)
        {
            health = "ADAPTIVE MEMORY · WAIT-HANDOFF · NEUTRAL";
            pipeline = BuildPipelineText(update);
            confidenceTick = BuildConfidenceTickText(update, age, statusIsFresh);
        }
        else if (update.MemoryFeedbackState == MemoryFeedbackState.YawOnlyRecovery)
        {
            health = "ADAPTIVE MEMORY · YAW-ONLY · RECENTER";
            healthy = true;
            pipeline = BuildPipelineText(update);
            confidenceTick = BuildConfidenceTickText(update, age, statusIsFresh);
        }
        else if (update.MemoryFeedbackState == MemoryFeedbackState.StaleHold)
        {
            health = "ADAPTIVE MEMORY · STALE-HOLD · NEUTRAL";
            pipeline = BuildPipelineText(update);
            confidenceTick = BuildConfidenceTickText(update, age, statusIsFresh);
        }
        else if (!statusIsFresh || !update.IsMemoryTelemetryValid)
        {
            health = "READ MEMORY · FALLBACK CƠ CHẾ CŨ";
            pipeline = BuildPipelineText(update);
            confidenceTick = BuildConfidenceTickText(update, age, statusIsFresh);
        }
        else
        {
            (health, healthy) = update.MemoryFeedbackState switch
            {
                MemoryFeedbackState.Active =>
                    ($"ADAPTIVE MEMORY · ACTIVE · {update.MemoryHorizontalSpeed:0} u/s", true),
                MemoryFeedbackState.LandingSynchronized =>
                    ($"ADAPTIVE MEMORY · CONTACT SYNC · {update.MemoryHorizontalSpeed:0} u/s", true),
                MemoryFeedbackState.PhysicalOverride =>
                    ("ADAPTIVE MEMORY · PHYSICAL OVERRIDE", false),
                MemoryFeedbackState.Filtering =>
                    ("ADAPTIVE MEMORY · FILTERING · FALLBACK", false),
                MemoryFeedbackState.SafetyFallback =>
                    ("ADAPTIVE MEMORY · SAFETY FALLBACK", false),
                MemoryFeedbackState.WaitingForTelemetry =>
                    ("ADAPTIVE MEMORY · WAITING · FALLBACK", false),
                MemoryFeedbackState.WaitingForHandoffAnchor =>
                    ("ADAPTIVE MEMORY · WAIT-HANDOFF · NEUTRAL", false),
                MemoryFeedbackState.YawOnlyRecovery =>
                    ("ADAPTIVE MEMORY · YAW-ONLY · RECENTER", true),
                MemoryFeedbackState.StaleHold =>
                    ("ADAPTIVE MEMORY · STALE-HOLD · NEUTRAL", false),
                _ when update.IsMemoryFeedbackActive =>
                    ($"ADAPTIVE MEMORY · ACTIVE · {update.MemoryHorizontalSpeed:0} u/s", true),
                _ => ("ADAPTIVE MEMORY · TELEMETRY OK · FALLBACK", false),
            };
            pipeline = BuildPipelineText(update);
            confidenceTick = BuildConfidenceTickText(update, age, statusIsFresh);
        }

        // Keep the telemetry rows structurally stable while the reader is attaching,
        // warming up, or temporarily stale.  Hiding the rows made READ WAIT look as
        // though the feature (and its individual signals) had disappeared entirely.
        var environment = BuildEnvironmentText(update, memoryMonitoringEnabled, statusIsFresh);

        return new BunnyHopOverlayPresentation(
            "BUNNY HOP · LIVE",
            $"{update.JumpCount:N0} NHỊP",
            update.ActivityText,
            configurations,
            memoryMonitoringEnabled,
            usesMemoryFeedback,
            healthy,
            health,
            pipeline,
            confidenceTick,
            memoryMonitoringEnabled,
            environment);
    }

    private static string BuildPipelineText(BunnyHopOverlayUpdate update)
    {
        var read = update.IsMemoryTelemetryValid ? "READ OK" : "READ WAIT";
        var filter = NormalizeStatus(
            update.MemoryFilterStatus,
            update.MemoryFeedbackState == MemoryFeedbackState.Filtering ? "WARM-UP" : "—");
        var controllerFallback = update.MemoryFeedbackState switch
        {
            MemoryFeedbackState.Active => "ADAPTIVE",
            MemoryFeedbackState.LandingSynchronized => "CONTACT-SYNC",
            MemoryFeedbackState.SafetyFallback => "SAFETY-FALLBACK",
            MemoryFeedbackState.PhysicalOverride => "PHYSICAL",
            MemoryFeedbackState.WaitingForHandoffAnchor => "WAIT-HANDOFF",
            MemoryFeedbackState.YawOnlyRecovery => "YAW-ONLY",
            MemoryFeedbackState.StaleHold => "STALE-HOLD",
            _ => "LEGACY-FALLBACK",
        };
        var controller = NormalizeStatus(update.MemoryControllerStatus, controllerFallback);
        return $"{read} · FILTER {filter} · CTRL {controller}";
    }

    private static string BuildConfidenceTickText(
        BunnyHopOverlayUpdate update,
        TimeSpan age,
        bool statusIsFresh)
    {
        var hasTelemetrySample = statusIsFresh && update.IsMemoryTelemetryValid;
        var telemetryConfidence = hasTelemetrySample
            ? FormatConfidence(update.MemoryTelemetryConfidence)
            : "—";
        var tickConfidence = hasTelemetrySample
            ? FormatConfidence(update.MemoryTickConfidence)
            : "—";
        var tickSync = !hasTelemetrySample
            ? "WAIT"
            : update.IsMemoryTickSynchronized ? "SYNC" : "UNSYNC";
        var freshness = statusIsFresh
            ? $"FRESH {Math.Max(0d, age.TotalMilliseconds):0} ms"
            : "STATUS STALE";
        var route = hasTelemetrySample &&
                    update.IsMemoryFeedbackActive &&
                    double.IsFinite(update.MemoryRouteErrorDegrees) &&
                    double.IsFinite(update.MemoryViewRouteErrorDegrees)
            ? $" · ROUTE {update.MemoryRouteErrorDegrees:+0.0;-0.0;0.0}°" +
              $" · VIEW {update.MemoryViewRouteErrorDegrees:+0.0;-0.0;0.0}°" +
              $" · DX {update.MemoryMouseDeltaX:+0;-0;0}"
            : " · ROUTE — · VIEW — · DX —";
        return $"CONF {telemetryConfidence} · TICK {tickConfidence} {tickSync} · {freshness}{route}";
    }

    private static string BuildEnvironmentText(
        BunnyHopOverlayUpdate update,
        bool showMemoryMetrics,
        bool statusIsFresh)
    {
        if (!showMemoryMetrics)
        {
            return string.Empty;
        }

        var hasTelemetrySample = statusIsFresh && update.IsMemoryTelemetryValid;
        var hasEnvironment = hasTelemetrySample && update.HasMemoryEnvironmentTelemetry;

        var horizontalSpeed = hasTelemetrySample && double.IsFinite(update.MemoryHorizontalSpeed)
            ? $"{update.MemoryHorizontalSpeed:0} u/s"
            : "—";
        var velocityX = hasTelemetrySample && double.IsFinite(update.MemoryVelocityX)
            ? update.MemoryVelocityX.ToString("+0;-0;0")
            : "—";
        var velocityY = hasTelemetrySample && double.IsFinite(update.MemoryVelocityY)
            ? update.MemoryVelocityY.ToString("+0;-0;0")
            : "—";
        var verticalVelocity = hasTelemetrySample && double.IsFinite(update.MemoryVerticalVelocity)
            ? update.MemoryVerticalVelocity.ToString("+0;-0;0")
            : "—";
        var viewYaw = hasTelemetrySample && double.IsFinite(update.MemoryViewYawDegrees)
            ? $"{update.MemoryViewYawDegrees:+0.0;-0.0;0.0}°"
            : "—";
        var velocityHeading = hasTelemetrySample && double.IsFinite(update.MemoryVelocityHeadingDegrees)
            ? $"{update.MemoryVelocityHeadingDegrees:+0.0;-0.0;0.0}°"
            : "—";
        var headingError = hasTelemetrySample && double.IsFinite(update.MemoryHeadingErrorDegrees)
            ? $"{update.MemoryHeadingErrorDegrees:+0.0;-0.0;0.0}°"
            : "—";
        var stamina = hasEnvironment &&
                      update.HasMemoryStaminaTelemetry &&
                      update.MemoryStamina is double staminaValue &&
                      double.IsFinite(staminaValue)
            ? staminaValue.ToString("0.0")
            : "—";
        var slope = hasEnvironment &&
                    update.HasMemoryTerrainTelemetry &&
                    update.MemoryGroundSlopeDegrees is double slopeValue &&
                    double.IsFinite(slopeValue)
            ? $"{slopeValue:0.0}°"
            : "—";
        var friction = hasEnvironment &&
                       update.HasMemoryTerrainTelemetry &&
                       update.MemorySurfaceFriction is double frictionValue &&
                       double.IsFinite(frictionValue)
            ? frictionValue.ToString("0.00")
            : "—";
        var commandTick = hasTelemetrySample && update.MemoryCommandTick is int commandTickValue
            ? commandTickValue.ToString()
            : "—";

        return $"VEL {horizontalSpeed} · VX {velocityX} · VY {velocityY} · VZ {verticalVelocity} · " +
               $"YAW {viewYaw} · ANG {velocityHeading} · Δ {headingError} · " +
               $"STAM {stamina} · CONTACT slope {slope} μ {friction} · CMD {commandTick}";
    }

    private static string BuildSideObstacleStatus(
        BunnyHopOverlayUpdate update,
        bool statusIsFresh)
    {
        if (!statusIsFresh || update.SideObstacleAvoidanceState == SideObstacleAvoidanceState.Stale)
        {
            return "STALE · READ WAIT";
        }

        if (update.SideObstacleAvoidanceState == SideObstacleAvoidanceState.Unsupported)
        {
            return "UNSUPPORTED";
        }

        if (!update.IsMapGeometryValid ||
            update.SideObstacleAvoidanceState is SideObstacleAvoidanceState.Disabled or
                SideObstacleAvoidanceState.WaitingForGeometry)
        {
            return BuildGeometryWaitText(update.MapGeometryDiagnosticCode);
        }

        return update.SideObstacleAvoidanceState switch
        {
            SideObstacleAvoidanceState.Clear =>
                $"CLEAR · L {FormatClearance(update.LeftObstacleClearance)} · " +
                $"R {FormatClearance(update.RightObstacleClearance)}",
            SideObstacleAvoidanceState.AvoidingLeft => "AVOID L",
            SideObstacleAvoidanceState.AvoidingRight => "AVOID R",
            SideObstacleAvoidanceState.Blocked => "BLOCKED · NEUTRAL",
            _ => BuildGeometryWaitText(update.MapGeometryDiagnosticCode),
        };
    }

    private static string BuildLowHeadroomStatus(
        BunnyHopOverlayUpdate update,
        bool statusIsFresh)
    {
        if (!statusIsFresh || update.LowHeadroomAvoidanceState == LowHeadroomAvoidanceState.Stale)
        {
            return "STALE · READ WAIT";
        }

        if (update.LowHeadroomAvoidanceState == LowHeadroomAvoidanceState.Unsupported)
        {
            return "UNSUPPORTED";
        }

        if (!update.IsMapGeometryValid ||
            update.LowHeadroomAvoidanceState is LowHeadroomAvoidanceState.Disabled or
                LowHeadroomAvoidanceState.WaitingForGeometry)
        {
            return BuildGeometryWaitText(update.MapGeometryDiagnosticCode);
        }

        return update.LowHeadroomAvoidanceState switch
        {
            LowHeadroomAvoidanceState.Clear =>
                $"CLEAR · HEAD {FormatClearance(update.OverheadObstacleClearance)}",
            LowHeadroomAvoidanceState.AvoidingLeft => "LOW · AVOID L",
            LowHeadroomAvoidanceState.AvoidingRight => "LOW · AVOID R",
            LowHeadroomAvoidanceState.HoldingJump => "LOW · SPACE PAUSED",
            _ => BuildGeometryWaitText(update.MapGeometryDiagnosticCode),
        };
    }

    private static string BuildGeometryWaitText(string diagnosticCode)
    {
        var diagnostic = NormalizeStatus(diagnosticCode, string.Empty);
        return string.IsNullOrEmpty(diagnostic) ? "READ WAIT" : $"READ WAIT · {diagnostic}";
    }

    private static string FormatClearance(double clearance) =>
        double.IsFinite(clearance) && clearance >= 0d ? $"{clearance:0} u" : "—";

    private static string NormalizeStatus(string status, string fallback)
    {
        if (string.IsNullOrWhiteSpace(status))
        {
            return fallback;
        }

        const int maximumLength = 28;
        var normalized = status.Trim().ToUpperInvariant();
        return normalized.Length <= maximumLength
            ? normalized
            : string.Concat(normalized.AsSpan(0, maximumLength - 1), "…");
    }

    private static string NormalizeProfileName(string name) =>
        string.IsNullOrWhiteSpace(name) ? "Profile" : name.Trim();

    private static string NormalizeProfileKey(string activeKey, string fallbackKey) =>
        !string.IsNullOrWhiteSpace(activeKey)
            ? activeKey.Trim()
            : !string.IsNullOrWhiteSpace(fallbackKey)
                ? fallbackKey.Trim()
                : "phím chưa xác định";

    private static string FormatConfidence(double confidence) =>
        double.IsFinite(confidence)
            ? Math.Clamp(confidence, 0d, 1d).ToString("P0")
            : "—";

    private static TimeSpan GetStatusAge(long statusTimestamp, long nowTimestamp)
    {
        if (statusTimestamp <= 0 || nowTimestamp < statusTimestamp)
        {
            return TimeSpan.MaxValue;
        }

        return Stopwatch.GetElapsedTime(statusTimestamp, nowTimestamp);
    }
}
