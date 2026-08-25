using System.IO;
using System.Text.Json;
using CS2Utility.Core.Models;
using CS2Utility.Services;
using Xunit;

namespace CS2Utility.Tests;

public sealed class BunnyHopProfilePersistenceTests
{
    [Fact]
    public void LegacyJsonWithoutProfileFields_MigratesToEmptyProfilesAndKeepsOtherSettings()
    {
        using var files = new TemporarySettingsFile();
        File.WriteAllText(
            files.SettingsFile,
            """
            {
              "LastServer": "74.91.124.21:27015",
              "RecentServers": ["74.91.124.21:27015"],
              "Mode": 3,
              "RetryDelaySeconds": 9,
              "AttemptTimeoutSeconds": 45,
              "ProbeIntervalSeconds": 14,
              "MaxAttempts": 17,
              "StayConnected": true,
              "BeepOnJoin": false,
              "GuardSteamPopups": false,
              "ShowGameOutput": true,
              "MinimizeToTrayOnClose": true
            }
            """);

        var settings = new JsonAppSettingsStore(files.SettingsFile).Load();

        Assert.Equal(AppSettings.CurrentBunnyHopProfilesSchemaVersion, settings.BunnyHopProfilesSchemaVersion);
        Assert.Empty(settings.BunnyHopComboProfiles);
        Assert.Null(settings.SelectedBunnyHopComboProfileId);
        Assert.False(settings.BunnyHopOverlayEnabled);
        Assert.Equal("74.91.124.21:27015", settings.LastServer);
        Assert.Equal(["74.91.124.21:27015"], settings.RecentServers);
        Assert.Equal(AutoConnectMode.Steam, settings.Mode);
        Assert.Equal(9d, settings.RetryDelaySeconds);
        Assert.Equal(45d, settings.AttemptTimeoutSeconds);
        Assert.Equal(14d, settings.ProbeIntervalSeconds);
        Assert.Equal(17, settings.MaxAttempts);
        Assert.True(settings.StayConnected);
        Assert.False(settings.BeepOnJoin);
        Assert.False(settings.GuardSteamPopups);
        Assert.True(settings.ShowGameOutput);
        Assert.True(settings.MinimizeToTrayOnClose);

        // Migration được lưu lại nhưng không tự tạo profile phát input.
        using var document = JsonDocument.Parse(File.ReadAllText(files.SettingsFile));
        Assert.Equal(
            AppSettings.CurrentBunnyHopProfilesSchemaVersion,
            document.RootElement.GetProperty(nameof(AppSettings.BunnyHopProfilesSchemaVersion)).GetInt32());
        Assert.Equal(
            0,
            document.RootElement.GetProperty(nameof(AppSettings.BunnyHopComboProfiles)).GetArrayLength());
    }

    [Fact]
    public void ExplicitEmptyProfileArray_RemainsEmptyAcrossRepeatedLoads()
    {
        using var files = new TemporarySettingsFile();
        File.WriteAllText(
            files.SettingsFile,
            $$"""
            {
              "BunnyHopProfilesSchemaVersion": {{AppSettings.CurrentBunnyHopProfilesSchemaVersion}},
              "BunnyHopComboProfiles": [],
              "SelectedBunnyHopComboProfileId": null,
              "BunnyHopOverlayEnabled": true
            }
            """);
        var store = new JsonAppSettingsStore(files.SettingsFile);

        var first = store.Load();
        var second = store.Load();

        Assert.Empty(first.BunnyHopComboProfiles);
        Assert.Empty(second.BunnyHopComboProfiles);
        Assert.Null(first.SelectedBunnyHopComboProfileId);
        Assert.Null(second.SelectedBunnyHopComboProfileId);
        Assert.True(first.BunnyHopOverlayEnabled);
        Assert.True(second.BunnyHopOverlayEnabled);
    }

