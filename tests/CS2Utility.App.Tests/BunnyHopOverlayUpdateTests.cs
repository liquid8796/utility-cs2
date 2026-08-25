using System.Diagnostics;
using CS2Utility.Core.Models;
using CS2Utility.Services;
using Xunit;

namespace CS2Utility.Tests;

public sealed class BunnyHopOverlayUpdateTests
{
    [Fact]
    public void Presentation_ShowsIdleProfileListenerUntilAnActivationKeyIsHeld()
    {
        var timestamp = Stopwatch.GetTimestamp();
        var presentation = BunnyHopOverlayPresentation.Create(
            new BunnyHopOverlayUpdate
            {
                IsEnabled = true,
                IsRunning = true,
                ConfiguredProfileCount = 3,
                ActivationKeyName = "Mouse 4",
                CadenceMilliseconds = 8,
                StatusTimestamp = timestamp,
            },
            timestamp);

        Assert.Equal(["CHƯA CÓ PROFILE ACTIVE"], presentation.ConfigurationLines);
    }

    [Fact]
    public void Presentation_ShowsActiveProfileNameKeyAndSwitchSequence()
    {
        var timestamp = Stopwatch.GetTimestamp();
        var presentation = BunnyHopOverlayPresentation.Create(
            new BunnyHopOverlayUpdate
            {
                ActiveProfileId = Guid.NewGuid(),
                ActiveProfileName = "  Doorway route  ",
                ActiveActivationKeyName = "Mouse 5",
                ConfiguredProfileCount = 3,
                ProfileSwitchSequence = 12,
                ActivationKeyName = "Mouse 4",
                CadenceMilliseconds = 6,
                StatusTimestamp = timestamp,
            },
            timestamp);

        Assert.Equal(["PROFILE ACTIVE · Doorway route"], presentation.ConfigurationLines);
    }

    [Fact]
    public void Presentation_KeepsActiveProfileVisibleDuringAProfileCountTransition()
    {
        var timestamp = Stopwatch.GetTimestamp();
        var presentation = BunnyHopOverlayPresentation.Create(
            new BunnyHopOverlayUpdate
            {
                ActiveProfileId = Guid.NewGuid(),
                ActiveProfileName = "Long jump",
                ActiveActivationKeyName = "Mouse 4",
                ConfiguredProfileCount = 0,
                ProfileSwitchSequence = 1,
                CadenceMilliseconds = 8,
                StatusTimestamp = timestamp,
            },
            timestamp);

        Assert.Equal(["PROFILE ACTIVE · Long jump"], presentation.ConfigurationLines);
    }

    [Fact]
    public void Presentation_ProfileListenerShowsOnlyActiveNameAndAlwaysOnMemoryMetrics()
    {
        var timestamp = Stopwatch.GetTimestamp();
        var presentation = BunnyHopOverlayPresentation.Create(
            new BunnyHopOverlayUpdate
            {
                IsEnabled = true,
                IsRunning = true,
                ConfiguredProfileCount = 2,
                IsMemoryTelemetryMonitorActive = true,
                IsMemoryTelemetryValid = true,
                MemoryHorizontalSpeed = 307.4d,
                MemoryVelocityX = 301d,
                MemoryVelocityY = -62d,
                MemoryVerticalVelocity = 18d,
                MemoryViewYawDegrees = 91.5d,
                MemoryVelocityHeadingDegrees = 88.25d,
                MemoryHeadingErrorDegrees = -3.25d,
                HasMemoryEnvironmentTelemetry = true,
                HasMemoryStaminaTelemetry = true,
                MemoryStamina = 14.5d,
                MemoryCommandTick = 812,
                IsMemoryTickSynchronized = true,
                MemoryTelemetryConfidence = 1d,
                MemoryTickConfidence = 1d,
                StatusTimestamp = timestamp,
            },
            timestamp);

        Assert.Equal(["CHƯA CÓ PROFILE ACTIVE"], presentation.ConfigurationLines);
        Assert.True(presentation.ShowAutoComboHealth);
        Assert.False(presentation.UsesMemoryFeedback);
        Assert.True(presentation.IsMemoryHealthy);
        Assert.Contains("MONITOR ALWAYS-ON", presentation.MemoryPipelineText);
        Assert.Contains("VEL 307 u/s", presentation.MemoryEnvironmentText);
        Assert.Contains("VX +301", presentation.MemoryEnvironmentText);
        Assert.Contains("VY -62", presentation.MemoryEnvironmentText);
        Assert.Contains("VZ +18", presentation.MemoryEnvironmentText);
        Assert.Contains("YAW +91.5°", presentation.MemoryEnvironmentText);
        Assert.Contains("ANG +88.3°", presentation.MemoryEnvironmentText);
        Assert.Contains("Δ -3.3°", presentation.MemoryEnvironmentText);
        Assert.Contains("STAM 14.5", presentation.MemoryEnvironmentText);
        Assert.Contains("CMD 812", presentation.MemoryEnvironmentText);
    }

