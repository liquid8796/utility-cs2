using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;
using CS2Utility.Services;
using CS2Utility.ViewModels;
using Xunit;

namespace CS2Utility.Tests;

public sealed class BunnyHopProfileViewModelIntegrationTests
{
    [Fact]
    public void LegacyEmptySettings_HasNoImplicitProfileAndCannotStart()
    {
        var fixture = new ViewModelFixture(new AppSettings());

        Assert.Empty(fixture.ViewModel.ComboProfiles);
        Assert.Null(fixture.ViewModel.SelectedComboProfile);
        Assert.Equal(0, fixture.ViewModel.ConfiguredProfileCount);
        Assert.False(fixture.ViewModel.StartCommand.CanExecute(null));
        Assert.Equal(0, fixture.ProfileEngine.CallCount);
        Assert.Equal(0, fixture.LeafEngine.CallCount);
    }

    [Fact]
    public void ProductionConstructor_RestoresOverlayAndSelectedProfileWithoutSavingOrClobberingId()
    {
        var profileA = CreateProfile("A", BunnyHopActivationKey.Mouse4, sensitivity: 1.1d);
        var profileB = CreateProfile(
            "B selected",
            BunnyHopActivationKey.Mouse5,
            cadenceMilliseconds: 12,
            StraightComboControlMode.MemoryFeedback,
            sensitivity: 1.75d,
            terrain: true);
        var settings = CreateSettings(profileA, profileB, selectedId: profileB.Id);
        settings.BunnyHopOverlayEnabled = true;

        var fixture = new ViewModelFixture(settings);

        Assert.True(fixture.ViewModel.BunnyHopOverlayEnabled);
        Assert.Equal(profileB.Id, fixture.ViewModel.SelectedComboProfile?.Id);
        Assert.Equal(profileB.Id, settings.SelectedBunnyHopComboProfileId);
        Assert.Equal(profileB.Id, fixture.Store.Current.SelectedBunnyHopComboProfileId);
        Assert.Equal(0, fixture.Store.SaveCount);
        Assert.Equal(TimeSpan.FromMilliseconds(12), profileB.JumpInterval);
        Assert.Equal(StraightComboControlMode.MemoryFeedback, profileB.StraightComboControlMode);
        Assert.Equal(1.75d, profileB.StraightComboSensitivity);
        Assert.True(profileB.UseVisualLandingEstimate);
    }

    [Fact]
    public void AddProfile_UsesUniqueKeyAndClonesConfigurationIndependently()
    {
        var original = CreateProfile(
            "Adaptive xa",
            BunnyHopActivationKey.Mouse4,
            cadenceMilliseconds: 6,
            StraightComboControlMode.MemoryFeedback,
            sensitivity: 1.35d,
            trajectory: BunnyHopComboTrajectoryKind.Momentum,
            terrain: true);
        original.StraightComboMouseSteeringEnabled = true;
        original.UseSideObstacleAvoidance = true;
        var fixture = new ViewModelFixture(CreateSettings(original));
        var viewModel = fixture.ViewModel;

        viewModel.AddProfileCommand.Execute(null);

        Assert.Equal(2, viewModel.ComboProfiles.Count);
        var clone = Assert.IsType<BunnyHopComboProfileItem>(viewModel.SelectedComboProfile);
        Assert.NotEqual(original.Id, clone.Id);
        Assert.NotEqual(original.ActivationKey, clone.Settings.ActivationKey);
        Assert.Contains(
            clone.Settings.ActivationKey,
            viewModel.ActivationKeyOptions.Select(option => (BunnyHopActivationKey?)option.Key));
        Assert.Equal(original.JumpInterval, clone.Settings.JumpInterval);
        Assert.Equal(original.StraightComboControlMode, clone.Settings.StraightComboControlMode);
        Assert.Equal(original.StraightComboSensitivity, clone.Settings.StraightComboSensitivity);
        Assert.Equal(original.TrajectoryKind, clone.Settings.TrajectoryKind);
        Assert.Equal(original.UseVisualLandingEstimate, clone.Settings.UseVisualLandingEstimate);
        Assert.Equal(original.UseSideObstacleAvoidance, clone.Settings.UseSideObstacleAvoidance);

        viewModel.SelectedCadence = Assert.Single(
            viewModel.CadenceOptions,
            option => option.Interval == TimeSpan.FromMilliseconds(12));
        viewModel.SelectedStraightComboControl = Assert.Single(
            viewModel.StraightComboControlOptions,
            option => option.Mode == StraightComboControlMode.PredictedTrajectory);
        viewModel.StraightComboSensitivity = 2d;
        viewModel.StraightComboSensitivityConfirmed = true;
        viewModel.VisualLandingEstimateEnabled = false;

        Assert.Equal(TimeSpan.FromMilliseconds(6), original.JumpInterval);
        Assert.Equal(StraightComboControlMode.MemoryFeedback, original.StraightComboControlMode);
        Assert.Equal(1.35d, original.StraightComboSensitivity);
        Assert.True(original.UseVisualLandingEstimate);
        Assert.Equal(2, fixture.Store.Current.BunnyHopComboProfiles.Count);
        Assert.Equal(2, fixture.Store.Current.BunnyHopComboProfiles
            .Select(profile => profile.ActivationKey)
            .Distinct()
            .Count());
    }

