using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;
using CS2Utility.Core.Services.BunnyHop;
using CS2Utility.Services;
using CS2Utility.ViewModels;
using Xunit;

namespace CS2Utility.Tests;

public sealed class BunnyHopViewModelTests
{
    [Fact]
    public async Task Overlay_DefaultsOffPublishesSelectedConfigurationAndCleansUp()
    {
        var overlay = new RecordingOverlayService();
        var viewModel = new BunnyHopViewModel(new RecordingEngine(), overlay)
        {
            AutoStraightComboEnabled = true,
            StraightComboMouseSteeringEnabled = true,
            VisualLandingEstimateEnabled = true,
            IsCs2Foreground = true,
            IsMemoryTelemetryValid = true,
            IsMemoryFeedbackActive = true,
            MemoryFeedbackState = MemoryFeedbackState.Active,
            MemoryFilterStatus = "Ready",
            MemoryControllerStatus = "Applied",
            MemoryHorizontalSpeed = 318.5d,
            MemoryTelemetryConfidence = 0.9d,
            IsMemoryTickSynchronized = true,
            IsVisualLandingSupported = true,
            IsVisualLandingSignalValid = true,
            VisualLandingState = VisualLandingState.ContactLikely,
            VisualConfidence = 0.94d,
            AdaptiveJumpCount = 2,
        };
        viewModel.SelectedStraightComboControl = Assert.Single(
            viewModel.StraightComboControlOptions,
            static option => option.Mode == StraightComboControlMode.MemoryFeedback);

        Assert.False(viewModel.BunnyHopOverlayEnabled);

        viewModel.BunnyHopOverlayEnabled = true;
        viewModel.IsRunning = true;

        var running = Assert.IsType<BunnyHopOverlayUpdate>(overlay.LastUpdate);
        Assert.True(running.IsEnabled);
        Assert.True(running.IsRunning);
        Assert.True(running.IsCs2Foreground);
        Assert.True(running.AutoComboEnabled);
        Assert.Equal(StraightComboControlMode.MemoryFeedback, running.AutoComboControlMode);
        Assert.True(running.PhysicalSteeringEnabled);
        Assert.True(running.LandingObservationEnabled);
        Assert.True(running.IsVisualLandingSupported);
        Assert.True(running.IsVisualLandingSignalValid);
        Assert.Equal(VisualLandingState.ContactLikely, running.VisualLandingState);
        Assert.Equal(0.94d, running.VisualLandingConfidence);
        Assert.Equal(2, running.AdaptiveJumpCount);
        Assert.True(running.IsMemoryTelemetryValid);
        Assert.True(running.IsMemoryFeedbackActive);
        Assert.Equal(MemoryFeedbackState.Active, running.MemoryFeedbackState);
        Assert.Equal("Ready", running.MemoryFilterStatus);
        Assert.Equal("Applied", running.MemoryControllerStatus);
        Assert.Equal(318.5d, running.MemoryHorizontalSpeed);
        Assert.Equal(0.9d, running.MemoryTelemetryConfidence);
        Assert.True(running.IsMemoryTickSynchronized);
        Assert.True(running.StatusTimestamp > 0);

        viewModel.IsRunning = false;
        Assert.False(Assert.IsType<BunnyHopOverlayUpdate>(overlay.LastUpdate).IsRunning);

        await viewModel.ShutdownAsync();
        Assert.Equal(1, overlay.HideCount);
    }

    [Fact]
    public void MovementModes_AreMutuallyExclusiveInBothDirections()
    {
        var viewModel = new BunnyHopViewModel(new RecordingEngine());

        viewModel.AutoStrafeEnabled = true;
        viewModel.AutoStraightComboEnabled = true;

        Assert.True(viewModel.AutoStraightComboEnabled);
        Assert.False(viewModel.AutoStrafeEnabled);

        viewModel.StraightComboMouseSteeringEnabled = true;

        Assert.True(viewModel.AutoStraightComboEnabled);
        Assert.True(viewModel.StraightComboMouseSteeringEnabled);
        Assert.False(viewModel.AutoStrafeEnabled);

        viewModel.AutoStrafeEnabled = true;

        Assert.True(viewModel.AutoStrafeEnabled);
        Assert.False(viewModel.AutoStraightComboEnabled);
        Assert.False(viewModel.CanConfigureStraightComboMouseSteering);
    }