    [Fact]
    public void Presentation_ShowsEnabledConfigurationAndFreshMemorySuccess()
    {
        var timestamp = Stopwatch.GetTimestamp();
        var update = new BunnyHopOverlayUpdate
        {
            IsEnabled = true,
            IsRunning = true,
            IsCs2Foreground = true,
            ActivationKeyName = "Mouse 4",
            CadenceMilliseconds = 8,
            JumpCount = 42,
            ActivityText = "VÒNG TRÁI",
            AutoComboEnabled = true,
            AutoComboControlMode = StraightComboControlMode.MemoryFeedback,
            AutoComboProfileName = "Lướt xa · chu kỳ S 768 ms",
            AutoComboSensitivity = 1.25d,
            PhysicalSteeringEnabled = true,
            LandingObservationEnabled = true,
            SideObstacleAvoidanceEnabled = true,
            LowHeadroomAvoidanceEnabled = true,
            IsMapGeometrySupported = true,
            IsMapGeometryValid = true,
            CurrentMapName = "de_nuke",
            LeftObstacleClearance = 42d,
            RightObstacleClearance = 75d,
            OverheadObstacleClearance = 51d,
            SideObstacleAvoidanceState = SideObstacleAvoidanceState.AvoidingLeft,
            LowHeadroomAvoidanceState = LowHeadroomAvoidanceState.HoldingJump,
            IsVisualLandingSupported = true,
            IsVisualLandingSignalValid = true,
            VisualLandingState = VisualLandingState.ContactLikely,
            VisualLandingConfidence = 0.96d,
            AdaptiveJumpCount = 3,
            IsMemoryTelemetryValid = true,
            IsMemoryFeedbackActive = true,
            MemoryFeedbackState = MemoryFeedbackState.Active,
            MemoryFilterStatus = "Ready",
            MemoryControllerStatus = "Applied",
            MemoryHorizontalSpeed = 321.4d,
            MemoryVerticalVelocity = -84d,
            MemoryTelemetryConfidence = 0.91d,
            MemoryTickConfidence = 0.88d,
            MemoryRouteErrorDegrees = -0.4d,
            MemoryViewRouteErrorDegrees = 0.2d,
            MemoryMouseDeltaX = -7,
            IsMemoryTickSynchronized = true,
            HasMemoryEnvironmentTelemetry = true,
            HasMemoryTerrainTelemetry = true,
            HasMemoryStaminaTelemetry = true,
            MemoryStamina = 37.5d,
            MemoryGroundSlopeDegrees = 12.25d,
            MemorySurfaceFriction = 1.1d,
            MemoryCommandTick = 1234,
            StatusTimestamp = timestamp,
        };

        var presentation = BunnyHopOverlayPresentation.Create(
            update,
            timestamp + MillisecondsToTicks(100));

        Assert.Equal("42 NHỊP", presentation.CounterText);
        Assert.Contains(presentation.ConfigurationLines, static line => line.Contains("Space · 8 ms · giữ Mouse 4"));
        Assert.Contains(presentation.ConfigurationLines, static line => line.Contains("Adaptive memory · A/D + mouse"));
        Assert.Contains(presentation.ConfigurationLines, static line => line.Contains("Rẽ theo chuột vật lý"));
        Assert.Contains(presentation.ConfigurationLines, static line => line.Contains("on-ground"));
        Assert.Contains(presentation.ConfigurationLines, static line => line.Contains("Vật cản L/R · AVOID L"));
        Assert.Contains(presentation.ConfigurationLines, static line => line.Contains("Khoảng hở cửa · LOW · SPACE PAUSED"));
        Assert.Contains(presentation.ConfigurationLines, static line =>
            line.Contains("CONTACT 96%") && line.Contains("sync 3"));
        Assert.True(presentation.ShowAutoComboHealth);
        Assert.True(presentation.UsesMemoryFeedback);
        Assert.True(presentation.IsMemoryHealthy);
        Assert.Contains("ACTIVE · 321 u/s", presentation.MemoryHealthText);
        Assert.Contains("READ OK", presentation.MemoryPipelineText);
        Assert.Contains("CTRL APPLIED", presentation.MemoryPipelineText);
        Assert.Contains("CONF 91%", presentation.MemoryConfidenceTickText);
        Assert.Contains("TICK 88% SYNC", presentation.MemoryConfidenceTickText);
        Assert.Contains("ROUTE -0.4°", presentation.MemoryConfidenceTickText);
        Assert.Contains("VIEW +0.2°", presentation.MemoryConfidenceTickText);
        Assert.Contains("DX -7", presentation.MemoryConfidenceTickText);
        Assert.True(presentation.ShowMemoryEnvironment);
        Assert.Contains("VEL 321 u/s", presentation.MemoryEnvironmentText);
        Assert.Contains("VZ -84", presentation.MemoryEnvironmentText);
        Assert.Contains("STAM 37.5", presentation.MemoryEnvironmentText);
        Assert.Contains("slope 12.3°", presentation.MemoryEnvironmentText);
        Assert.Contains("CMD 1234", presentation.MemoryEnvironmentText);
    }