    [Fact]
    public void SelectingAThenBThenA_DoesNotMixCadenceControlSensitivityOrTerrain()
    {
        var profileA = CreateProfile(
            "A legacy",
            BunnyHopActivationKey.Mouse4,
            cadenceMilliseconds: 6,
            StraightComboControlMode.PredictedTrajectory,
            sensitivity: 1.1d,
            trajectory: BunnyHopComboTrajectoryKind.Tight,
            terrain: false);
        var profileB = CreateProfile(
            "B adaptive",
            BunnyHopActivationKey.Mouse5,
            cadenceMilliseconds: 8,
            StraightComboControlMode.MemoryFeedback,
            sensitivity: 1.45d,
            trajectory: BunnyHopComboTrajectoryKind.Momentum,
            terrain: true);
        profileB.UseSideObstacleAvoidance = true;
        profileB.UseLowHeadroomAvoidance = true;
        var fixture = new ViewModelFixture(CreateSettings(profileA, profileB, selectedId: profileA.Id));
        var viewModel = fixture.ViewModel;
        var itemA = viewModel.ComboProfiles.Single(item => item.Id == profileA.Id);
        var itemB = viewModel.ComboProfiles.Single(item => item.Id == profileB.Id);

        AssertEditorMatches(viewModel, profileA);
        viewModel.SelectedComboProfile = itemB;
        AssertEditorMatches(viewModel, profileB);

        viewModel.SelectedCadence = viewModel.CadenceOptions.Single(option =>
            option.Interval == TimeSpan.FromMilliseconds(12));
        viewModel.SelectedStraightComboControl = viewModel.StraightComboControlOptions.Single(option =>
            option.Mode == StraightComboControlMode.PredictedTrajectory);
        viewModel.StraightComboSensitivity = 2.2d;
        viewModel.StraightComboSensitivityConfirmed = true;
        viewModel.VisualLandingEstimateEnabled = false;
        viewModel.SideObstacleAvoidanceEnabled = false;
        viewModel.LowHeadroomAvoidanceEnabled = false;

        viewModel.SelectedComboProfile = itemA;
        AssertEditorMatches(viewModel, profileA);
        viewModel.SelectedComboProfile = itemB;
        Assert.Equal(TimeSpan.FromMilliseconds(12), viewModel.SelectedCadence.Interval);
        Assert.Equal(StraightComboControlMode.PredictedTrajectory, viewModel.SelectedStraightComboControl.Mode);
        Assert.Equal(2.2d, viewModel.StraightComboSensitivity);
        Assert.True(viewModel.StraightComboSensitivityConfirmed);
        Assert.False(viewModel.VisualLandingEstimateEnabled);
        Assert.False(viewModel.SideObstacleAvoidanceEnabled);
        Assert.False(viewModel.LowHeadroomAvoidanceEnabled);
    }

    [Fact]
    public void DuplicateKey_IsFilteredAndSetterFailsClosedWithoutChangingStoredKey()
    {
        var profileA = CreateProfile("A", BunnyHopActivationKey.Mouse4);
        var profileB = CreateProfile("B", BunnyHopActivationKey.Mouse5);
        var fixture = new ViewModelFixture(CreateSettings(profileA, profileB, selectedId: profileA.Id));
        var viewModel = fixture.ViewModel;

        Assert.Contains(viewModel.AvailableActivationKeyOptions, option => option.Key == BunnyHopActivationKey.Mouse4);
        Assert.DoesNotContain(viewModel.AvailableActivationKeyOptions, option => option.Key == BunnyHopActivationKey.Mouse5);

        viewModel.SelectedActivationKey = viewModel.ActivationKeyOptions.Single(option =>
            option.Key == BunnyHopActivationKey.Mouse5);

        Assert.Equal(BunnyHopActivationKey.Mouse4, profileA.ActivationKey);
        Assert.Equal(BunnyHopActivationKey.Mouse4, viewModel.SelectedActivationKey.Key);
        Assert.False(viewModel.LastOperationSucceeded);
        Assert.Contains("đã thuộc profile", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, fixture.Store.Current.BunnyHopComboProfiles
            .Select(profile => profile.ActivationKey)
            .Distinct()
            .Count());
    }