    [Fact]
    public void InvalidJson_FailsClosedToNormalizedEmptySettings()
    {
        using var files = new TemporarySettingsFile();
        File.WriteAllText(files.SettingsFile, "{ not-json");

        var settings = new JsonAppSettingsStore(files.SettingsFile).Load();

        Assert.Equal(AppSettings.CurrentBunnyHopProfilesSchemaVersion, settings.BunnyHopProfilesSchemaVersion);
        Assert.Empty(settings.BunnyHopComboProfiles);
        Assert.Null(settings.SelectedBunnyHopComboProfileId);
        Assert.False(settings.BunnyHopOverlayEnabled);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsEveryProfileFieldAndUnrelatedSettingsAtomically()
    {
        using var files = new TemporarySettingsFile();
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var first = new BunnyHopComboProfileSettings
        {
            Id = firstId,
            Name = "Legacy xa",
            ActivationKey = BunnyHopActivationKey.Mouse4,
        };
        var second = new BunnyHopComboProfileSettings
        {
            Id = secondId,
            Name = "Adaptive cửa hẹp",
            ActivationKey = BunnyHopActivationKey.LeftAlt,
            JumpInterval = TimeSpan.FromMilliseconds(6),
            TrajectoryKind = BunnyHopComboTrajectoryKind.Momentum,
            StraightComboMouseSteeringEnabled = true,
            StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
            StrafeDeadZone = 3,
            StrafeReleaseDelay = TimeSpan.FromMilliseconds(42),
            StraightComboSensitivity = 1.35d,
            StraightComboSensitivityConfirmed = true,
            StraightComboDirectionHold = TimeSpan.FromMilliseconds(320),
            StraightComboMouseStepInterval = TimeSpan.FromMilliseconds(5),
            StraightComboMaximumMouseStep = 32,
            StraightComboMaximumYawDegreesPerSecond = 72d,
            StraightComboResumeDelay = TimeSpan.FromMilliseconds(20),
            UseVisualLandingEstimate = true,
            UseSideObstacleAvoidance = true,
            UseLowHeadroomAvoidance = true,
            MinimumVisualConfidence = 0.9d,
            MaximumVisualAge = TimeSpan.FromMilliseconds(80),
            MaximumAdaptiveAdvance = TimeSpan.FromMilliseconds(3),
            VisualAdjustmentCooldown = TimeSpan.FromMilliseconds(120),
        };
        var settings = new AppSettings
        {
            LastServer = "127.0.0.1:27015",
            MinimizeToTrayOnClose = true,
            BunnyHopComboProfiles = [first, second],
            SelectedBunnyHopComboProfileId = secondId,
            BunnyHopOverlayEnabled = true,
        };
        var store = new JsonAppSettingsStore(files.SettingsFile);

        store.Save(settings);
        var loaded = store.Load();

        Assert.Equal(AppSettings.CurrentBunnyHopProfilesSchemaVersion, loaded.BunnyHopProfilesSchemaVersion);
        Assert.Equal("127.0.0.1:27015", loaded.LastServer);
        Assert.True(loaded.MinimizeToTrayOnClose);
        Assert.True(loaded.BunnyHopOverlayEnabled);
        Assert.Equal(secondId, loaded.SelectedBunnyHopComboProfileId);
        Assert.Collection(
            loaded.BunnyHopComboProfiles,
            actual => Assert.Equal(first, actual),
            actual => Assert.Equal(second, actual));
        Assert.Empty(Directory.EnumerateFiles(files.Folder, "*.tmp"));
    }

    [Fact]
    public void Normalize_RepairsIdentityNamesRangesEnumsAndDuplicateKeysIdempotently()
    {
        var duplicateId = Guid.NewGuid();
        var invalid = new BunnyHopComboProfileSettings
        {
            Id = duplicateId,
            Name = $"  Adapt\u0001ive {new string('x', 80)}  ",
            ActivationKey = BunnyHopActivationKey.Mouse4,
            JumpInterval = TimeSpan.FromMilliseconds(500),
            TrajectoryKind = (BunnyHopComboTrajectoryKind)99,
            StraightComboControlMode = (StraightComboControlMode)99,
            StrafeDeadZone = 0,
            StrafeReleaseDelay = TimeSpan.Zero,
            StraightComboSensitivity = double.NaN,
            StraightComboSensitivityConfirmed = true,
            StraightComboDirectionHold = TimeSpan.FromMilliseconds(350),
            StraightComboMouseStepInterval = TimeSpan.FromMilliseconds(4),
            StraightComboMaximumMouseStep = 100,
            StraightComboMaximumYawDegreesPerSecond = double.PositiveInfinity,
            StraightComboResumeDelay = TimeSpan.FromMilliseconds(100),
            MinimumVisualConfidence = 2d,
            MaximumVisualAge = TimeSpan.FromSeconds(1),
            MaximumAdaptiveAdvance = TimeSpan.FromMilliseconds(10),
            VisualAdjustmentCooldown = TimeSpan.FromSeconds(2),
        };
        var duplicate = new BunnyHopComboProfileSettings
        {
            Id = duplicateId,
            Name = null!,
            ActivationKey = BunnyHopActivationKey.Mouse4,
        };
        var valid = new BunnyHopComboProfileSettings
        {
            Name = "Mouse 5",
            ActivationKey = BunnyHopActivationKey.Mouse5,
        };
        var settings = new AppSettings
        {
            BunnyHopProfilesSchemaVersion = -1,
            BunnyHopComboProfiles = [invalid, duplicate, valid],
            SelectedBunnyHopComboProfileId = Guid.NewGuid(),
        };

        Assert.True(BunnyHopProfileSettingsNormalizer.Normalize(settings));

        Assert.Equal(AppSettings.CurrentBunnyHopProfilesSchemaVersion, settings.BunnyHopProfilesSchemaVersion);
        Assert.Equal(3, settings.BunnyHopComboProfiles.Select(profile => profile.Id).Distinct().Count());
        Assert.DoesNotContain(settings.BunnyHopComboProfiles, profile => profile.Id == Guid.Empty);
        Assert.Equal(64, invalid.Name.Length);
        Assert.StartsWith("Adaptive ", invalid.Name, StringComparison.Ordinal);
        Assert.All(invalid.Name, character => Assert.False(char.IsControl(character)));
        Assert.Equal("Profile 2", duplicate.Name);
        Assert.Equal(BunnyHopActivationKey.Mouse4, invalid.ActivationKey);
        Assert.Equal(BunnyHopActivationKey.MiddleMouse, duplicate.ActivationKey);
        Assert.Equal(BunnyHopActivationKey.Mouse5, valid.ActivationKey);
        Assert.Equal(TimeSpan.FromMilliseconds(8), invalid.JumpInterval);
        Assert.Equal(BunnyHopComboTrajectoryKind.Smooth, invalid.TrajectoryKind);
        Assert.Equal(StraightComboControlMode.PredictedTrajectory, invalid.StraightComboControlMode);
        Assert.Equal(1, invalid.StrafeDeadZone);
        Assert.Equal(TimeSpan.FromMilliseconds(30), invalid.StrafeReleaseDelay);
        Assert.Equal(1d, invalid.StraightComboSensitivity);
        Assert.False(invalid.StraightComboSensitivityConfirmed);
        Assert.Equal(TimeSpan.FromMilliseconds(384), invalid.StraightComboDirectionHold);
        Assert.Equal(TimeSpan.FromMilliseconds(4), invalid.StraightComboMouseStepInterval);
        Assert.Equal(64, invalid.StraightComboMaximumMouseStep);
        Assert.Equal(48d, invalid.StraightComboMaximumYawDegreesPerSecond);
        Assert.Equal(TimeSpan.FromMilliseconds(16), invalid.StraightComboResumeDelay);
        Assert.Equal(0.85d, invalid.MinimumVisualConfidence);
        Assert.Equal(TimeSpan.FromMilliseconds(50), invalid.MaximumVisualAge);
        Assert.Equal(TimeSpan.FromMilliseconds(4), invalid.MaximumAdaptiveAdvance);
        Assert.Equal(TimeSpan.FromMilliseconds(90), invalid.VisualAdjustmentCooldown);
        Assert.Equal(invalid.Id, settings.SelectedBunnyHopComboProfileId);
        Assert.False(BunnyHopProfileSettingsNormalizer.Normalize(settings));
    }

    [Fact]
    public void Normalize_WhenKeysAreExhaustedKeepsEveryProfileAndMarksOverflowUnassigned()
    {
        var profiles = Enumerable.Range(1, 9)
            .Select(index => new BunnyHopComboProfileSettings
            {
                Name = $"Profile {index}",
                ActivationKey = BunnyHopActivationKey.Mouse4,
                StraightComboSensitivity = 1d + (index / 100d),
            })
            .ToList();
        var settings = new AppSettings { BunnyHopComboProfiles = profiles };

        Assert.True(BunnyHopProfileSettingsNormalizer.Normalize(settings));

        Assert.Equal(9, settings.BunnyHopComboProfiles.Count);
        Assert.Equal(8, settings.BunnyHopComboProfiles.Count(profile => profile.ActivationKey is not null));
        Assert.Single(settings.BunnyHopComboProfiles, profile => profile.ActivationKey is null);
        Assert.Equal(
            Enumerable.Range(1, 9).Select(index => $"Profile {index}"),
            settings.BunnyHopComboProfiles.Select(profile => profile.Name));
        Assert.Equal(1.09d, settings.BunnyHopComboProfiles[8].StraightComboSensitivity, precision: 10);
    }

    [Fact]
    public void SaveBackup_WritesTimestampedSnapshotBesideSettingsWithoutTouchingSettingsFile()
    {
        using var files = new TemporarySettingsFile();
        var store = new JsonAppSettingsStore(files.SettingsFile);
        var settings = new AppSettings
        {
            BunnyHopProfilesSchemaVersion = AppSettings.CurrentBunnyHopProfilesSchemaVersion,
            BunnyHopComboProfiles =
            [
                new BunnyHopComboProfileSettings
                {
                    Name = "Combo dài",
                    ActivationKey = BunnyHopActivationKey.Mouse5,
                    JumpInterval = TimeSpan.FromMilliseconds(12),
                    StraightComboSensitivity = 1.45d,
                },
            ],
        };
        settings.SelectedBunnyHopComboProfileId = settings.BunnyHopComboProfiles[0].Id;
        store.Save(settings);

        var backupFile = store.SaveBackup(settings);

        Assert.NotNull(backupFile);
        Assert.Equal(Path.Combine(files.Folder, "backups"), Path.GetDirectoryName(backupFile));
        Assert.StartsWith("settings-", Path.GetFileName(backupFile));
        Assert.EndsWith(".json", Path.GetFileName(backupFile));

        var restored = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(backupFile!));
        var restoredProfile = Assert.Single(Assert.IsType<AppSettings>(restored).BunnyHopComboProfiles);
        Assert.Equal("Combo dài", restoredProfile.Name);
        Assert.Equal(BunnyHopActivationKey.Mouse5, restoredProfile.ActivationKey);
        Assert.Equal(TimeSpan.FromMilliseconds(12), restoredProfile.JumpInterval);
        Assert.Equal(1.45d, restoredProfile.StraightComboSensitivity);

        // settings.json vẫn là nguồn chính và không được sao lưu làm hỏng.
        Assert.Single(store.Load().BunnyHopComboProfiles);
    }