    [Fact]
    public void Presentation_KeepsEnabledTerrainLabelsVisibleWhileGeometryReadIsWaiting()
    {
        var timestamp = Stopwatch.GetTimestamp();
        var presentation = BunnyHopOverlayPresentation.Create(
            new BunnyHopOverlayUpdate
            {
                LandingObservationEnabled = true,
                SideObstacleAvoidanceEnabled = true,
                LowHeadroomAvoidanceEnabled = true,
                SideObstacleAvoidanceState = SideObstacleAvoidanceState.WaitingForGeometry,
                LowHeadroomAvoidanceState = LowHeadroomAvoidanceState.WaitingForGeometry,
                StatusTimestamp = timestamp,
            },
            timestamp);

        Assert.Contains(presentation.ConfigurationLines, static line =>
            line == "Vật cản L/R · READ WAIT");
        Assert.Contains(presentation.ConfigurationLines, static line =>
            line == "Khoảng hở cửa · READ WAIT");
    }

    [Fact]
    public void Presentation_HidesTerrainChildrenUnlessParentAndChildAreEnabled()
    {
        var timestamp = Stopwatch.GetTimestamp();
        var withoutParent = BunnyHopOverlayPresentation.Create(
            new BunnyHopOverlayUpdate
            {
                SideObstacleAvoidanceEnabled = true,
                LowHeadroomAvoidanceEnabled = true,
                StatusTimestamp = timestamp,
            },
            timestamp);

        Assert.DoesNotContain(withoutParent.ConfigurationLines, static line =>
            line.Contains("Vật cản L/R") || line.Contains("Khoảng hở cửa"));

        var oneChild = BunnyHopOverlayPresentation.Create(
            new BunnyHopOverlayUpdate
            {
                LandingObservationEnabled = true,
                SideObstacleAvoidanceEnabled = true,
                StatusTimestamp = timestamp,
            },
            timestamp);

        Assert.Contains(oneChild.ConfigurationLines, static line => line.Contains("Vật cản L/R"));
        Assert.DoesNotContain(oneChild.ConfigurationLines, static line => line.Contains("Khoảng hở cửa"));
    }

    [Fact]
    public void Presentation_DowngradesOldClearGeometryToStaleReadWait()
    {
        var timestamp = Stopwatch.GetTimestamp();
        var presentation = BunnyHopOverlayPresentation.Create(
            new BunnyHopOverlayUpdate
            {
                LandingObservationEnabled = true,
                SideObstacleAvoidanceEnabled = true,
                LowHeadroomAvoidanceEnabled = true,
                IsMapGeometrySupported = true,
                IsMapGeometryValid = true,
                SideObstacleAvoidanceState = SideObstacleAvoidanceState.Clear,
                LowHeadroomAvoidanceState = LowHeadroomAvoidanceState.Clear,
                StatusTimestamp = timestamp,
            },
            timestamp + MillisecondsToTicks(1_000));

        Assert.Contains(presentation.ConfigurationLines, static line =>
            line == "Vật cản L/R · STALE · READ WAIT");
        Assert.Contains(presentation.ConfigurationLines, static line =>
            line == "Khoảng hở cửa · STALE · READ WAIT");
    }

