using CS2Utility.Core.Models;

namespace CS2Utility.Services;

/// <summary>
/// Repair settings không tin cậy thành cấu hình có thể hiển thị an toàn. Hàm không xóa
/// profile có nội dung: khi hết phím hợp lệ, profile được giữ lại với ActivationKey null.
/// </summary>
internal static class BunnyHopProfileSettingsNormalizer
{
    private static readonly BunnyHopActivationKey[] ActivationKeys =
    [
        BunnyHopActivationKey.MiddleMouse,
        BunnyHopActivationKey.Mouse4,
        BunnyHopActivationKey.Mouse5,
        BunnyHopActivationKey.LeftAlt,
        BunnyHopActivationKey.LeftShift,
        BunnyHopActivationKey.C,
        BunnyHopActivationKey.V,
        BunnyHopActivationKey.X,
    ];

    internal static IReadOnlyList<BunnyHopActivationKey> SupportedActivationKeys => ActivationKeys;

    internal static bool Normalize(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var changed = false;
        if (settings.BunnyHopProfilesSchemaVersion < AppSettings.CurrentBunnyHopProfilesSchemaVersion)
        {
            settings.BunnyHopProfilesSchemaVersion = AppSettings.CurrentBunnyHopProfilesSchemaVersion;
            changed = true;
        }

        if (settings.BunnyHopComboProfiles is null)
        {
            settings.BunnyHopComboProfiles = [];
            changed = true;
        }

        // JSON có thể chứa null dù nullable annotations nói ngược lại. Null không mang
        // config nào để phục hồi, nên chỉ các phần tử null mới được loại khỏi danh sách.
        for (var index = settings.BunnyHopComboProfiles.Count - 1; index >= 0; index--)
        {
            if (settings.BunnyHopComboProfiles[index] is null)
            {
                settings.BunnyHopComboProfiles.RemoveAt(index);
                changed = true;
            }
        }

        var usedIds = new HashSet<Guid>();
        for (var index = 0; index < settings.BunnyHopComboProfiles.Count; index++)
        {
            var profile = settings.BunnyHopComboProfiles[index];

            if (profile.Id == Guid.Empty || !usedIds.Add(profile.Id))
            {
                Guid replacement;
                do
                {
                    replacement = Guid.NewGuid();
                }
                while (!usedIds.Add(replacement));

                profile.Id = replacement;
                changed = true;
            }

            var normalizedName = profile.Name is null
                ? null
                : new string(profile.Name.Where(character => !char.IsControl(character)).ToArray()).Trim();
            if (normalizedName?.Length > 64)
            {
                normalizedName = normalizedName[..64].TrimEnd();
            }

            if (string.IsNullOrWhiteSpace(normalizedName))
            {
                normalizedName = $"Profile {index + 1}";
            }

            if (!string.Equals(profile.Name, normalizedName, StringComparison.Ordinal))
            {
                profile.Name = normalizedName;
                changed = true;
            }

            changed |= NormalizeProfileValues(profile);
        }

        changed |= NormalizeActivationKeys(settings.BunnyHopComboProfiles);

        if (settings.BunnyHopComboProfiles.Count == 0)
        {
            if (settings.SelectedBunnyHopComboProfileId is not null)
            {
                settings.SelectedBunnyHopComboProfileId = null;
                changed = true;
            }
        }
        else if (settings.SelectedBunnyHopComboProfileId is not { } selectedId ||
                 settings.BunnyHopComboProfiles.All(profile => profile.Id != selectedId))
        {
            settings.SelectedBunnyHopComboProfileId = settings.BunnyHopComboProfiles[0].Id;
            changed = true;
        }

        return changed;
    }