    [Fact]
    public void TerrainAvoidanceChildren_DefaultOffAndRequireParentAutoComboIdle()
    {
        var viewModel = new BunnyHopViewModel(new RecordingEngine());

        Assert.False(viewModel.SideObstacleAvoidanceEnabled);
        Assert.False(viewModel.LowHeadroomAvoidanceEnabled);
        Assert.False(viewModel.ShowTerrainAvoidanceOptions);
        Assert.False(viewModel.CanConfigureTerrainAvoidance);

        viewModel.VisualLandingEstimateEnabled = true;

        Assert.True(viewModel.ShowTerrainAvoidanceOptions);
        Assert.False(viewModel.CanConfigureTerrainAvoidance);

        viewModel.AutoStraightComboEnabled = true;

        Assert.True(viewModel.CanConfigureTerrainAvoidance);
        viewModel.SideObstacleAvoidanceEnabled = true;
        viewModel.LowHeadroomAvoidanceEnabled = true;
        Assert.True(viewModel.EffectiveSideObstacleAvoidanceEnabled);
        Assert.True(viewModel.EffectiveLowHeadroomAvoidanceEnabled);
        Assert.Contains("READ WAIT", viewModel.SideObstacleAvoidanceStatus);
        Assert.Contains("READ WAIT", viewModel.LowHeadroomAvoidanceStatus);

        viewModel.IsRunning = true;

        Assert.False(viewModel.CanConfigureTerrainAvoidance);

        viewModel.VisualLandingEstimateEnabled = false;

        Assert.False(viewModel.ShowTerrainAvoidanceOptions);
        Assert.False(viewModel.EffectiveSideObstacleAvoidanceEnabled);
        Assert.False(viewModel.EffectiveLowHeadroomAvoidanceEnabled);
        Assert.True(viewModel.SideObstacleAvoidanceEnabled);
        Assert.True(viewModel.LowHeadroomAvoidanceEnabled);
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public async Task Start_MasksTerrainAvoidanceUnlessParentAndAutoComboAreEnabled(
        bool parentEnabled,
        bool autoComboEnabled,
        bool expectedEffective)
    {
        var engine = new RecordingEngine();
        var viewModel = new BunnyHopViewModel(engine)
        {
            VisualLandingEstimateEnabled = parentEnabled,
            AutoStraightComboEnabled = autoComboEnabled,
            StraightComboSensitivityConfirmed = autoComboEnabled,
            SideObstacleAvoidanceEnabled = true,
            LowHeadroomAvoidanceEnabled = true,
        };

        await viewModel.StartCommand.ExecuteAsync(null);

        var options = Assert.IsType<BunnyHopOptions>(engine.LastOptions);
        Assert.Equal(expectedEffective, options.UseSideObstacleAvoidance);
        Assert.Equal(expectedEffective, options.UseLowHeadroomAvoidance);
    }

    [Fact]
    public void OverlayUpdate_MapsTerrainGeometryAndEffectiveChildStates()
    {
        var viewModel = new BunnyHopViewModel(new RecordingEngine())
        {
            VisualLandingEstimateEnabled = true,
            AutoStraightComboEnabled = true,
            SideObstacleAvoidanceEnabled = true,
            LowHeadroomAvoidanceEnabled = true,
            IsMapGeometrySupported = true,
            IsMapGeometryValid = true,
            MapGeometryDiagnosticCode = "READY",
            CurrentMapName = "de_nuke",
            LeftObstacleClearance = 48d,
            RightObstacleClearance = 72d,
            ForwardObstacleClearance = 96d,
            OverheadObstacleClearance = 54d,
            SideObstacleAvoidanceState = SideObstacleAvoidanceState.AvoidingLeft,
            LowHeadroomAvoidanceState = LowHeadroomAvoidanceState.HoldingJump,
        };
        viewModel.IsRunning = true;

        var update = viewModel.BuildOverlayUpdate();

        Assert.Equal("AVOID L · đang né sang trái", viewModel.SideObstacleAvoidanceStatus);
        Assert.Equal("LOW HEADROOM · tạm ngắt nhịp Space", viewModel.LowHeadroomAvoidanceStatus);
        Assert.True(update.SideObstacleAvoidanceEnabled);
        Assert.True(update.LowHeadroomAvoidanceEnabled);
        Assert.True(update.IsMapGeometrySupported);
        Assert.True(update.IsMapGeometryValid);
        Assert.Equal("READY", update.MapGeometryDiagnosticCode);
        Assert.Equal("de_nuke", update.CurrentMapName);
        Assert.Equal(48d, update.LeftObstacleClearance);
        Assert.Equal(72d, update.RightObstacleClearance);
        Assert.Equal(96d, update.ForwardObstacleClearance);
        Assert.Equal(54d, update.OverheadObstacleClearance);
        Assert.Equal(SideObstacleAvoidanceState.AvoidingLeft, update.SideObstacleAvoidanceState);
        Assert.Equal(LowHeadroomAvoidanceState.HoldingJump, update.LowHeadroomAvoidanceState);

        viewModel.SideObstacleAvoidanceState = SideObstacleAvoidanceState.AvoidingRight;
        viewModel.LowHeadroomAvoidanceState = LowHeadroomAvoidanceState.AvoidingRight;

        Assert.Equal("AVOID R · đang né sang phải", viewModel.SideObstacleAvoidanceStatus);
        Assert.Equal("LOW HEADROOM · né phải", viewModel.LowHeadroomAvoidanceStatus);
    }

    [Fact]
    public async Task Start_MapsSmoothStraightComboProfileAndSensitivityIntoEngineOptions()
    {
        var engine = new RecordingEngine();
        var viewModel = new BunnyHopViewModel(engine)
        {
            AutoStraightComboEnabled = true,
            StraightComboMouseSteeringEnabled = true,
            StraightComboSensitivity = 1.35d,
            StraightComboSensitivityConfirmed = true,
        };
        var smooth = Assert.Single(
            viewModel.StraightComboProfileOptions,
            static profile => profile.Kind == StraightComboTrajectoryKind.Smooth);
        viewModel.SelectedStraightComboProfile = smooth;

        await viewModel.StartCommand.ExecuteAsync(null);

        var options = Assert.IsType<BunnyHopOptions>(engine.LastOptions);
        Assert.Equal(BunnyHopStrafeMode.AutomaticStraightLine, options.StrafeMode);
        Assert.True(options.StraightComboMouseSteeringEnabled);
        Assert.Equal(1.35d, options.StraightComboSensitivity);
        Assert.Equal(TimeSpan.FromMilliseconds(384), options.StraightComboDirectionHold);
        Assert.Equal(TimeSpan.FromMilliseconds(4), options.StraightComboMouseStepInterval);
        Assert.Equal(64, options.StraightComboMaximumMouseStep);
        Assert.Equal(48d, options.StraightComboMaximumYawDegreesPerSecond);
        Assert.True(options.RequireCs2Foreground);
    }

    [Fact]
    public async Task Start_MasksNestedMouseSteeringWhenStraightComboIsOff()
    {
        var engine = new RecordingEngine();
        var viewModel = new BunnyHopViewModel(engine)
        {
            StraightComboMouseSteeringEnabled = true,
        };

        await viewModel.StartCommand.ExecuteAsync(null);

        var options = Assert.IsType<BunnyHopOptions>(engine.LastOptions);
        Assert.Equal(BunnyHopStrafeMode.Off, options.StrafeMode);
        Assert.False(options.StraightComboMouseSteeringEnabled);
    }

    [Fact]
    public void StraightComboMouseSteering_IsConfigurableOnlyForIdleStraightCombo()
    {
        var viewModel = new BunnyHopViewModel(new RecordingEngine());

        Assert.False(viewModel.CanConfigureStraightComboMouseSteering);
        Assert.Contains("Bật auto combo", viewModel.StraightComboMouseSteeringHint);

        viewModel.AutoStraightComboEnabled = true;

        Assert.True(viewModel.CanConfigureStraightComboMouseSteering);
        Assert.Contains("Giữ chuột ổn định", viewModel.StraightComboMouseSteeringHint);

        viewModel.StraightComboMouseSteeringEnabled = true;

        Assert.Contains("Lia chuột trái/phải", viewModel.StraightComboMouseSteeringHint);

        viewModel.IsRunning = true;

        Assert.False(viewModel.CanConfigureStraightComboMouseSteering);
    }

    [Fact]
    public void DefaultStraightComboProfile_UsesFlightTimedLongTrajectory()
    {
        var viewModel = new BunnyHopViewModel(new RecordingEngine());

        Assert.Equal(StraightComboTrajectoryKind.Smooth, viewModel.SelectedStraightComboProfile.Kind);
        Assert.StartsWith("Lướt xa ·", viewModel.SelectedStraightComboProfile.Name, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.FromMilliseconds(384), viewModel.SelectedStraightComboProfile.DirectionHold);
        Assert.Equal(TimeSpan.FromMilliseconds(4), viewModel.SelectedStraightComboProfile.StepInterval);
        Assert.Equal(64, viewModel.SelectedStraightComboProfile.MaximumStep);
        Assert.Equal(48d, viewModel.SelectedStraightComboProfile.MaximumYawDegreesPerSecond);
        Assert.Equal(1d, viewModel.StraightComboSensitivity);
        Assert.False(viewModel.StraightComboSensitivityConfirmed);
    }

    [Fact]
    public void StraightComboControlOptions_KeepLegacyFirstAndDefaultMemorySecond()
    {
        var viewModel = new BunnyHopViewModel(new RecordingEngine());

        Assert.Collection(
            viewModel.StraightComboControlOptions,
            first =>
            {
                Assert.Equal(StraightComboControlMode.PredictedTrajectory, first.Mode);
                Assert.Contains("mặc định", first.Name, StringComparison.OrdinalIgnoreCase);
            },
            second =>
            {
                Assert.Equal(StraightComboControlMode.MemoryFeedback, second.Mode);
                Assert.Contains("Read memory", second.Name, StringComparison.OrdinalIgnoreCase);
            });
        Assert.Equal(
            StraightComboControlMode.PredictedTrajectory,
            viewModel.SelectedStraightComboControl.Mode);
        Assert.Equal(
            StraightComboControlMode.PredictedTrajectory,
            new BunnyHopOptions().StraightComboControlMode);
    }

    [Fact]
    public async Task Start_MapsUserSelectedMemoryFeedbackOnlyForAutoCombo()
    {
        var engine = new RecordingEngine();
        var viewModel = new BunnyHopViewModel(engine)
        {
            AutoStraightComboEnabled = true,
            StraightComboSensitivityConfirmed = true,
        };
        viewModel.SelectedStraightComboControl = Assert.Single(
            viewModel.StraightComboControlOptions,
            static option => option.Mode == StraightComboControlMode.MemoryFeedback);

        await viewModel.StartCommand.ExecuteAsync(null);

        Assert.Equal(
            StraightComboControlMode.MemoryFeedback,
            Assert.IsType<BunnyHopOptions>(engine.LastOptions).StraightComboControlMode);

        viewModel.AutoStraightComboEnabled = false;
        await viewModel.StartCommand.ExecuteAsync(null);

        Assert.Equal(
            StraightComboControlMode.PredictedTrajectory,
            Assert.IsType<BunnyHopOptions>(engine.LastOptions).StraightComboControlMode);
    }

    [Fact]
    public void StraightComboStatus_ShowsMemoryActiveAndFallbackStates()
    {
        var viewModel = new BunnyHopViewModel(new RecordingEngine())
        {
            AutoStraightComboEnabled = true,
            Phase = BunnyHopPhase.Active,
            IsCs2Foreground = true,
            StraightComboPhase = StraightComboPhase.LeftArc,
        };
        viewModel.SelectedStraightComboControl = Assert.Single(
            viewModel.StraightComboControlOptions,
            static option => option.Mode == StraightComboControlMode.MemoryFeedback);

        Assert.Contains("FALLBACK CƠ CHẾ CŨ", viewModel.StraightComboStatus);

        viewModel.IsMemoryTelemetryValid = true;
        Assert.Contains("CHƯA ĐỦ ĐIỀU KIỆN", viewModel.StraightComboStatus);

        viewModel.IsMemoryFeedbackActive = true;
        viewModel.MemoryFeedbackState = MemoryFeedbackState.Active;
        viewModel.MemoryHorizontalSpeed = 312.4d;
        Assert.Contains("ADAPTIVE MEMORY · ACTIVE · 312 u/s", viewModel.StraightComboStatus);
    }

    [Theory]
    [InlineData(StraightComboTrajectoryKind.Tight, 256)]
    [InlineData(StraightComboTrajectoryKind.Momentum, 320)]
    [InlineData(StraightComboTrajectoryKind.Smooth, 384)]
    public void StraightComboProfiles_UseExpectedDirectionHoldModel(
        StraightComboTrajectoryKind kind,
        int directionHoldMilliseconds)
    {
        var viewModel = new BunnyHopViewModel(new RecordingEngine());
        var profile = Assert.Single(
            viewModel.StraightComboProfileOptions,
            candidate => candidate.Kind == kind);

        Assert.Equal(TimeSpan.FromMilliseconds(directionHoldMilliseconds), profile.DirectionHold);
        Assert.Equal(TimeSpan.FromMilliseconds(4), profile.StepInterval);
        Assert.Equal(64, profile.MaximumStep);
        Assert.Equal(48d, profile.MaximumYawDegreesPerSecond);
    }

    [Fact]
    public async Task EveryExposedStraightComboProfile_PassesRealEngineValidation()
    {
        var recorder = new RecordingEngine();
        var viewModel = new BunnyHopViewModel(recorder)
        {
            AutoStraightComboEnabled = true,
            StraightComboSensitivityConfirmed = true,
        };
        var validatingEngine = new BunnyHopEngine(new InactiveInputState(), new AcceptingJumpSender());

        foreach (var profile in viewModel.StraightComboProfileOptions)
        {
            viewModel.SelectedStraightComboProfile = profile;
            await viewModel.StartCommand.ExecuteAsync(null);

            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            var outcome = await validatingEngine.RunAsync(
                Assert.IsType<BunnyHopOptions>(recorder.LastOptions),
                new Progress<BunnyHopUpdate>(),
                cancellation.Token);

            Assert.Equal(BunnyHopOutcome.Stopped, outcome);
        }
    }

    [Fact]
    public async Task StraightCombo_StartIsBlockedUntilSensitivityIsConfirmed()
    {
        var engine = new RecordingEngine();
        var viewModel = new BunnyHopViewModel(engine)
        {
            AutoStraightComboEnabled = true,
        };

        Assert.False(viewModel.StartCommand.CanExecute(null));
        await viewModel.StartCommand.ExecuteAsync(null);
        Assert.Null(engine.LastOptions);

        viewModel.StraightComboSensitivityConfirmed = true;

        Assert.True(viewModel.StartCommand.CanExecute(null));
        Assert.Contains("ĐÃ XÁC NHẬN", viewModel.StraightComboCalibrationStatus);
        await viewModel.StartCommand.ExecuteAsync(null);
        Assert.NotNull(engine.LastOptions);
    }

    [Fact]
    public void StraightCombo_SensitivityChangeRevokesConfirmation()
    {
        var viewModel = new BunnyHopViewModel(new RecordingEngine())
        {
            AutoStraightComboEnabled = true,
            StraightComboSensitivityConfirmed = true,
        };

        Assert.True(viewModel.StartCommand.CanExecute(null));

        viewModel.StraightComboSensitivity = 1.25d;

        Assert.False(viewModel.StraightComboSensitivityConfirmed);
        Assert.False(viewModel.StartCommand.CanExecute(null));
        Assert.Contains("CHƯA XÁC NHẬN", viewModel.StraightComboCalibrationStatus);
        Assert.Contains("m_yaw 0.022", viewModel.StraightComboCalibrationStatus);
        Assert.Contains("yaw ≤ 48°/s", viewModel.StraightComboCalibrationStatus);
        Assert.Contains("64 Hz", viewModel.StraightComboCalibrationStatus);
    }

    [Theory]
    [InlineData(0.49d)]
    [InlineData(4.01d)]
    [InlineData(double.NaN)]
    public void StraightCombo_SensitivityRejectsValuesOutsideCalibrationRange(double sensitivity)
    {
        var viewModel = new BunnyHopViewModel(new RecordingEngine());

        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => viewModel.StraightComboSensitivity = sensitivity);

        Assert.Equal(nameof(viewModel.StraightComboSensitivity), exception.ParamName);
        Assert.Equal(1d, viewModel.StraightComboSensitivity);
    }