    [Fact]
    public void UnassignedOverflowProfile_DuplicateSetterDoesNotThrowOrCreateDuplicate()
    {
        var keys = new[]
        {
            BunnyHopActivationKey.MiddleMouse,
            BunnyHopActivationKey.Mouse4,
            BunnyHopActivationKey.Mouse5,
            BunnyHopActivationKey.LeftAlt,
            BunnyHopActivationKey.LeftShift,
            BunnyHopActivationKey.C,
            BunnyHopActivationKey.V,
            BunnyHopActivationKey.X,
        };
        var profiles = keys.Select((key, index) => CreateProfile($"P{index + 1}", key)).ToList();
        var overflow = CreateProfile("Overflow", BunnyHopActivationKey.Mouse4);
        overflow.ActivationKey = null;
        profiles.Add(overflow);
        var fixture = new ViewModelFixture(CreateSettings([.. profiles], selectedId: overflow.Id));
        var viewModel = fixture.ViewModel;

        Assert.Empty(viewModel.AvailableActivationKeyOptions);
        Assert.Equal(BunnyHopActivationKey.Mouse4, viewModel.SelectedActivationKey.Key);
        viewModel.SelectedActivationKey = viewModel.ActivationKeyOptions.Single(option =>
            option.Key == BunnyHopActivationKey.Mouse5);

        Assert.Null(overflow.ActivationKey);
        Assert.False(viewModel.LastOperationSucceeded);
        Assert.False(viewModel.StartCommand.CanExecute(null));
        Assert.Equal(8, fixture.Store.Current.BunnyHopComboProfiles
            .Where(profile => profile.ActivationKey is not null)
            .Select(profile => profile.ActivationKey)
            .Distinct()
            .Count());
    }