    [Fact]
    public void Presentation_KeepsEveryMemoryTelemetryLabelVisibleWhileReadIsWaiting()
    {
        var timestamp = Stopwatch.GetTimestamp();
        var presentation = BunnyHopOverlayPresentation.Create(
            new BunnyHopOverlayUpdate
            {
                AutoComboEnabled = true,
                AutoComboControlMode = StraightComboControlMode.MemoryFeedback,
                MemoryFeedbackState = MemoryFeedbackState.WaitingForTelemetry,
                StatusTimestamp = timestamp,
            },
            timestamp);

        Assert.True(presentation.ShowAutoComboHealth);
        Assert.True(presentation.UsesMemoryFeedback);
        Assert.Contains("READ WAIT", presentation.MemoryPipelineText);
        Assert.Contains("CONF —", presentation.MemoryConfidenceTickText);
        Assert.Contains("TICK — WAIT", presentation.MemoryConfidenceTickText);
        Assert.Contains("ROUTE —", presentation.MemoryConfidenceTickText);
        Assert.Contains("VIEW —", presentation.MemoryConfidenceTickText);
        Assert.Contains("DX —", presentation.MemoryConfidenceTickText);
        Assert.True(presentation.ShowMemoryEnvironment);
        Assert.Contains("VEL —", presentation.MemoryEnvironmentText);
        Assert.Contains("VZ —", presentation.MemoryEnvironmentText);
        Assert.Contains("STAM —", presentation.MemoryEnvironmentText);
        Assert.Contains("CONTACT slope — μ —", presentation.MemoryEnvironmentText);
        Assert.Contains("CMD —", presentation.MemoryEnvironmentText);
    }

    [Fact]
    public void Presentation_OverridesOldActiveFlagWithStaleFallback()
    {
        var timestamp = Stopwatch.GetTimestamp();
        var update = new BunnyHopOverlayUpdate
        {
            AutoComboEnabled = true,
            AutoComboControlMode = StraightComboControlMode.MemoryFeedback,
            IsMemoryTelemetryValid = true,
            IsMemoryFeedbackActive = true,
            StatusTimestamp = timestamp,
        };

        var presentation = BunnyHopOverlayPresentation.Create(
            update,
            timestamp + MillisecondsToTicks(1_000));

        Assert.False(presentation.IsMemoryHealthy);
        Assert.Contains("FALLBACK", presentation.MemoryHealthText);
        Assert.Contains("stale", presentation.MemoryConfidenceTickText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Presentation_ReportsMemoryUnusedForDefaultControlMode()
    {
        var timestamp = Stopwatch.GetTimestamp();
        var presentation = BunnyHopOverlayPresentation.Create(
            new BunnyHopOverlayUpdate
            {
                AutoComboEnabled = true,
                AutoComboControlMode = StraightComboControlMode.PredictedTrajectory,
                StatusTimestamp = timestamp,
            },
            timestamp);

        Assert.False(presentation.UsesMemoryFeedback);
        Assert.False(presentation.IsMemoryHealthy);
        Assert.Contains("KHÔNG DÙNG", presentation.MemoryHealthText);
        Assert.Contains("quỹ đạo dự đoán", presentation.MemoryConfidenceTickText, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(MemoryFeedbackState.WaitingForHandoffAnchor, "WAIT-HANDOFF", false)]
    [InlineData(MemoryFeedbackState.YawOnlyRecovery, "YAW-ONLY", true)]
    [InlineData(MemoryFeedbackState.StaleHold, "STALE-HOLD", false)]
    public void Presentation_DistinguishesSafeMemoryRecoveryFromLegacyFallback(
        MemoryFeedbackState state,
        string expectedStatus,
        bool expectedHealthy)
    {
        var timestamp = Stopwatch.GetTimestamp();
        var presentation = BunnyHopOverlayPresentation.Create(
            new BunnyHopOverlayUpdate
            {
                AutoComboEnabled = true,
                AutoComboControlMode = StraightComboControlMode.MemoryFeedback,
                MemoryFeedbackState = state,
                MemoryControllerStatus = expectedStatus,
                StatusTimestamp = timestamp,
            },
            timestamp);

        Assert.Equal(expectedHealthy, presentation.IsMemoryHealthy);
        Assert.Contains(expectedStatus, presentation.MemoryHealthText);
        Assert.Contains($"CTRL {expectedStatus}", presentation.MemoryPipelineText);
        Assert.DoesNotContain("CƠ CHẾ CŨ", presentation.MemoryHealthText);
    }

    private static long MillisecondsToTicks(double milliseconds) => checked((long)Math.Ceiling(
        milliseconds / 1_000d * Stopwatch.Frequency));
}
