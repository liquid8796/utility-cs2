namespace CS2Utility.Core.Models;

/// <summary>
/// Snapshot cấu hình bất biến của một Auto Combo. Profile luôn materialize thành
/// <see cref="BunnyHopStrafeMode.AutomaticStraightLine"/>; chỉ phím giữ của profile
/// mới được phép kích hoạt cấu hình này.
/// </summary>
public sealed record BunnyHopComboProfile
{
    public required Guid Id { get; init; }

    public required string Name { get; init; }

    public BunnyHopActivationKey ActivationKey { get; init; } = BunnyHopActivationKey.Mouse4;

    public TimeSpan JumpInterval { get; init; } = TimeSpan.FromMilliseconds(8);

    public int StrafeDeadZone { get; init; } = 1;

    public TimeSpan StrafeReleaseDelay { get; init; } = TimeSpan.FromMilliseconds(30);

    public bool StraightComboMouseSteeringEnabled { get; init; }

    public StraightComboControlMode StraightComboControlMode { get; init; } =
        StraightComboControlMode.PredictedTrajectory;

    public double StraightComboSensitivity { get; init; } = 1d;

    public TimeSpan StraightComboDirectionHold { get; init; } = TimeSpan.FromMilliseconds(384);

    public TimeSpan StraightComboMouseStepInterval { get; init; } = TimeSpan.FromMilliseconds(4);

    public int StraightComboMaximumMouseStep { get; init; } = 64;

    public double StraightComboMaximumYawDegreesPerSecond { get; init; } = 48d;

    public TimeSpan StraightComboResumeDelay { get; init; } = TimeSpan.FromMilliseconds(16);

    public bool UseVisualLandingEstimate { get; init; }

    public bool UseSideObstacleAvoidance { get; init; }

    public bool UseLowHeadroomAvoidance { get; init; }

    public double MinimumVisualConfidence { get; init; } = 0.85d;

    public TimeSpan MaximumVisualAge { get; init; } = TimeSpan.FromMilliseconds(50);

    public TimeSpan MaximumAdaptiveAdvance { get; init; } = TimeSpan.FromMilliseconds(4);

    public TimeSpan VisualAdjustmentCooldown { get; init; } = TimeSpan.FromMilliseconds(90);

    internal void Validate()
    {
        if (Id == Guid.Empty)
        {
            throw new ArgumentException("Profile Auto Combo phải có ID khác rỗng.", nameof(Id));
        }

        if (string.IsNullOrWhiteSpace(Name) ||
            Name.Length > 64 ||
            !string.Equals(Name, Name.Trim(), StringComparison.Ordinal) ||
            Name.Any(char.IsControl))
        {
            throw new ArgumentException(
                "Tên profile phải dài 1–64 ký tự, không có khoảng trắng thừa hoặc ký tự điều khiển.",
                nameof(Name));
        }

        if (!Enum.IsDefined(ActivationKey))
        {
            throw new ArgumentOutOfRangeException(nameof(ActivationKey));
        }

        // Dùng session defaults để tái sử dụng toàn bộ range/cross-field validation
        // của runtime options. Session thực tế sẽ validate lại sau khi materialize.
        _ = MaterializeOptions(
            TimeSpan.FromMilliseconds(2),
            TimeSpan.FromMilliseconds(250),
            requireCs2Foreground: true);
    }

    internal BunnyHopOptions MaterializeOptions(
        TimeSpan pollInterval,
        TimeSpan progressInterval,
        bool requireCs2Foreground)
    {
        var options = new BunnyHopOptions
        {
            ActivationKey = ActivationKey,
            JumpInterval = JumpInterval,
            PollInterval = pollInterval,
            ProgressInterval = progressInterval,
            RequireCs2Foreground = requireCs2Foreground,
            ReadMemoryTelemetryContinuously = true,
            StrafeMode = BunnyHopStrafeMode.AutomaticStraightLine,
            StrafeDeadZone = StrafeDeadZone,
            StrafeReleaseDelay = StrafeReleaseDelay,
            StraightComboMouseSteeringEnabled = StraightComboMouseSteeringEnabled,
            StraightComboControlMode = StraightComboControlMode,
            StraightComboSensitivity = StraightComboSensitivity,
            StraightComboDirectionHold = StraightComboDirectionHold,
            StraightComboMouseStepInterval = StraightComboMouseStepInterval,
            StraightComboMaximumMouseStep = StraightComboMaximumMouseStep,
            StraightComboMaximumYawDegreesPerSecond = StraightComboMaximumYawDegreesPerSecond,
            StraightComboResumeDelay = StraightComboResumeDelay,
            UseVisualLandingEstimate = UseVisualLandingEstimate,
            UseSideObstacleAvoidance = UseSideObstacleAvoidance,
            UseLowHeadroomAvoidance = UseLowHeadroomAvoidance,
            MinimumVisualConfidence = MinimumVisualConfidence,
            MaximumVisualAge = MaximumVisualAge,
            MaximumAdaptiveAdvance = MaximumAdaptiveAdvance,
            VisualAdjustmentCooldown = VisualAdjustmentCooldown,
        };
        options.Validate();
        return options;
    }
}

/// <summary>Một phiên chỉ arm các profile; không profile nào chạy khi chưa giữ phím.</summary>
public sealed record BunnyHopProfileSessionOptions
{
    public IReadOnlyList<BunnyHopComboProfile> Profiles { get; init; } = [];

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(2);

    public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    public bool RequireCs2Foreground { get; init; } = true;

    internal IReadOnlyList<BunnyHopComboProfile> ValidateAndSnapshot()
    {
        if (Profiles is null)
        {
            throw new ArgumentNullException(nameof(Profiles));
        }

        var snapshot = Profiles.ToArray();
        if (snapshot.Length == 0)
        {
            throw new ArgumentException("Cần ít nhất một profile Auto Combo.", nameof(Profiles));
        }

        if (!RequireCs2Foreground)
        {
            throw new ArgumentException(
                "Profile Auto Combo bắt buộc bảo vệ foreground CS2.",
                nameof(RequireCs2Foreground));
        }

        var ids = new HashSet<Guid>();
        var keys = new HashSet<BunnyHopActivationKey>();
        foreach (var profile in snapshot)
        {
            if (profile is null)
            {
                throw new ArgumentException("Danh sách profile không được chứa null.", nameof(Profiles));
            }

            profile.Validate();
            if (!ids.Add(profile.Id))
            {
                throw new ArgumentException($"ID profile bị trùng: {profile.Id}.", nameof(Profiles));
            }

            if (!keys.Add(profile.ActivationKey))
            {
                throw new ArgumentException(
                    $"Phím kích hoạt {profile.ActivationKey} đã được profile khác sử dụng.",
                    nameof(Profiles));
            }

            _ = profile.MaterializeOptions(PollInterval, ProgressInterval, RequireCs2Foreground);
        }

        return Array.AsReadOnly(snapshot);
    }
}