    [Fact]
    public void SensitivityChange_RevokesConfirmationOnlyForSelectedProfile()
    {
        var profileA = CreateProfile("A", BunnyHopActivationKey.Mouse4, sensitivity: 1.1d);
        var profileB = CreateProfile("B", BunnyHopActivationKey.Mouse5, sensitivity: 1.7d);
        var fixture = new ViewModelFixture(CreateSettings(profileA, profileB, selectedId: profileA.Id));
        var viewModel = fixture.ViewModel;

        Assert.True(profileA.StraightComboSensitivityConfirmed);
        Assert.True(profileB.StraightComboSensitivityConfirmed);

        viewModel.StraightComboSensitivity = 1.25d;

        Assert.Equal(1.25d, profileA.StraightComboSensitivity);
        Assert.False(profileA.StraightComboSensitivityConfirmed);
        Assert.Equal(1.7d, profileB.StraightComboSensitivity);
        Assert.True(profileB.StraightComboSensitivityConfirmed);
        Assert.False(viewModel.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task Start_SnapshotsEveryProfileThroughSupervisorAndNeverCallsLeafDirectly()
    {
        var profileA = CreateProfile(
            "A",
            BunnyHopActivationKey.Mouse4,
            cadenceMilliseconds: 6,
            StraightComboControlMode.PredictedTrajectory,
            sensitivity: 1.2d);
        var profileB = CreateProfile(
            "B",
            BunnyHopActivationKey.Mouse5,
            cadenceMilliseconds: 12,
            StraightComboControlMode.MemoryFeedback,
            sensitivity: 1.8d,
            terrain: true);
        profileB.UseSideObstacleAvoidance = true;
        var fixture = new ViewModelFixture(CreateSettings(profileA, profileB));

        await fixture.ViewModel.StartCommand.ExecuteAsync(null);

        Assert.Equal(1, fixture.ProfileEngine.CallCount);
        Assert.Equal(0, fixture.LeafEngine.CallCount);
        var session = Assert.IsType<BunnyHopProfileSessionOptions>(fixture.ProfileEngine.LastOptions);
        Assert.Equal(TimeSpan.FromMilliseconds(2), session.PollInterval);
        Assert.Equal(TimeSpan.FromMilliseconds(250), session.ProgressInterval);
        Assert.True(session.RequireCs2Foreground);
        Assert.Collection(
            session.Profiles,
            actual =>
            {
                Assert.Equal(profileA.Id, actual.Id);
                Assert.Equal(TimeSpan.FromMilliseconds(6), actual.JumpInterval);
                Assert.Equal(StraightComboControlMode.PredictedTrajectory, actual.StraightComboControlMode);
            },
            actual =>
            {
                Assert.Equal(profileB.Id, actual.Id);
                Assert.Equal(TimeSpan.FromMilliseconds(12), actual.JumpInterval);
                Assert.Equal(StraightComboControlMode.MemoryFeedback, actual.StraightComboControlMode);
                Assert.True(actual.UseVisualLandingEstimate);
                Assert.True(actual.UseSideObstacleAvoidance);
            });

        // BunnyHopComboProfile là contract chuyên Auto Combo; Core test riêng kiểm chứng
        // mỗi profile materialize thành AutomaticStraightLine trước khi gọi leaf engine.
        Assert.All(session.Profiles, profile => Assert.IsType<BunnyHopComboProfile>(profile));
    }

    [Theory]
    [InlineData("activation")]
    [InlineData("cadence")]
    [InlineData("trajectory")]
    [InlineData("control")]
    public async Task TransientNullEditorSelection_IsRecoveredAndProfileListenerStillStarts(
        string selection)
    {
        var profile = CreateProfile(
            "Adaptive",
            BunnyHopActivationKey.Mouse4,
            cadenceMilliseconds: 12,
            StraightComboControlMode.MemoryFeedback,
            sensitivity: 1.4d,
            trajectory: BunnyHopComboTrajectoryKind.Momentum,
            terrain: true);
        var fixture = new ViewModelFixture(CreateSettings(profile));
        var viewModel = fixture.ViewModel;

        var selectionException = Record.Exception(() =>
        {
            switch (selection)
            {
                case "activation":
                    viewModel.SelectedActivationKey = null!;
                    break;
                case "cadence":
                    viewModel.SelectedCadence = null!;
                    break;
                case "trajectory":
                    viewModel.SelectedStraightComboProfile = null!;
                    break;
                case "control":
                    viewModel.SelectedStraightComboControl = null!;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(selection), selection, null);
            }
        });

        Assert.Null(selectionException);
        Assert.Equal(profile.ActivationKey, viewModel.SelectedActivationKey.Key);
        Assert.Equal(profile.JumpInterval, viewModel.SelectedCadence.Interval);
        Assert.Equal(
            (int)profile.TrajectoryKind,
            (int)viewModel.SelectedStraightComboProfile.Kind);
        Assert.Equal(profile.StraightComboControlMode, viewModel.SelectedStraightComboControl.Mode);

        var startException = await Record.ExceptionAsync(
            () => viewModel.StartCommand.ExecuteAsync(null));

        Assert.Null(startException);
        Assert.Equal(1, fixture.ProfileEngine.CallCount);
        Assert.Equal(0, fixture.LeafEngine.CallCount);
    }

    [Fact]
    public async Task Start_WhenPreflightSaveThrows_ContainsFailureCleansUpAndCanRetry()
    {
        var profile = CreateProfile("A", BunnyHopActivationKey.Mouse4);
        var fixture = new ViewModelFixture(CreateSettings(profile));
        var viewModel = fixture.ViewModel;
        fixture.Store.NextSaveException = new NullReferenceException("profile-save-test");

        var firstException = await Record.ExceptionAsync(
            () => viewModel.StartCommand.ExecuteAsync(null));

        Assert.Null(firstException);
        Assert.Equal(BunnyHopPhase.Failed, viewModel.Phase);
        Assert.False(viewModel.IsRunning);
        Assert.False(viewModel.StopCommand.CanExecute(null));
        Assert.True(viewModel.StartCommand.CanExecute(null));
        Assert.Equal(0, fixture.ProfileEngine.CallCount);
        Assert.Contains("profile-save-test", viewModel.StatusMessage);

        var retryException = await Record.ExceptionAsync(
            () => viewModel.StartCommand.ExecuteAsync(null));

        Assert.Null(retryException);
        Assert.Equal(1, fixture.ProfileEngine.CallCount);
        Assert.Equal(BunnyHopPhase.Stopped, viewModel.Phase);
        Assert.False(viewModel.IsRunning);
    }

    [Fact]
    public async Task ProfileUpdate_NullDiagnosticStrings_AreNormalizedToEmpty()
    {
        var profile = CreateProfile("Monitor", BunnyHopActivationKey.Mouse4);
        var fixture = new ViewModelFixture(CreateSettings(profile));
        fixture.ProfileEngine.UpdateToReport = new BunnyHopUpdate
        {
            Phase = BunnyHopPhase.Ready,
            ConfiguredProfileCount = 1,
            IsMemoryTelemetryMonitorActive = true,
            MemoryVelocityX = 123.5d,
            MemoryFilterStatus = null!,
            MemoryControllerStatus = null!,
            MapGeometryDiagnosticCode = null!,
            CurrentMapName = null!,
        };
        fixture.ProfileEngine.HoldOpen = true;

        var session = fixture.ViewModel.StartCommand.ExecuteAsync(null);
        try
        {
            Assert.True(SpinWait.SpinUntil(
                () => fixture.ViewModel.MemoryVelocityX == 123.5d,
                TimeSpan.FromSeconds(2)));

            Assert.Equal(string.Empty, fixture.ViewModel.MemoryFilterStatus);
            Assert.Equal(string.Empty, fixture.ViewModel.MemoryControllerStatus);
            Assert.Equal(string.Empty, fixture.ViewModel.MapGeometryDiagnosticCode);
            Assert.Equal(string.Empty, fixture.ViewModel.CurrentMapName);

            var overlay = fixture.ViewModel.BuildOverlayUpdate();
            Assert.Equal(string.Empty, overlay.MemoryFilterStatus);
            Assert.Equal(string.Empty, overlay.MemoryControllerStatus);
            Assert.Equal(string.Empty, overlay.MapGeometryDiagnosticCode);
            Assert.Equal(string.Empty, overlay.CurrentMapName);
        }
        finally
        {
            fixture.ProfileEngine.Complete();
            await session;
        }
    }

    [Fact]
    public async Task Overlay_UsesRuntimeActiveProfileInsteadOfEditorSelection()
    {
        var profileA = CreateProfile(
            "Editor A",
            BunnyHopActivationKey.Mouse4,
            cadenceMilliseconds: 6,
            StraightComboControlMode.PredictedTrajectory,
            sensitivity: 1.05d,
            terrain: false);
        var profileB = CreateProfile(
            "Runtime B",
            BunnyHopActivationKey.Mouse5,
            cadenceMilliseconds: 12,
            StraightComboControlMode.MemoryFeedback,
            sensitivity: 1.85d,
            trajectory: BunnyHopComboTrajectoryKind.Momentum,
            terrain: true);
        profileB.StraightComboMouseSteeringEnabled = true;
        profileB.UseSideObstacleAvoidance = true;
        profileB.UseLowHeadroomAvoidance = true;
        var fixture = new ViewModelFixture(CreateSettings(profileA, profileB, selectedId: profileA.Id));
        fixture.ProfileEngine.UpdateToReport = new BunnyHopUpdate
        {
            Phase = BunnyHopPhase.Active,
            ActiveProfileId = profileB.Id,
            ActiveProfileName = profileB.Name,
            ActiveProfileActivationKey = profileB.ActivationKey,
            ConfiguredProfileCount = 2,
            ProfileSwitchSequence = 7,
            IsActivationKeyDown = true,
            IsCs2Foreground = true,
            StrafeMode = BunnyHopStrafeMode.AutomaticStraightLine,
            StraightComboPhase = StraightComboPhase.LeftArc,
            StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
            IsVisualLandingSupported = true,
        };
        fixture.ProfileEngine.HoldOpen = true;

        var session = fixture.ViewModel.StartCommand.ExecuteAsync(null);
        try
        {
            Assert.True(SpinWait.SpinUntil(
                () => fixture.ViewModel.ActiveComboProfileId == profileB.Id,
                TimeSpan.FromSeconds(2)));

            var overlay = fixture.ViewModel.BuildOverlayUpdate();
            Assert.Equal(profileA.Id, fixture.ViewModel.SelectedComboProfile?.Id);
            Assert.Equal(profileB.Id, overlay.ActiveProfileId);
            Assert.Equal("Runtime B", overlay.ActiveProfileName);
            Assert.Equal("Mouse 5", overlay.ActiveActivationKeyName);
            Assert.Equal(2, overlay.ConfiguredProfileCount);
            Assert.Equal(7, overlay.ProfileSwitchSequence);
            Assert.True(overlay.AutoComboEnabled);
            Assert.Equal(12d, overlay.CadenceMilliseconds);
            Assert.Equal(StraightComboControlMode.MemoryFeedback, overlay.AutoComboControlMode);
            Assert.Equal(1.85d, overlay.AutoComboSensitivity);
            Assert.True(overlay.PhysicalSteeringEnabled);
            Assert.True(overlay.LandingObservationEnabled);
            Assert.True(overlay.SideObstacleAvoidanceEnabled);
            Assert.True(overlay.LowHeadroomAvoidanceEnabled);
        }
        finally
        {
            fixture.ProfileEngine.Complete();
            await session;
        }
    }

    [Fact]
    public async Task Overlay_ForwardsAlwaysOnMonitorVelocityAndHeadingTelemetry()
    {
        var profile = CreateProfile("Monitor", BunnyHopActivationKey.Mouse4);
        var fixture = new ViewModelFixture(CreateSettings(profile));
        fixture.ProfileEngine.UpdateToReport = new BunnyHopUpdate
        {
            Phase = BunnyHopPhase.Ready,
            ConfiguredProfileCount = 1,
            IsCs2Foreground = true,
            IsMemoryTelemetryMonitorActive = true,
            IsMemoryTelemetryValid = true,
            MemoryHorizontalSpeed = 321.5d,
            MemoryVelocityX = 287.25d,
            MemoryVelocityY = -144.75d,
            MemoryVerticalVelocity = 18.5d,
            MemoryViewYawDegrees = 92.25d,
            MemoryVelocityHeadingDegrees = 78.5d,
            MemoryHeadingErrorDegrees = -13.75d,
            MemoryTelemetryConfidence = 0.93d,
            MemoryTickConfidence = 0.88d,
            IsVisualLandingSupported = true,
        };
        fixture.ProfileEngine.HoldOpen = true;

        var session = fixture.ViewModel.StartCommand.ExecuteAsync(null);
        try
        {
            Assert.True(SpinWait.SpinUntil(
                () => fixture.ViewModel.MemoryVelocityX == 287.25d,
                TimeSpan.FromSeconds(2)));

            var overlay = fixture.ViewModel.BuildOverlayUpdate();
            Assert.True(overlay.IsMemoryTelemetryMonitorActive);
            Assert.True(overlay.IsMemoryTelemetryValid);
            Assert.Equal(321.5d, overlay.MemoryHorizontalSpeed);
            Assert.Equal(287.25d, overlay.MemoryVelocityX);
            Assert.Equal(-144.75d, overlay.MemoryVelocityY);
            Assert.Equal(18.5d, overlay.MemoryVerticalVelocity);
            Assert.Equal(92.25d, overlay.MemoryViewYawDegrees);
            Assert.Equal(78.5d, overlay.MemoryVelocityHeadingDegrees);
            Assert.Equal(-13.75d, overlay.MemoryHeadingErrorDegrees);
            Assert.Equal(0.93d, overlay.MemoryTelemetryConfidence);
            Assert.Equal(0.88d, overlay.MemoryTickConfidence);
        }
        finally
        {
            fixture.ProfileEngine.Complete();
            await session;
        }
    }

    [Fact]
    public void Delete_PersistsProfilesAndMovesSelectedIdThenAllowsIntentionalEmptyState()
    {
        var profileA = CreateProfile("A", BunnyHopActivationKey.Mouse4);
        var profileB = CreateProfile("B", BunnyHopActivationKey.Mouse5);
        var fixture = new ViewModelFixture(CreateSettings(profileA, profileB, selectedId: profileB.Id));
        var viewModel = fixture.ViewModel;
        fixture.Store.ResetSaveCount();

        viewModel.DeleteProfileCommand.Execute(null);

        Assert.Single(viewModel.ComboProfiles);
        Assert.Equal(profileA.Id, viewModel.SelectedComboProfile?.Id);
        Assert.Single(fixture.Store.Current.BunnyHopComboProfiles);
        Assert.Equal(profileA.Id, fixture.Store.Current.SelectedBunnyHopComboProfileId);
        Assert.True(fixture.Store.SaveCount > 0);

        viewModel.DeleteProfileCommand.Execute(null);

        Assert.Empty(viewModel.ComboProfiles);
        Assert.Null(viewModel.SelectedComboProfile);
        Assert.Empty(fixture.Store.Current.BunnyHopComboProfiles);
        Assert.Null(fixture.Store.Current.SelectedBunnyHopComboProfileId);
        Assert.False(viewModel.StartCommand.CanExecute(null));
    }

    [Fact]
    public void OverlayGlobalSetting_PersistsAndRestoresIndependentlyOfProfiles()
    {
        var profile = CreateProfile("A", BunnyHopActivationKey.Mouse4);
        var settings = CreateSettings(profile);
        var fixture = new ViewModelFixture(settings);
        fixture.Store.ResetSaveCount();

        fixture.ViewModel.BunnyHopOverlayEnabled = true;

        Assert.True(settings.BunnyHopOverlayEnabled);
        Assert.True(fixture.Store.Current.BunnyHopOverlayEnabled);
        Assert.True(fixture.Store.SaveCount > 0);

        var reloaded = new ViewModelFixture(settings);
        Assert.True(reloaded.ViewModel.BunnyHopOverlayEnabled);
        reloaded.ViewModel.BunnyHopOverlayEnabled = false;
        Assert.False(settings.BunnyHopOverlayEnabled);
    }

    [Fact]
    public void SaveProfile_WritesSettingsAndTimestampedBackupThenClearsPendingFlag()
    {
        var profile = CreateProfile("A", BunnyHopActivationKey.Mouse4, cadenceMilliseconds: 6);
        var fixture = new ViewModelFixture(CreateSettings(profile));
        var viewModel = fixture.ViewModel;
        viewModel.SelectedProfileName = "Combo dài";
        viewModel.SelectedCadence = Assert.Single(
            viewModel.CadenceOptions,
            option => option.Interval == TimeSpan.FromMilliseconds(12));
        Assert.True(viewModel.HasUnsavedProfileChanges);
        fixture.Store.ResetSaveCount();

        Assert.True(viewModel.SaveProfileCommand.CanExecute(null));
        viewModel.SaveProfileCommand.Execute(null);

        Assert.Equal(1, fixture.Store.BackupCount);
        Assert.True(fixture.Store.SaveCount > 0);
        Assert.False(viewModel.HasUnsavedProfileChanges);
        Assert.Contains("settings-20260825-120000.json", viewModel.ProfileSaveStatus);
        Assert.True(viewModel.LastOperationSucceeded);

        // Bản sao lưu phải chứa đúng config vừa chỉnh, không phải trạng thái trước khi sửa.
        var backedUp = Assert.Single(Assert.IsType<AppSettings>(fixture.Store.LastBackup).BunnyHopComboProfiles);
        Assert.Equal("Combo dài", backedUp.Name);
        Assert.Equal(TimeSpan.FromMilliseconds(12), backedUp.JumpInterval);
    }

    [Fact]
    public void ConfigChangeAfterSave_MarksProfileAsPendingBackupAgain()
    {
        var profile = CreateProfile("A", BunnyHopActivationKey.Mouse4);
        var fixture = new ViewModelFixture(CreateSettings(profile));
        var viewModel = fixture.ViewModel;
        viewModel.SaveProfileCommand.Execute(null);
        Assert.False(viewModel.HasUnsavedProfileChanges);

        viewModel.StraightComboSensitivity = 1.6d;

        Assert.True(viewModel.HasUnsavedProfileChanges);
        Assert.Equal(1, fixture.Store.BackupCount);
    }

    [Fact]
    public void SaveProfile_WhenBackupFails_KeepsPendingFlagAndReportsFailure()
    {
        var profile = CreateProfile("A", BunnyHopActivationKey.Mouse4);
        var fixture = new ViewModelFixture(CreateSettings(profile));
        var viewModel = fixture.ViewModel;
        fixture.Store.BackupFileName = null;
        viewModel.SelectedProfileName = "Combo ngắn";

        viewModel.SaveProfileCommand.Execute(null);

        Assert.Equal(1, fixture.Store.BackupCount);
        Assert.True(viewModel.HasUnsavedProfileChanges);
        Assert.False(viewModel.LastOperationSucceeded);
        Assert.Contains("KHÔNG tạo được bản sao lưu", viewModel.ProfileSaveStatus);

        // Config vẫn phải nằm trong settings.json dù bản sao lưu hỏng.
        Assert.Equal(
            "Combo ngắn",
            Assert.Single(fixture.Store.Current.BunnyHopComboProfiles).Name);
    }

    [Fact]
    public async Task SaveProfile_IsAvailableWhileProfileSetIsRunning()
    {
        var profile = CreateProfile("A", BunnyHopActivationKey.Mouse4);
        var fixture = new ViewModelFixture(CreateSettings(profile));
        var viewModel = fixture.ViewModel;
        fixture.ProfileEngine.HoldOpen = true;

        var session = viewModel.StartCommand.ExecuteAsync(null);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => viewModel.IsRunning, TimeSpan.FromSeconds(2)));