    [Theory]
    [InlineData(false, BunnyHopStrafeMode.Off)]
    [InlineData(true, BunnyHopStrafeMode.FollowPhysicalMouse)]
    public async Task Start_MapsPhysicalAutoStrafeAndOffModes(
        bool autoStrafeEnabled,
        BunnyHopStrafeMode expectedMode)
    {
        var engine = new RecordingEngine();
        var viewModel = new BunnyHopViewModel(engine)
        {
            AutoStrafeEnabled = autoStrafeEnabled,
        };

        await viewModel.StartCommand.ExecuteAsync(null);

        Assert.Equal(expectedMode, Assert.IsType<BunnyHopOptions>(engine.LastOptions).StrafeMode);
    }

    [Fact]
    public void StraightComboStatus_ReportsRearmAndSynchronizedMouseArc()
    {
        var viewModel = new BunnyHopViewModel(new RecordingEngine())
        {
            AutoStraightComboEnabled = true,
            StraightComboMouseSteeringEnabled = true,
            Phase = BunnyHopPhase.Paused,
            IsCs2Foreground = true,
            RequiresStraightComboRearm = true,
        };

        Assert.Contains("NHẢ RỒI GIỮ LẠI", viewModel.StraightComboStatus);
        Assert.Contains("nhả rồi giữ lại", viewModel.PhaseDetail, StringComparison.OrdinalIgnoreCase);

        viewModel.IsCs2Foreground = false;

        Assert.Contains("CHỜ CS2 Ở FOREGROUND", viewModel.StraightComboStatus);
        Assert.DoesNotContain("NHẢ RỒI GIỮ LẠI", viewModel.StraightComboStatus);
        Assert.Contains("foreground", viewModel.PhaseDetail, StringComparison.OrdinalIgnoreCase);

        viewModel.IsCs2Foreground = true;

        viewModel.RequiresStraightComboRearm = false;
        viewModel.Phase = BunnyHopPhase.Active;
        viewModel.StraightComboPhase = StraightComboPhase.LeftArc;
        viewModel.SyntheticMouseOffsetX = -42;

        Assert.Contains("A + CHUỘT ←", viewModel.StraightComboStatus);
        Assert.Contains("-42", viewModel.StraightComboStatus);

        viewModel.StraightComboPhase = StraightComboPhase.RightArc;
        viewModel.SyntheticMouseOffsetX = -12;
        Assert.Contains("D + CHUỘT →", viewModel.StraightComboStatus);

        viewModel.StraightComboPhase = StraightComboPhase.PhysicalSteeringLeft;
        Assert.Equal("BẠN ĐANG RẼ TRÁI · A THEO CHUỘT", viewModel.StraightComboStatus);

        viewModel.StraightComboPhase = StraightComboPhase.PhysicalSteeringRight;
        Assert.Equal("BẠN ĐANG RẼ PHẢI · D THEO CHUỘT", viewModel.StraightComboStatus);

        viewModel.StraightComboPhase = StraightComboPhase.ResumingAutomatic;
        Assert.Equal("ĐANG NỐI LẠI QUỸ ĐẠO", viewModel.StraightComboStatus);
        Assert.Contains("combo + rẽ theo chuột", viewModel.PhaseDetail);

        viewModel.StraightComboPhase = StraightComboPhase.Arming;
        Assert.Equal("ĐANG CĂN TÂM QUỸ ĐẠO", viewModel.StraightComboStatus);
    }

    private sealed class RecordingEngine : IBunnyHopEngine
    {
        public BunnyHopOptions? LastOptions { get; private set; }

        public Task<BunnyHopOutcome> RunAsync(
            BunnyHopOptions options,
            IProgress<BunnyHopUpdate> progress,
            CancellationToken cancellationToken)
        {
            LastOptions = options;
            return Task.FromResult(BunnyHopOutcome.Stopped);
        }
    }

    private sealed class RecordingOverlayService : IBunnyHopOverlayService
    {
        public BunnyHopOverlayUpdate? LastUpdate { get; private set; }

        public int HideCount { get; private set; }

        public void Publish(BunnyHopOverlayUpdate update) => LastUpdate = update;

        public void Hide() => HideCount++;
    }

    private sealed class InactiveInputState : IBunnyHopInputState
    {
        public bool IsActivationKeyDown(BunnyHopActivationKey key) => false;

        public bool IsCs2Foreground() => false;

        public bool IsForwardKeyDown() => false;
    }

    private sealed class AcceptingJumpSender : IJumpInputSender
    {
        public bool TryPulseJump() => true;

        public void ReleaseJump()
        {
        }
    }
}