    private static bool NormalizeProfileValues(BunnyHopComboProfileSettings profile)
    {
        var changed = false;

        changed |= ResetInvalidDuration(
            profile.JumpInterval,
            TimeSpan.FromMilliseconds(4),
            TimeSpan.FromMilliseconds(50),
            TimeSpan.FromMilliseconds(8),
            value => profile.JumpInterval = value);

        if (!Enum.IsDefined(profile.TrajectoryKind))
        {
            profile.TrajectoryKind = BunnyHopComboTrajectoryKind.Smooth;
            changed = true;
        }

        if (!Enum.IsDefined(profile.StraightComboControlMode))
        {
            profile.StraightComboControlMode = StraightComboControlMode.PredictedTrajectory;
            changed = true;
        }

        if (profile.StrafeDeadZone is < 1 or > 64)
        {
            profile.StrafeDeadZone = 1;
            changed = true;
        }

        changed |= ResetInvalidDuration(
            profile.StrafeReleaseDelay,
            TimeSpan.FromMilliseconds(10),
            TimeSpan.FromMilliseconds(120),
            TimeSpan.FromMilliseconds(30),
            value => profile.StrafeReleaseDelay = value);

        if (!double.IsFinite(profile.StraightComboSensitivity) ||
            profile.StraightComboSensitivity is < 0.5d or > 4d)
        {
            profile.StraightComboSensitivity = 1d;
            profile.StraightComboSensitivityConfirmed = false;
            changed = true;
        }

        changed |= ResetInvalidDuration(
            profile.StraightComboDirectionHold,
            TimeSpan.FromMilliseconds(32),
            TimeSpan.FromMilliseconds(400),
            TimeSpan.FromMilliseconds(384),
            value => profile.StraightComboDirectionHold = value);

        changed |= ResetInvalidDuration(
            profile.StraightComboMouseStepInterval,
            TimeSpan.FromMilliseconds(2),
            TimeSpan.FromMilliseconds(12),
            TimeSpan.FromMilliseconds(4),
            value => profile.StraightComboMouseStepInterval = value);

        if (profile.StraightComboDirectionHold.Ticks %
            checked(profile.StraightComboMouseStepInterval.Ticks * 2) != 0)
        {
            profile.StraightComboDirectionHold = TimeSpan.FromMilliseconds(384);
            profile.StraightComboMouseStepInterval = TimeSpan.FromMilliseconds(4);
            changed = true;
        }

        if (profile.StraightComboMaximumMouseStep is < 2 or > 64)
        {
            profile.StraightComboMaximumMouseStep = 64;
            changed = true;
        }

        if (!double.IsFinite(profile.StraightComboMaximumYawDegreesPerSecond) ||
            profile.StraightComboMaximumYawDegreesPerSecond is < 48d or > 120d)
        {
            profile.StraightComboMaximumYawDegreesPerSecond = 48d;
            changed = true;
        }

        changed |= ResetInvalidDuration(
            profile.StraightComboResumeDelay,
            TimeSpan.Zero,
            TimeSpan.FromMilliseconds(50),
            TimeSpan.FromMilliseconds(16),
            value => profile.StraightComboResumeDelay = value);

        if (!double.IsFinite(profile.MinimumVisualConfidence) ||
            profile.MinimumVisualConfidence is < 0.5d or > 1d)
        {
            profile.MinimumVisualConfidence = 0.85d;
            changed = true;
        }

        changed |= ResetInvalidDuration(
            profile.MaximumVisualAge,
            TimeSpan.FromMilliseconds(20),
            TimeSpan.FromMilliseconds(250),
            TimeSpan.FromMilliseconds(50),
            value => profile.MaximumVisualAge = value);

        changed |= ResetInvalidDuration(
            profile.MaximumAdaptiveAdvance,
            TimeSpan.Zero,
            TimeSpan.FromMilliseconds(4),
            TimeSpan.FromMilliseconds(4),
            value => profile.MaximumAdaptiveAdvance = value);

        changed |= ResetInvalidDuration(
            profile.VisualAdjustmentCooldown,
            TimeSpan.FromMilliseconds(50),
            TimeSpan.FromMilliseconds(500),
            TimeSpan.FromMilliseconds(90),
            value => profile.VisualAdjustmentCooldown = value);

        return changed;
    }

    private static bool NormalizeActivationKeys(List<BunnyHopComboProfileSettings> profiles)
    {
        var changed = false;
        var claimed = new HashSet<BunnyHopActivationKey>();
        var requiresKey = new List<BunnyHopComboProfileSettings>();

        // Giữ assignment hợp lệ đầu tiên của mỗi key. Sau đó mới phân phím còn trống,
        // để một profile key hỏng ở đầu danh sách không cướp key hợp lệ ở phía sau.
        foreach (var profile in profiles)
        {
            if (profile.ActivationKey is { } key &&
                ActivationKeys.Contains(key) &&
                claimed.Add(key))
            {
                continue;
            }

            requiresKey.Add(profile);
        }

        using var availableKeys = ActivationKeys.Where(key => !claimed.Contains(key)).GetEnumerator();
        foreach (var profile in requiresKey)
        {
            var replacement = availableKeys.MoveNext()
                ? availableKeys.Current
                : (BunnyHopActivationKey?)null;
            if (profile.ActivationKey != replacement)
            {
                profile.ActivationKey = replacement;
                changed = true;
            }
        }

        return changed;
    }

    private static bool ResetInvalidDuration(
        TimeSpan value,
        TimeSpan minimum,
        TimeSpan maximum,
        TimeSpan fallback,
        Action<TimeSpan> setter)
    {
        if (value >= minimum && value <= maximum)
        {
            return false;
        }

        setter(fallback);
        return true;
    }
}