    [Fact]
    public void SaveBackup_TwiceWithinTheSameSecond_KeepsBothSnapshots()
    {
        using var files = new TemporarySettingsFile();
        var store = new JsonAppSettingsStore(files.SettingsFile);
        var settings = new AppSettings();

        var first = store.SaveBackup(settings);
        var second = store.SaveBackup(settings);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual(first, second);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(files.Folder, "backups"), "settings-*.json").Length);
    }

    [Fact]
    public void SaveBackup_PrunesOldestSnapshotsAndKeepsTheNewestOne()
    {
        using var files = new TemporarySettingsFile();
        var store = new JsonAppSettingsStore(files.SettingsFile);
        var backupFolder = Path.Combine(files.Folder, "backups");
        Directory.CreateDirectory(backupFolder);
        for (var index = 0; index < JsonAppSettingsStore.MaxBackupFiles + 5; index++)
        {
            // Tên có dấu thời gian cũ hơn hiện tại nên phải bị dọn trước bản vừa ghi.
            File.WriteAllText(Path.Combine(backupFolder, $"settings-20200101-0000{index:00}.json"), "{}");
        }

        var backupFile = store.SaveBackup(new AppSettings());

        var remaining = Directory.GetFiles(backupFolder, "settings-*.json");
        Assert.Equal(JsonAppSettingsStore.MaxBackupFiles, remaining.Length);
        Assert.Contains(backupFile, remaining);
    }

    private sealed class TemporarySettingsFile : IDisposable
    {
        internal TemporarySettingsFile()
        {
            Folder = Path.Combine(Path.GetTempPath(), $"CS2Utility-profile-tests-{Guid.NewGuid():N}");
            SettingsFile = Path.Combine(Folder, "settings.json");
            Directory.CreateDirectory(Folder);
        }

        internal string Folder { get; }

        internal string SettingsFile { get; }

        public void Dispose() => Directory.Delete(Folder, recursive: true);
    }
}