            // Xóa/thêm profile bị khóa khi đang chạy, nhưng sao lưu thì không đụng vòng lặp input.
            Assert.False(viewModel.CanDeleteProfile);
            Assert.True(viewModel.CanSaveProfile);
            Assert.True(viewModel.SaveProfileCommand.CanExecute(null));

            viewModel.SaveProfileCommand.Execute(null);

            Assert.Equal(1, fixture.Store.BackupCount);
        }
        finally
        {
            fixture.ProfileEngine.Complete();
            await session;
        }
    }

    [Fact]
    public void SaveProfile_WithoutAnyProfile_IsDisabled()
    {
        var fixture = new ViewModelFixture(new AppSettings());

        Assert.False(fixture.ViewModel.CanSaveProfile);
        Assert.False(fixture.ViewModel.SaveProfileCommand.CanExecute(null));
        Assert.Equal(0, fixture.Store.BackupCount);
    }

    private static AppSettings CreateSettings(
        BunnyHopComboProfileSettings profile,
        Guid? selectedId = null) => CreateSettings([profile], selectedId ?? profile.Id);

    private static AppSettings CreateSettings(
        BunnyHopComboProfileSettings first,
        BunnyHopComboProfileSettings second,
        Guid? selectedId = null) => CreateSettings([first, second], selectedId ?? first.Id);

    private static AppSettings CreateSettings(
        IReadOnlyList<BunnyHopComboProfileSettings> profiles,
        Guid? selectedId = null) => new()
    {
        BunnyHopProfilesSchemaVersion = AppSettings.CurrentBunnyHopProfilesSchemaVersion,
        BunnyHopComboProfiles = [.. profiles],
        SelectedBunnyHopComboProfileId = selectedId,
    };

    private static BunnyHopComboProfileSettings CreateProfile(
        string name,
        BunnyHopActivationKey key,
        int cadenceMilliseconds = 8,
        StraightComboControlMode controlMode = StraightComboControlMode.PredictedTrajectory,
        double sensitivity = 1d,
        BunnyHopComboTrajectoryKind trajectory = BunnyHopComboTrajectoryKind.Smooth,
        bool terrain = false) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        ActivationKey = key,
        JumpInterval = TimeSpan.FromMilliseconds(cadenceMilliseconds),
        TrajectoryKind = trajectory,
        StraightComboControlMode = controlMode,
        StraightComboSensitivity = sensitivity,
        StraightComboSensitivityConfirmed = true,
        StraightComboDirectionHold = trajectory switch
        {
            BunnyHopComboTrajectoryKind.Tight => TimeSpan.FromMilliseconds(256),
            BunnyHopComboTrajectoryKind.Momentum => TimeSpan.FromMilliseconds(320),
            _ => TimeSpan.FromMilliseconds(384),
        },
        UseVisualLandingEstimate = terrain,
    };

    private static void AssertEditorMatches(
        BunnyHopViewModel viewModel,
        BunnyHopComboProfileSettings profile)
    {
        Assert.Equal(profile.Id, viewModel.SelectedComboProfile?.Id);
        Assert.Equal(profile.ActivationKey, viewModel.SelectedActivationKey.Key);
        Assert.Equal(profile.JumpInterval, viewModel.SelectedCadence.Interval);
        Assert.Equal(profile.StraightComboControlMode, viewModel.SelectedStraightComboControl.Mode);
        Assert.Equal(profile.StraightComboSensitivity, viewModel.StraightComboSensitivity);
        Assert.Equal(profile.StraightComboSensitivityConfirmed, viewModel.StraightComboSensitivityConfirmed);
        Assert.Equal(profile.UseVisualLandingEstimate, viewModel.VisualLandingEstimateEnabled);
        Assert.Equal(profile.UseSideObstacleAvoidance, viewModel.SideObstacleAvoidanceEnabled);
        Assert.Equal(profile.UseLowHeadroomAvoidance, viewModel.LowHeadroomAvoidanceEnabled);
    }

    private sealed class ViewModelFixture
    {
        internal ViewModelFixture(AppSettings settings)
        {
            Store = new RecordingSettingsStore(settings);
            LeafEngine = new RecordingLeafEngine();
            ProfileEngine = new RecordingProfileEngine();
            Overlay = new RecordingOverlayService();
            ViewModel = new BunnyHopViewModel(
                LeafEngine,
                ProfileEngine,
                Overlay,
                Store,
                settings);
        }

        internal RecordingSettingsStore Store { get; }

        internal RecordingLeafEngine LeafEngine { get; }

        internal RecordingProfileEngine ProfileEngine { get; }

        internal RecordingOverlayService Overlay { get; }

        internal BunnyHopViewModel ViewModel { get; }
    }

    private sealed class RecordingSettingsStore(AppSettings settings) : IAppSettingsStore
    {
        internal AppSettings Current { get; private set; } = settings;

        internal int SaveCount { get; private set; }

        internal int BackupCount { get; private set; }

        /// <summary>Đặt null để mô phỏng ổ đĩa không ghi được bản sao lưu.</summary>
        internal string? BackupFileName { get; set; } = "settings-20260825-120000.json";

        /// <summary>Lỗi một lần kế tiếp để kiểm chứng command không làm văng Dispatcher.</summary>
        internal Exception? NextSaveException { get; set; }

        internal AppSettings? LastBackup { get; private set; }

        public AppSettings Load() => Current;

        public void Save(AppSettings value)
        {
            if (NextSaveException is { } exception)
            {
                NextSaveException = null;
                throw exception;
            }

            _ = BunnyHopProfileSettingsNormalizer.Normalize(value);
            Current = value;
            SaveCount++;
        }

        public string? SaveBackup(AppSettings value)
        {
            _ = BunnyHopProfileSettingsNormalizer.Normalize(value);
            BackupCount++;
            LastBackup = value;
            return BackupFileName;
        }

        internal void ResetSaveCount() => SaveCount = 0;
    }

    private sealed class RecordingLeafEngine : IBunnyHopEngine
    {
        internal int CallCount { get; private set; }

        public Task<BunnyHopOutcome> RunAsync(
            BunnyHopOptions options,
            IProgress<BunnyHopUpdate> progress,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(BunnyHopOutcome.Stopped);
        }
    }

    private sealed class RecordingProfileEngine : IBunnyHopProfileEngine
    {
        private TaskCompletionSource<BunnyHopOutcome>? _completion;

        internal int CallCount { get; private set; }

        internal BunnyHopProfileSessionOptions? LastOptions { get; private set; }

        internal BunnyHopUpdate? UpdateToReport { get; set; }

        internal bool HoldOpen { get; set; }

        public async Task<BunnyHopOutcome> RunAsync(
            BunnyHopProfileSessionOptions options,
            IProgress<BunnyHopUpdate> progress,
            CancellationToken cancellationToken)
        {
            CallCount++;
            LastOptions = options;
            if (UpdateToReport is not null)
            {
                progress.Report(UpdateToReport);
            }

            if (HoldOpen)
            {
                _completion = new TaskCompletionSource<BunnyHopOutcome>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                return await _completion.Task.WaitAsync(cancellationToken);
            }

            return BunnyHopOutcome.Stopped;
        }

        internal void Complete() => _completion?.TrySetResult(BunnyHopOutcome.Stopped);
    }

    private sealed class RecordingOverlayService : IBunnyHopOverlayService
    {
        internal BunnyHopOverlayUpdate? LastUpdate { get; private set; }

        public void Publish(BunnyHopOverlayUpdate update) => LastUpdate = update;

        public void Hide()
        {
        }
    }
}
