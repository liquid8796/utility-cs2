using System.Collections.Concurrent;
using System.Diagnostics;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;
using CS2Utility.Core.Services.BunnyHop;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class BunnyHopAdvancedEngineTests
{
    [Fact]
    public async Task AutoStrafe_MapsFreshMouseDirectionAndWaitsForPhysicalWRelease()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
            ForwardKeyDown = true,
        };
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var engine = CreateEngine(input, jump, movement, mouse);
        using var cancellation = new CancellationTokenSource();

        mouse.Add(-20);
        var session = engine.RunAsync(AutoStrafeOptions(), updates, cancellation.Token);
        await WaitUntilAsync(() => jump.PulseCount >= 1);
        Assert.Equal(MovementKeys.None, movement.Current);

        input.ForwardKeyDown = false;
        // Progress được phát sau UpdateAutoStrafe, nên đây là acknowledgement rằng
        // poll W-up đầu tiên đã xóa delta cũ và gỡ forward gate.
        await WaitUntilAsync(() => updates.Items.Any(update =>
            update.Phase == BunnyHopPhase.Active && !update.IsForwardKeyDown));
        mouse.Add(-12);
        await WaitUntilAsync(() => movement.Current == MovementKeys.Left);

        mouse.Add(18);
        await WaitUntilAsync(() => movement.Current == MovementKeys.Right);

        input.ForwardKeyDown = true;
        await WaitUntilAsync(() => movement.Current == MovementKeys.None);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        Assert.True(movement.ReleaseAllCount >= 1);
        Assert.Equal(1, jump.ReleaseCount);
    }

    [Fact]
    public async Task AutoStrafe_DropsDesktopDeltaAndReleasesImmediatelyOnFocusLoss()
    {
        var input = new FakeInputState { Cs2Foreground = true };
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var engine = CreateEngine(input, jump, movement, mouse);
        using var cancellation = new CancellationTokenSource();

        mouse.Add(-50);
        var session = engine.RunAsync(
            AutoStrafeOptions() with { ProgressInterval = TimeSpan.FromSeconds(5) },
            updates,
            cancellation.Token);
        input.ActivationKeyDown = true;
        await WaitUntilAsync(() => jump.PulseCount >= 1);
        await Task.Delay(12);
        Assert.Equal(MovementKeys.None, movement.Current);

        mouse.Add(20);
        await WaitUntilAsync(() => movement.Current == MovementKeys.Right);
        await WaitUntilAsync(() => updates.Items.Any(update => update.MovementKeys == MovementKeys.Right));

        input.ActivationKeyDown = false;
        await WaitUntilAsync(() => movement.Current == MovementKeys.None);
        Assert.Equal(MovementKeys.None, movement.Current);

        mouse.Add(-40);
        var pulseCountBeforeReactivation = jump.PulseCount;
        input.ActivationKeyDown = true;
        await WaitUntilAsync(() => jump.PulseCount > pulseCountBeforeReactivation);
        await Task.Delay(15);
        Assert.Equal(MovementKeys.None, movement.Current);

        mouse.Add(20);
        await WaitUntilAsync(() => movement.Current == MovementKeys.Right);
        input.Cs2Foreground = false;
        await updates.WaitForPhaseAsync(BunnyHopPhase.Paused);
        Assert.Equal(MovementKeys.None, movement.Current);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task AutoStrafe_RawInputStartupFailureIsTerminalAndReleasesEverything()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        using var mouse = new FakeMouseDeltaSource(
            Task.FromException(new InvalidOperationException("raw input unavailable")));
        var updates = new UpdateRecorder();
        var engine = CreateEngine(input, jump, movement, mouse);

        var outcome = await engine.RunAsync(AutoStrafeOptions(), updates, CancellationToken.None);

        Assert.Equal(BunnyHopOutcome.Failed, outcome);
        Assert.Equal(0, jump.PulseCount);
        Assert.Equal(1, jump.ReleaseCount);
        Assert.Equal(1, movement.ReleaseAllCount);
        Assert.Contains(updates.Items, update => update.Phase == BunnyHopPhase.Failed);
    }

    [Fact]
    public async Task AutoStrafe_MovementSendFailureIsTerminalAndReleasesEverything()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var engine = CreateEngine(input, jump, movement, mouse);

        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var session = engine.RunAsync(AutoStrafeOptions(), updates, cancellation.Token);
        await WaitUntilAsync(() => jump.PulseCount >= 1);

        movement.FailTrySet = true;
        mouse.Add(20);

        Assert.Equal(BunnyHopOutcome.Failed, await session);
        Assert.Equal(1, jump.ReleaseCount);
        Assert.Equal(1, movement.ReleaseAllCount);
        Assert.Contains(updates.Items, update => update.Phase == BunnyHopPhase.Failed);
    }

    [Fact]
    public async Task StraightCombo_WaitsForWThenSynchronizesLeftRightMouseWithoutRawInput()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
            ForwardKeyDown = true,
        };
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        using var mouse = new FakeMouseDeltaSource(
            Task.FromException(new InvalidOperationException("full combo must not observe Raw Input")))
        {
            IsHealthy = false,
        };
        var updates = new UpdateRecorder();
        var engine = CreateEngine(input, jump, movement, mouse);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(StraightComboOptions(), updates, cancellation.Token);
        await WaitUntilAsync(() => jump.PulseCount >= 2);
        Assert.Empty(movement.ComboSteps);
        Assert.Equal(MovementKeys.None, movement.Current);

        input.ForwardKeyDown = false;
        await WaitUntilAsync(() => movement.ComboSteps.Any(static step => step.DeltaX < 0));
        await WaitUntilAsync(() => movement.ComboSteps.Any(static step => step.DeltaX > 0));
        await WaitUntilAsync(() => updates.Items.Any(static update => update.StraightComboCycleCount >= 1));

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        Assert.All(
            movement.ComboSteps,
            static step => Assert.True(
                (step.Movement == MovementKeys.Left && step.DeltaX < 0) ||
                (step.Movement == MovementKeys.Right && step.DeltaX > 0)));
        Assert.Contains(updates.Items, static update => update.StraightComboPhase == StraightComboPhase.LeftArc);
        Assert.Contains(updates.Items, static update => update.StraightComboPhase == StraightComboPhase.RightArc);
        Assert.Equal(0, mouse.ReadyReadCount);
        await Assert.ThrowsAsync<InvalidOperationException>(() => mouse.Ready);
    }

    [Fact]
    public async Task StraightCombo_MouseSteeringPreemptsYawKeepsSpaceAndResumesFreshWithoutSnap()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var options = StraightComboOptions() with
        {
            StraightComboMouseSteeringEnabled = true,
            StrafeReleaseDelay = TimeSpan.FromMilliseconds(120),
            StraightComboResumeDelay = TimeSpan.FromMilliseconds(50),
        };
        var engine = CreateEngine(input, jump, movement, mouse);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(options, updates, cancellation.Token);
        await WaitUntilAsync(() => movement.ComboSteps.Count >= 4);
        Assert.Equal(1, mouse.ReadyReadCount);

        mouse.Add(-20);
        await WaitUntilAsync(() => movement.Current == MovementKeys.Left && updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.PhysicalSteeringLeft));
        var frozenAtLeft = movement.ComboSteps.Count;
        var jumpsAtLeft = jump.PulseCount;
        await Task.Delay(35);
        Assert.Equal(frozenAtLeft, movement.ComboSteps.Count);
        Assert.True(jump.PulseCount > jumpsAtLeft);

        mouse.Add(20);
        await WaitUntilAsync(() => movement.Current == MovementKeys.Right && updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.PhysicalSteeringRight));
        var frozenAtRight = movement.ComboSteps.Count;
        await Task.Delay(35);
        Assert.Equal(frozenAtRight, movement.ComboSteps.Count);

        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.ResumingAutomatic));
        Assert.Equal(MovementKeys.None, movement.Current);
        var resumeIndex = movement.ComboSteps.Count;

        var freshPlanner = new MomentumStrafePlanner(
            options.StraightComboSensitivity,
            options.StraightComboDirectionHold,
            options.StraightComboMouseStepInterval,
            options.StraightComboMaximumMouseStep,
            maximumYawDegreesPerSecond: options.StraightComboMaximumYawDegreesPerSecond);
        MomentumStrafeStep expectedFirstMouseStep;
        do
        {
            expectedFirstMouseStep = freshPlanner.NextStep();
        }
        while (expectedFirstMouseStep.MouseDeltaX == 0);

        await WaitUntilAsync(() => movement.ComboSteps.Count > resumeIndex);
        var actualFirstMouseStep = movement.ComboSteps.ToArray()[resumeIndex];
        Assert.Equal(expectedFirstMouseStep.Movement, actualFirstMouseStep.Movement);
        Assert.Equal(expectedFirstMouseStep.MouseDeltaX, actualFirstMouseStep.DeltaX);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Theory]
    [InlineData(-20, StraightComboPhase.PhysicalSteeringLeft, MovementKeys.Right)]
    [InlineData(20, StraightComboPhase.PhysicalSteeringRight, MovementKeys.Left)]
    public async Task StraightCombo_MouseSteeringResumeStartsWithOppositeRecoveryArc(
        int physicalDelta,
        StraightComboPhase expectedPhysicalPhase,
        MovementKeys expectedRecoveryDirection)
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var options = StraightComboOptions() with
        {
            StraightComboMouseSteeringEnabled = true,
            StrafeReleaseDelay = TimeSpan.FromMilliseconds(120),
            StraightComboResumeDelay = TimeSpan.FromMilliseconds(50),
        };
        var engine = CreateEngine(input, new RecordingJumpSender(), movement, mouse);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(options, updates, cancellation.Token);
        await WaitUntilAsync(() => movement.ComboSteps.Count >= 3);
        mouse.Add(physicalDelta);
        await WaitUntilAsync(() => updates.Items.Any(update => update.StraightComboPhase == expectedPhysicalPhase));
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.ResumingAutomatic));
        var resumeIndex = movement.ComboSteps.Count;

        await WaitUntilAsync(() => movement.ComboSteps.Count > resumeIndex);

        Assert.Equal(
            expectedRecoveryDirection,
            movement.ComboSteps.ToArray()[resumeIndex].Movement);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task StraightCombo_MouseSteeringHonorsReversalDuringResumeFence()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var options = StraightComboOptions() with
        {
            StraightComboMouseSteeringEnabled = true,
            StrafeReleaseDelay = TimeSpan.FromMilliseconds(120),
            StraightComboResumeDelay = TimeSpan.FromMilliseconds(50),
        };
        var engine = CreateEngine(input, new RecordingJumpSender(), movement, mouse);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(options, updates, cancellation.Token);
        await WaitUntilAsync(() => movement.ComboSteps.Count >= 3);
        mouse.Add(-20);
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.PhysicalSteeringLeft));
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.ResumingAutomatic));
        var resumeIndex = movement.ComboSteps.Count;

        // A real reversal during the neutral window must not be deleted: CS2 has
        // already received this hardware packet even if the engine is resuming.
        mouse.Add(20);

        await WaitUntilAsync(() => movement.Current == MovementKeys.Right && updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.PhysicalSteeringRight));

        Assert.Equal(resumeIndex, movement.ComboSteps.Count);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task StraightCombo_MouseSteeringDropsRawDeltaWhileForwardIsHeld()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
            ForwardKeyDown = true,
        };
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var engine = CreateEngine(input, new RecordingJumpSender(), movement, mouse);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(
            StraightComboOptions() with { StraightComboMouseSteeringEnabled = true },
            updates,
            cancellation.Token);
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.WaitingForForwardRelease));

        mouse.Add(-40);
        await Task.Delay(30);
        Assert.Equal(MovementKeys.None, movement.Current);
        input.ForwardKeyDown = false;
        await WaitUntilAsync(() => movement.ComboSteps.Count > 0);

        Assert.DoesNotContain(
            updates.Items,
            static update => update.StraightComboPhase is
                StraightComboPhase.PhysicalSteeringLeft or StraightComboPhase.PhysicalSteeringRight);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task StraightCombo_MouseSteeringHonorsRawDeltaArrivingDuringInitialArming()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var engine = CreateEngine(input, new RecordingJumpSender(), movement, mouse);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(
            StraightComboOptions() with
            {
                StraightComboMouseSteeringEnabled = true,
                StraightComboResumeDelay = TimeSpan.FromMilliseconds(50),
            },
            updates,
            cancellation.Token);
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.Arming));

        // The activation transition already cleared pre-session input. A packet
        // arriving afterwards is live hardware intent and must not be discarded.
        mouse.Add(-40);
        await WaitUntilAsync(() => movement.Current == MovementKeys.Left && updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.PhysicalSteeringLeft));
        Assert.Empty(movement.ComboSteps);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task StraightCombo_PressingForwardDuringPhysicalSteeringReleasesAndDropsRawDelta()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var engine = CreateEngine(input, new RecordingJumpSender(), movement, mouse);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(
            StraightComboOptions() with { StraightComboMouseSteeringEnabled = true },
            updates,
            cancellation.Token);
        await WaitUntilAsync(() => movement.ComboSteps.Count > 0);
        mouse.Add(-20);
        await WaitUntilAsync(() => movement.Current == MovementKeys.Left && updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.PhysicalSteeringLeft));

        input.ForwardKeyDown = true;
        await WaitUntilAsync(() => movement.Current == MovementKeys.None && updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.WaitingForForwardRelease));
        var stoppedAt = movement.ComboSteps.Count;
        var rightTakeoversBefore = updates.Items.Count(static update =>
            update.StraightComboPhase == StraightComboPhase.PhysicalSteeringRight);

        mouse.Add(60);
        await Task.Delay(30);
        Assert.Equal(MovementKeys.None, movement.Current);
        Assert.Equal(stoppedAt, movement.ComboSteps.Count);

        input.ForwardKeyDown = false;
        await WaitUntilAsync(() => movement.ComboSteps.Count > stoppedAt);
        Assert.Equal(
            rightTakeoversBefore,
            updates.Items.Count(static update =>
                update.StraightComboPhase == StraightComboPhase.PhysicalSteeringRight));

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task StraightCombo_MouseSteeringStartupFailureIsTerminalAndReleasesEverything()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        using var mouse = new FakeMouseDeltaSource(
            Task.FromException(new InvalidOperationException("raw input unavailable")));
        var updates = new UpdateRecorder();
        var engine = CreateEngine(input, jump, movement, mouse);

        var outcome = await engine.RunAsync(
            StraightComboOptions() with { StraightComboMouseSteeringEnabled = true },
            updates,
            CancellationToken.None);

        Assert.Equal(BunnyHopOutcome.Failed, outcome);
        Assert.Equal(1, mouse.ReadyReadCount);
        Assert.Equal(0, jump.PulseCount);
        Assert.Equal(1, jump.ReleaseCount);
        Assert.Equal(1, movement.ReleaseAllCount);
        Assert.Contains(updates.Items, static update => update.Phase == BunnyHopPhase.Failed);
    }

    [Fact]
    public async Task StraightCombo_MouseSteeringRuntimeRawFailureIsTerminalAndReleasesEverything()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var engine = CreateEngine(input, jump, movement, mouse);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(
            StraightComboOptions() with { StraightComboMouseSteeringEnabled = true },
            updates,
            cancellation.Token);
        await WaitUntilAsync(() => movement.ComboSteps.Count > 0);

        mouse.IsHealthy = false;

        Assert.Equal(BunnyHopOutcome.Failed, await session);
        Assert.Equal(1, jump.ReleaseCount);
        Assert.Equal(1, movement.ReleaseAllCount);
        Assert.Contains(updates.Items, static update => update.Phase == BunnyHopPhase.Failed);
    }

    [Fact]
    public async Task StraightCombo_MouseSteeringFocusLossDropsDesktopDeltaAndRequiresRearm()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var engine = CreateEngine(input, new RecordingJumpSender(), movement, mouse);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(
            StraightComboOptions() with { StraightComboMouseSteeringEnabled = true },
            updates,
            cancellation.Token);
        await WaitUntilAsync(() => movement.ComboSteps.Count > 0);
        mouse.Add(-20);
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.PhysicalSteeringLeft));
        var physicalUpdatesBeforeFocusLoss = updates.Items.Count(static update =>
            update.StraightComboPhase is
                StraightComboPhase.PhysicalSteeringLeft or StraightComboPhase.PhysicalSteeringRight);

        input.Cs2Foreground = false;
        await updates.WaitForPhaseAsync(BunnyHopPhase.Paused);
        await WaitUntilAsync(() => movement.Current == MovementKeys.None);
        var stoppedAt = movement.ComboSteps.Count;
        mouse.Add(60);

        input.Cs2Foreground = true;
        await WaitUntilAsync(() => updates.Items.Any(static update => update.RequiresStraightComboRearm));
        await Task.Delay(30);
        Assert.Equal(stoppedAt, movement.ComboSteps.Count);

        input.ActivationKeyDown = false;
        await updates.WaitForPhaseAsync(BunnyHopPhase.Ready);
        mouse.Add(60);
        input.ActivationKeyDown = true;
        await WaitUntilAsync(() => movement.ComboSteps.Count > stoppedAt);

        Assert.Equal(
            physicalUpdatesBeforeFocusLoss,
            updates.Items.Count(static update => update.StraightComboPhase is
                StraightComboPhase.PhysicalSteeringLeft or StraightComboPhase.PhysicalSteeringRight));

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task StraightCombo_MouseSteeringMovementFailureIsTerminalAndReleasesEverything()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var engine = CreateEngine(input, jump, movement, mouse);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(
            StraightComboOptions() with { StraightComboMouseSteeringEnabled = true },
            updates,
            cancellation.Token);
        await WaitUntilAsync(() => movement.ComboSteps.Count > 0);

        var physicalDelta = movement.Current == MovementKeys.Left ? 20 : -20;
        movement.FailTrySet = true;
        mouse.Add(physicalDelta);

        Assert.Equal(BunnyHopOutcome.Failed, await session);
        Assert.Equal(1, jump.ReleaseCount);
        Assert.Equal(1, movement.ReleaseAllCount);
        Assert.Contains(updates.Items, static update => update.Phase == BunnyHopPhase.Failed);
    }

    [Theory]
    [InlineData(BunnyHopStrafeMode.Off)]
    [InlineData(BunnyHopStrafeMode.FollowPhysicalMouse)]
    public void StraightCombo_MouseSteeringRejectsModesOtherThanAutomaticStraightLine(
        BunnyHopStrafeMode mode)
    {
        var options = StraightComboOptions() with
        {
            StrafeMode = mode,
            StraightComboMouseSteeringEnabled = true,
        };

        Assert.Throws<ArgumentException>(options.Validate);
    }

    [Fact]
    public async Task StraightCombo_WRepressStopsMouseAndReleasesDirectionImmediately()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var updates = new UpdateRecorder();
        var engine = CreateEngine(
            input,
            new RecordingJumpSender(),
            movement,
            new FakeMouseDeltaSource());
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(StraightComboOptions(), updates, cancellation.Token);
        await WaitUntilAsync(() => movement.ComboSteps.Count >= 3);

        input.ForwardKeyDown = true;
        await WaitUntilAsync(() => movement.Current == MovementKeys.None);
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.WaitingForForwardRelease));
        var stoppedAt = movement.ComboSteps.Count;
        await Task.Delay(40);

        Assert.Equal(stoppedAt, movement.ComboSteps.Count);
        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task StraightCombo_FocusLossStopsMouseAndRequiresActivationRearm()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var updates = new UpdateRecorder();
        var engine = CreateEngine(
            input,
            new RecordingJumpSender(),
            movement,
            new FakeMouseDeltaSource());
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(StraightComboOptions(), updates, cancellation.Token);
        await WaitUntilAsync(() => movement.ComboSteps.Count >= 3);

        input.Cs2Foreground = false;
        await updates.WaitForPhaseAsync(BunnyHopPhase.Paused);
        await WaitUntilAsync(() => movement.Current == MovementKeys.None);
        var stoppedAt = movement.ComboSteps.Count;

        // Nhả/giữ lại activation hoàn toàn ngoài game không được phép gỡ rearm latch.
        input.ActivationKeyDown = false;
        await Task.Delay(15);
        input.ActivationKeyDown = true;
        await Task.Delay(15);
        Assert.Equal(stoppedAt, movement.ComboSteps.Count);

        input.Cs2Foreground = true;
        await WaitUntilAsync(() => updates.Items.Any(static update => update.RequiresStraightComboRearm));
        await Task.Delay(40);
        Assert.Equal(stoppedAt, movement.ComboSteps.Count);

        input.ActivationKeyDown = false;
        await updates.WaitForPhaseAsync(BunnyHopPhase.Ready);
        input.ActivationKeyDown = true;
        await WaitUntilAsync(() => movement.ComboSteps.Count > stoppedAt);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task StraightCombo_RoundedZeroMouseStepsKeepTheCurrentDirectionHeld()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var engine = CreateEngine(
            input,
            new RecordingJumpSender(),
            movement,
            new FakeMouseDeltaSource());
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(
            StraightComboOptions() with
            {
                StraightComboSensitivity = 4d,
                StraightComboDirectionHold = TimeSpan.FromMilliseconds(160),
                StraightComboMouseStepInterval = TimeSpan.FromMilliseconds(2),
                StraightComboMaximumMouseStep = 2,
                StraightComboResumeDelay = TimeSpan.Zero,
            },
            new UpdateRecorder(),
            cancellation.Token);

        await WaitUntilAsync(() => movement.ComboSteps.Count >= 3);

        Assert.DoesNotContain(MovementKeys.None, movement.SetRequests);
        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task StraightCombo_ActivationHeldOutsideGameCannotArmMouseOnFocusEntry()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = false,
        };
        var movement = new RecordingMovementSender();
        var updates = new UpdateRecorder();
        var engine = CreateEngine(
            input,
            new RecordingJumpSender(),
            movement,
            new FakeMouseDeltaSource());
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(StraightComboOptions(), updates, cancellation.Token);
        await updates.WaitForPhaseAsync(BunnyHopPhase.WaitingForGame);

        // Cả cạnh UP/DOWN này diễn ra ngoài CS2 nên không được tính là rearm.
        input.ActivationKeyDown = false;
        await Task.Delay(15);
        input.ActivationKeyDown = true;
        await Task.Delay(15);
        input.Cs2Foreground = true;

        await WaitUntilAsync(() => updates.Items.Any(static update => update.RequiresStraightComboRearm));
        await Task.Delay(40);
        Assert.Empty(movement.ComboSteps);

        input.ActivationKeyDown = false;
        await updates.WaitForPhaseAsync(BunnyHopPhase.Ready);
        input.ActivationKeyDown = true;
        await WaitUntilAsync(() => movement.ComboSteps.Count > 0);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task StraightCombo_MouseBatchFailureIsTerminalAndReleasesEverything()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender { FailComboStep = true };
        var updates = new UpdateRecorder();
        var engine = CreateEngine(input, jump, movement, new FakeMouseDeltaSource());

        var outcome = await engine.RunAsync(
            StraightComboOptions() with { StraightComboResumeDelay = TimeSpan.Zero },
            updates,
            CancellationToken.None);

        Assert.Equal(BunnyHopOutcome.Failed, outcome);
        Assert.Equal(1, jump.ReleaseCount);
        Assert.Equal(1, movement.ReleaseAllCount);
        Assert.Contains(updates.Items, static update => update.Phase == BunnyHopPhase.Failed);
    }

    [Theory]
    [InlineData(0.49, 64, 4, 64)]
    [InlineData(4.01, 64, 4, 64)]
    [InlineData(double.NaN, 64, 4, 64)]
    [InlineData(1.0, 31, 4, 64)]
    [InlineData(1.0, 401, 4, 64)]
    [InlineData(1.0, 64, 1, 64)]
    [InlineData(1.0, 64, 4, 65)]
    [InlineData(1.0, 66, 4, 64)]
    public async Task StraightCombo_RejectsUnsafeMouseConfiguration(
        double sensitivity,
        int directionHoldMilliseconds,
        int stepMilliseconds,
        int maximumStep)
    {
        var engine = CreateEngine(
            new FakeInputState(),
            new RecordingJumpSender(),
            new RecordingMovementSender(),
            new FakeMouseDeltaSource());
        var options = StraightComboOptions() with
        {
            StraightComboSensitivity = sensitivity,
            StraightComboDirectionHold = TimeSpan.FromMilliseconds(directionHoldMilliseconds),
            StraightComboMouseStepInterval = TimeSpan.FromMilliseconds(stepMilliseconds),
            StraightComboMaximumMouseStep = maximumStep,
        };

        await Assert.ThrowsAnyAsync<ArgumentException>(
            () => engine.RunAsync(options, new UpdateRecorder(), CancellationToken.None));
    }

    [Theory]
    [InlineData(47.99)]
    [InlineData(120.01)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public async Task StraightCombo_RejectsUnsafeYawRate(double maximumYawDegreesPerSecond)
    {
        var engine = CreateEngine(
            new FakeInputState(),
            new RecordingJumpSender(),
            new RecordingMovementSender(),
            new FakeMouseDeltaSource());
        var options = StraightComboOptions() with
        {
            StraightComboMaximumYawDegreesPerSecond = maximumYawDegreesPerSecond,
        };

        await Assert.ThrowsAnyAsync<ArgumentException>(
            () => engine.RunAsync(options, new UpdateRecorder(), CancellationToken.None));
    }

    [Fact]
    public async Task StraightCombo_RejectsPollIntervalSlowerThanMouseStep()
    {
        var engine = CreateEngine(
            new FakeInputState(),
            new RecordingJumpSender(),
            new RecordingMovementSender(),
            new FakeMouseDeltaSource());
        var options = StraightComboOptions() with
        {
            PollInterval = TimeSpan.FromMilliseconds(10),
            StraightComboMouseStepInterval = TimeSpan.FromMilliseconds(2),
        };

        await Assert.ThrowsAsync<ArgumentException>(
            () => engine.RunAsync(options, new UpdateRecorder(), CancellationToken.None));
    }

    [Fact]
    public async Task StraightCombo_DefaultControlDoesNotReadMemoryWhenLandingAssistIsOff()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var visual = new FakeVisualLandingEstimator();
        var engine = CreateEngine(
            input,
            new RecordingJumpSender(),
            movement,
            new FakeMouseDeltaSource(),
            visual);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(StraightComboOptions(), new UpdateRecorder(), cancellation.Token);
        await WaitUntilAsync(() => movement.ComboSteps.Count >= 4);
        await cancellation.CancelAsync();

        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        Assert.Equal(0, visual.AnalyzeCount);
    }

    [Fact]
    public async Task StraightCombo_ContinuousTelemetryDoesNotChangePredictedTrajectoryInputs()
    {
        var baseline = await CaptureTraceAsync(readMemoryContinuously: false);
        var monitored = await CaptureTraceAsync(readMemoryContinuously: true);

        Assert.Equal(baseline.Trace, monitored.Trace);
        Assert.Equal(0, baseline.AnalyzeCount);
        Assert.True(monitored.AnalyzeCount > 0);
        return;

        static async Task<(
            (MovementKeys Movement, int DeltaX)[] Trace,
            int AnalyzeCount)> CaptureTraceAsync(bool readMemoryContinuously)
        {
            var input = new FakeInputState
            {
                ActivationKeyDown = true,
                Cs2Foreground = true,
            };
            var movement = new RecordingMovementSender();
            var visual = new FakeVisualLandingEstimator(() => VisualLandingObservation.Unknown(
                Stopwatch.GetTimestamp(),
                isSupported: true,
                isValid: true,
                "continuous-monitor-test",
                new GameMovementTelemetry(280d, 25d, viewYawDegrees: 3d)));
            var engine = CreateEngine(
                input,
                new RecordingJumpSender(),
                movement,
                new FakeMouseDeltaSource(),
                visual);
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var options = StraightComboOptions() with
            {
                ReadMemoryTelemetryContinuously = readMemoryContinuously,
                StraightComboControlMode = StraightComboControlMode.PredictedTrajectory,
                UseVisualLandingEstimate = false,
            };

            var session = engine.RunAsync(options, new UpdateRecorder(), cancellation.Token);
            await WaitUntilAsync(() => movement.ComboSteps.Count >= 20);
            await cancellation.CancelAsync();
            Assert.Equal(BunnyHopOutcome.Stopped, await session);
            return (movement.ComboSteps.Take(20).ToArray(), visual.AnalyzeCount);
        }
    }

    [Fact]
    public async Task StraightCombo_MemoryFeedbackReadsTelemetryWithoutLandingAssistAndBecomesActive()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var updates = new UpdateRecorder();
        var visual = new FakeVisualLandingEstimator(() => VisualLandingObservation.Unknown(
            Stopwatch.GetTimestamp(),
            isSupported: true,
            isValid: true,
            "test-movement",
            new GameMovementTelemetry(300d, -10d, 0d)));
        var engine = CreateEngine(
            input,
            new RecordingJumpSender(),
            movement,
            new FakeMouseDeltaSource(),
            visual);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var options = StraightComboOptions() with
        {
            StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
            UseVisualLandingEstimate = false,
            StraightComboResumeDelay = TimeSpan.FromMilliseconds(50),
        };

        var session = engine.RunAsync(options, updates, cancellation.Token);
        await WaitUntilAsync(() => updates.Items.Any(static update => update.IsMemoryFeedbackActive));
        Assert.NotEmpty(movement.ComboSteps);
        Assert.All(movement.ComboSteps, static step => Assert.True(
            step.Movement is MovementKeys.None or MovementKeys.Left or MovementKeys.Right &&
            step.DeltaX is >= -24 and <= 24 &&
            step.DeltaX != 0));
        await cancellation.CancelAsync();

        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        Assert.True(visual.AnalyzeCount >= 2);
        Assert.Contains(updates.Items, static update =>
            update.StraightComboControlMode == StraightComboControlMode.MemoryFeedback &&
            update.IsMemoryTelemetryValid &&
            update.IsMemoryFeedbackActive &&
            update.MemoryFeedbackState == MemoryFeedbackState.Active &&
            update.MemoryFilterStatus == "Ready" &&
            update.MemoryControllerStatus == "Applied" &&
            update.MemoryTelemetryConfidence > 0d &&
            update.MemoryHorizontalSpeed > 300d);
        Assert.Contains(updates.Items, static update =>
            update.Phase == BunnyHopPhase.Stopped &&
            update.StraightComboControlMode == StraightComboControlMode.MemoryFeedback);
    }

    [Fact]
    public async Task StraightCombo_AdaptiveMemoryPublishesEnvironmentAndExactTickHealth()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var updates = new UpdateRecorder();
        var commandTick = 1_000;
        var visual = new FakeVisualLandingEstimator(() =>
        {
            var tick = Interlocked.Increment(ref commandTick);
            var environment = new GameMovementEnvironmentTelemetry(
                fallVelocity: -120d,
                groundNormalX: 0d,
                groundNormalY: 0d,
                groundNormalZ: 1d,
                surfaceFriction: 1.2d,
                stamina: 24d,
                oldOriginZ: 512d,
                commandTick: tick,
                lastLandedTick: 980,
                lastLandedFraction: 0.25d,
                lastJumpTick: 990,
                lastJumpFraction: 0.75d,
                maxJumpHeightLastJump: 58d,
                velocityMultiplierAtJumpStart: 0.95d,
                wasSurfing: false);
            return VisualLandingObservation.Unknown(
                Stopwatch.GetTimestamp(),
                isSupported: true,
                isValid: true,
                "test-extended-movement",
                new GameMovementTelemetry(
                    velocityX: 320d,
                    velocityY: -12d,
                    velocityZ: -80d,
                    viewYawDegrees: 0d,
                    isOnGround: false,
                    environment));
        });
        var engine = CreateEngine(
            input,
            new RecordingJumpSender(),
            movement,
            new FakeMouseDeltaSource(),
            visual);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(
            StraightComboOptions() with
            {
                StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
            },
            updates,
            cancellation.Token);
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.MemoryFeedbackState == MemoryFeedbackState.Active &&
            update.HasMemoryEnvironmentTelemetry &&
            update.IsMemoryTickSynchronized));
        await cancellation.CancelAsync();

        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        Assert.Contains(updates.Items, static update =>
            update.HasMemoryTerrainTelemetry &&
            update.HasMemoryStaminaTelemetry &&
            update.MemoryStamina == 24d &&
            update.MemoryGroundSlopeDegrees == 0d &&
            update.MemorySurfaceFriction == 1.2d &&
            update.MemoryVerticalVelocity == -80d &&
            update.MemoryCommandTick >= 1_001);
    }

    [Fact]
    public async Task StraightCombo_AdaptiveLandingBoundaryHoldsNeutralUntilFreshAirborneTick()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var updates = new UpdateRecorder();
        var contact = 0;
        var visual = new FakeVisualLandingEstimator(() =>
        {
            var isContact = Volatile.Read(ref contact) != 0;
            var telemetry = new GameMovementTelemetry(
                velocityX: 310d,
                velocityY: -8d,
                velocityZ: isContact ? 0d : -90d,
                viewYawDegrees: 0d,
                isOnGround: isContact);
            return isContact
                ? new VisualLandingObservation(
                    VisualLandingState.ContactLikely,
                    confidence: 1d,
                    Stopwatch.GetTimestamp(),
                    isSupported: true,
                    isValid: true,
                    "test-contact",
                    telemetry)
                : VisualLandingObservation.Unknown(
                    Stopwatch.GetTimestamp(),
                    isSupported: true,
                    isValid: true,
                    "test-airborne",
                    telemetry);
        });
        var engine = CreateEngine(
            input,
            new RecordingJumpSender(),
            movement,
            new FakeMouseDeltaSource(),
            visual);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var session = engine.RunAsync(
            StraightComboOptions() with
            {
                StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
            },
            updates,
            cancellation.Token);

        await WaitUntilAsync(() => updates.Items.Any(static update => update.IsMemoryFeedbackActive));
        Volatile.Write(ref contact, 1);
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.MemoryFeedbackState == MemoryFeedbackState.LandingSynchronized));
        await Task.Delay(20);

        Assert.Equal(MovementKeys.None, movement.Current);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task StraightCombo_MemoryFeedbackNeverPreemptsFreshPhysicalSteering()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var visual = new FakeVisualLandingEstimator(() => VisualLandingObservation.Unknown(
            Stopwatch.GetTimestamp(),
            isSupported: true,
            isValid: true,
            "test-movement",
            new GameMovementTelemetry(300d, -10d, 0d)));
        var engine = CreateEngine(input, new RecordingJumpSender(), movement, mouse, visual);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var options = StraightComboOptions() with
        {
            StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
            StraightComboMouseSteeringEnabled = true,
            StrafeReleaseDelay = TimeSpan.FromMilliseconds(120),
            StraightComboResumeDelay = TimeSpan.FromMilliseconds(50),
        };

        var session = engine.RunAsync(options, updates, cancellation.Token);
        await WaitUntilAsync(() => updates.Items.Any(static update => update.IsMemoryFeedbackActive));

        mouse.Add(-20);
        await WaitUntilAsync(() => movement.Current == MovementKeys.Left && updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.PhysicalSteeringLeft));
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.PhysicalSteeringLeft &&
            update.IsMemoryTelemetryValid &&
            update.MemoryFeedbackState == MemoryFeedbackState.PhysicalOverride));
        var resumeUpdatesBefore = updates.Items.Count(static update =>
            update.StraightComboPhase == StraightComboPhase.ResumingAutomatic);
        var neutralRequestsBefore = movement.SetRequests.Count(static request => request == MovementKeys.None);

        for (var index = 0; index < 3; index++)
        {
            await Task.Delay(20);
            mouse.Add(-20);
        }

        await Task.Delay(20);
        Assert.Equal(MovementKeys.Left, movement.Current);
        Assert.Equal(
            resumeUpdatesBefore,
            updates.Items.Count(static update => update.StraightComboPhase == StraightComboPhase.ResumingAutomatic));
        Assert.Equal(
            neutralRequestsBefore,
            movement.SetRequests.Count(static request => request == MovementKeys.None));

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task StraightCombo_MemoryFeedbackIgnoresSingleCountPhysicalJitter()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var visual = new FakeVisualLandingEstimator(() => VisualLandingObservation.Unknown(
            Stopwatch.GetTimestamp(),
            isSupported: true,
            isValid: true,
            "test-jitter",
            new GameMovementTelemetry(300d, -10d, 0d, viewYawDegrees: 0d, isOnGround: false)));
        var engine = CreateEngine(input, new RecordingJumpSender(), movement, mouse, visual);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var options = StraightComboOptions() with
        {
            StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
            StraightComboMouseSteeringEnabled = true,
        };

        var session = engine.RunAsync(options, updates, cancellation.Token);
        await WaitUntilAsync(() => updates.Items.Any(static update => update.IsMemoryFeedbackActive));
        var physicalUpdatesBefore = updates.Items.Count(static update =>
            update.StraightComboPhase is StraightComboPhase.PhysicalSteeringLeft or
                StraightComboPhase.PhysicalSteeringRight);

        mouse.Add(1);
        await Task.Delay(60);

        Assert.Equal(
            physicalUpdatesBefore,
            updates.Items.Count(static update =>
                update.StraightComboPhase is StraightComboPhase.PhysicalSteeringLeft or
                    StraightComboPhase.PhysicalSteeringRight));

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task StraightCombo_MemoryFeedbackSlowReversalRefreshesPhysicalReleaseTimer()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var visual = new FakeVisualLandingEstimator(() => VisualLandingObservation.Unknown(
            Stopwatch.GetTimestamp(),
            isSupported: true,
            isValid: true,
            "slow-physical-reversal",
            new GameMovementTelemetry(300d, 0d, 0d, viewYawDegrees: 0d, isOnGround: false)));
        var engine = CreateEngine(input, new RecordingJumpSender(), movement, mouse, visual);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var options = StraightComboOptions() with
        {
            StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
            StraightComboMouseSteeringEnabled = true,
            StrafeReleaseDelay = TimeSpan.FromMilliseconds(30),
            StraightComboResumeDelay = TimeSpan.FromMilliseconds(16),
        };

        var session = engine.RunAsync(options, updates, cancellation.Token);
        await WaitUntilAsync(() => updates.Items.Any(static update => update.IsMemoryFeedbackActive));
        mouse.Add(-4);
        await WaitUntilAsync(() => movement.Current == MovementKeys.Left);
        var resumeCountBefore = updates.Items.Count(static update =>
            update.StraightComboPhase == StraightComboPhase.ResumingAutomatic);

        // Four one-count packets need a 40 ms intent window. Each packet must keep
        // physical ownership alive even though it cannot flip A/D on its own.
        for (var index = 0; index < 4; index++)
        {
            mouse.Add(1);
            await Task.Delay(12);
        }

        await WaitUntilAsync(() => movement.Current == MovementKeys.Right && updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.PhysicalSteeringRight));
        Assert.Equal(
            resumeCountBefore,
            updates.Items.Count(static update =>
                update.StraightComboPhase == StraightComboPhase.ResumingAutomatic));

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task StraightCombo_MemoryFeedbackUsesLatestSignedRunWhenRawBatchNetsZero()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var visual = new FakeVisualLandingEstimator(() => VisualLandingObservation.Unknown(
            Stopwatch.GetTimestamp(),
            isSupported: true,
            isValid: true,
            "net-zero-physical-reversal",
            new GameMovementTelemetry(300d, 0d, 0d, viewYawDegrees: 0d, isOnGround: false)));
        var engine = CreateEngine(input, new RecordingJumpSender(), movement, mouse, visual);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(
            StraightComboOptions() with
            {
                StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
                StraightComboMouseSteeringEnabled = true,
            },
            updates,
            cancellation.Token);
        await WaitUntilAsync(() => updates.Items.Any(static update => update.IsMemoryFeedbackActive));

        mouse.AddBatch(-6, 6);

        await WaitUntilAsync(() => movement.Current == MovementKeys.Right && updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.PhysicalSteeringRight));

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task StraightCombo_MemoryFeedbackUsesMovementOnlyNeutralHandoff()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var visual = new FakeVisualLandingEstimator(() =>
        {
            var readStart = Stopwatch.GetTimestamp();
            var readEnd = Stopwatch.GetTimestamp();
            return VisualLandingObservation.Unknown(
                readEnd,
                isSupported: true,
                isValid: true,
                "test-residual-left-heading",
                new GameMovementTelemetry(
                    300d,
                    -10d,
                    0d,
                    viewYawDegrees: 0d,
                    isOnGround: false),
                readStartTimestamp: readStart,
                readEndTimestamp: readEnd);
        });
        var options = StraightComboOptions() with
        {
            StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
            StraightComboMouseSteeringEnabled = true,
            StrafeReleaseDelay = TimeSpan.FromMilliseconds(120),
            StraightComboResumeDelay = TimeSpan.FromMilliseconds(50),
        };
        var engine = CreateEngine(input, new RecordingJumpSender(), movement, mouse, visual);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(options, updates, cancellation.Token);
        await WaitUntilAsync(() => updates.Items.Any(static update => update.IsMemoryFeedbackActive));
        mouse.Add(-20);
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.PhysicalSteeringLeft));
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.ResumingAutomatic));
        var comboStepsAtResume = movement.ComboSteps.Count;

        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.RouteAligning));
        await WaitUntilAsync(() => movement.ComboSteps.Count > comboStepsAtResume);

        Assert.DoesNotContain(movement.ComboSteps, static step => step.DeltaX == 0);
        Assert.False(session.IsCompleted);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task StraightCombo_MemoryFeedbackWarmsAcrossSlowFreshReaderSamples()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var updates = new UpdateRecorder();
        var visual = new FakeVisualLandingEstimator(() =>
        {
            Thread.Sleep(120);
            return VisualLandingObservation.Unknown(
                Stopwatch.GetTimestamp(),
                isSupported: true,
                isValid: true,
                "slow-fresh-memory",
                new GameMovementTelemetry(
                    300d,
                    0d,
                    0d,
                    viewYawDegrees: 0d,
                    isOnGround: false));
        });
        var engine = CreateEngine(
            input,
            new RecordingJumpSender(),
            new RecordingMovementSender(),
            new FakeMouseDeltaSource(),
            visual);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(
            StraightComboOptions() with
            {
                StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
            },
            updates,
            cancellation.Token);

        await WaitUntilAsync(() => updates.Items.Any(static update => update.IsMemoryFeedbackActive));

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task StraightCombo_PhysicalHandoffRejectsPreTurnSampleAndWaitsNeutralForNewAnchor()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var preTurnTimestamp = Stopwatch.GetTimestamp();
        var useFreshSamples = 0;
        var freshCommandTick = 100;
        var visual = new FakeVisualLandingEstimator(() =>
        {
            var isFresh = Volatile.Read(ref useFreshSamples) != 0;
            var readStart = isFresh ? Stopwatch.GetTimestamp() : 0;
            var readEnd = isFresh ? Stopwatch.GetTimestamp() : preTurnTimestamp;
            var commandTick = isFresh
                ? Interlocked.Increment(ref freshCommandTick)
                : 100;
            var environment = new GameMovementEnvironmentTelemetry(
                fallVelocity: 0d,
                groundNormalX: 0d,
                groundNormalY: 0d,
                groundNormalZ: 1d,
                surfaceFriction: 1d,
                stamina: 0d,
                oldOriginZ: 0d,
                commandTick,
                lastLandedTick: 0,
                lastLandedFraction: 0d,
                lastJumpTick: 0,
                lastJumpFraction: 0d,
                maxJumpHeightLastJump: 0d,
                velocityMultiplierAtJumpStart: 1d,
                wasSurfing: false,
                hasGroundSurface: false,
                hasStamina: false,
                hasOldOrigin: false);
            return VisualLandingObservation.Unknown(
                readEnd,
                isSupported: true,
                isValid: true,
                "handoff-anchor-order",
                new GameMovementTelemetry(
                    300d,
                    0d,
                    0d,
                    viewYawDegrees: 15d,
                    isOnGround: false,
                    environment),
                readStartTimestamp: readStart,
                readEndTimestamp: isFresh ? readEnd : 0);
        });
        var engine = CreateEngine(input, new RecordingJumpSender(), movement, mouse, visual);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var options = StraightComboOptions() with
        {
            StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
            StraightComboMouseSteeringEnabled = true,
            StrafeReleaseDelay = TimeSpan.FromMilliseconds(30),
            StraightComboResumeDelay = TimeSpan.FromMilliseconds(16),
        };

        var session = engine.RunAsync(options, updates, cancellation.Token);
        await updates.WaitForPhaseAsync(BunnyHopPhase.Active);
        await Task.Delay(40);
        mouse.Add(-20);
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.PhysicalSteeringLeft));
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.ResumingAutomatic));
        var comboStepsAtRelease = movement.ComboSteps.Count;

        await Task.Delay(60);

        Assert.Equal(MovementKeys.None, movement.Current);
        Assert.Equal(comboStepsAtRelease, movement.ComboSteps.Count);
        Assert.Contains(updates.Items, static update =>
            update.MemoryFeedbackState == MemoryFeedbackState.WaitingForHandoffAnchor);

        var updatesBeforeFreshAnchor = updates.Items.Count;
        Volatile.Write(ref useFreshSamples, 1);
        await WaitUntilAsync(() => updates.Items
            .Skip(updatesBeforeFreshAnchor)
            .Any(static update => update.MemoryFeedbackState is
                MemoryFeedbackState.Active or
                MemoryFeedbackState.SafetyFallback or
                MemoryFeedbackState.YawOnlyRecovery));

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Theory]
    [InlineData(-20, StraightComboPhase.PhysicalSteeringLeft, MovementKeys.Right)]
    [InlineData(20, StraightComboPhase.PhysicalSteeringRight, MovementKeys.Left)]
    public async Task StraightCombo_PhysicalHandoffWithoutReadWindowFallsBackOppositeTheLastTurn(
        int physicalMouseDelta,
        StraightComboPhase expectedPhysicalPhase,
        MovementKeys expectedRecoveryDirection)
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var visual = new FakeVisualLandingEstimator(() => VisualLandingObservation.Unknown(
            Stopwatch.GetTimestamp(),
            isSupported: true,
            isValid: true,
            "handoff-reader-without-window",
            new GameMovementTelemetry(
                300d,
                0d,
                0d,
                viewYawDegrees: 0d,
                isOnGround: false)));
        var engine = CreateEngine(input, new RecordingJumpSender(), movement, mouse, visual);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var options = StraightComboOptions() with
        {
            StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
            StraightComboMouseSteeringEnabled = true,
            StrafeReleaseDelay = TimeSpan.FromMilliseconds(30),
            StraightComboResumeDelay = TimeSpan.FromMilliseconds(16),
        };

        var session = engine.RunAsync(options, updates, cancellation.Token);
        await updates.WaitForPhaseAsync(BunnyHopPhase.Active);
        mouse.Add(physicalMouseDelta);
        await WaitUntilAsync(() => updates.Items.Any(update =>
            update.StraightComboPhase == expectedPhysicalPhase));
        await WaitUntilAsync(() => updates.Items.Any(static update =>
            update.StraightComboPhase == StraightComboPhase.ResumingAutomatic));
        var comboStepsAtRelease = movement.ComboSteps.Count;

        await Task.Delay(60);
        Assert.Equal(comboStepsAtRelease, movement.ComboSteps.Count);
        Assert.Contains(updates.Items, static update =>
            update.MemoryFeedbackState == MemoryFeedbackState.WaitingForHandoffAnchor);

        await WaitUntilAsync(() => movement.ComboSteps.Count > comboStepsAtRelease);
        var resumed = movement.ComboSteps.ToArray()[comboStepsAtRelease];
        Assert.Equal(expectedRecoveryDirection, resumed.Movement);
        Assert.True(
            (expectedRecoveryDirection == MovementKeys.Left && resumed.DeltaX < 0) ||
            (expectedRecoveryDirection == MovementKeys.Right && resumed.DeltaX > 0));

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task StraightCombo_GroundedMemoryDwellDoesNotAdvancePlanner()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var visual = new FakeVisualLandingEstimator(() => VisualLandingObservation.Unknown(
            Stopwatch.GetTimestamp(),
            isSupported: true,
            isValid: true,
            "grounded-dwell",
            new GameMovementTelemetry(
                300d,
                0d,
                0d,
                viewYawDegrees: 0d,
                isOnGround: true)));
        var engine = CreateEngine(
            input,
            new RecordingJumpSender(),
            movement,
            new FakeMouseDeltaSource(),
            visual);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(
            StraightComboOptions() with
            {
                StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
            },
            new UpdateRecorder(),
            cancellation.Token);
        await Task.Delay(120);

        Assert.Equal(MovementKeys.None, movement.Current);
        Assert.Empty(movement.ComboSteps);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task StraightCombo_MemoryFeedbackWithoutTelemetryFallsBackToUnchangedPlanner()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var updates = new UpdateRecorder();
        var visual = new FakeVisualLandingEstimator();
        var options = StraightComboOptions() with
        {
            StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
        };
        var engine = CreateEngine(
            input,
            new RecordingJumpSender(),
            movement,
            new FakeMouseDeltaSource(),
            visual);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var session = engine.RunAsync(options, updates, cancellation.Token);
        await WaitUntilAsync(() => movement.ComboSteps.Count >= 6);
        await cancellation.CancelAsync();

        var planner = new MomentumStrafePlanner(
            options.StraightComboSensitivity,
            options.StraightComboDirectionHold,
            options.StraightComboMouseStepInterval,
            options.StraightComboMaximumMouseStep,
            maximumYawDegreesPerSecond: options.StraightComboMaximumYawDegreesPerSecond);
        var expectedNonZero = new List<(MovementKeys Movement, int DeltaX)>();
        while (expectedNonZero.Count < 6)
        {
            var step = planner.NextStep();
            if (step.MouseDeltaX != 0)
            {
                expectedNonZero.Add((step.Movement, step.MouseDeltaX));
            }
        }

        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        Assert.True(visual.AnalyzeCount >= 1);
        Assert.Equal(expectedNonZero, movement.ComboSteps.Take(6));
        Assert.DoesNotContain(updates.Items, static update => update.IsMemoryFeedbackActive);
    }

    [Fact]
    public void StraightCombo_MemoryLandingRephaseRequiresFreshActiveTelemetry()
    {
        var now = Stopwatch.GetTimestamp();
        var telemetry = new GameMovementTelemetry(300d, 0d, 0d);
        var fresh = new VisualLandingObservation(
            VisualLandingState.ContactLikely,
            confidence: 1d,
            now,
            isSupported: true,
            isValid: true,
            "fresh-contact",
            telemetry);
        var stale = new VisualLandingObservation(
            VisualLandingState.ContactLikely,
            confidence: 1d,
            now - FrameTicks(100),
            isSupported: true,
            isValid: true,
            "stale-contact",
            telemetry);
        var flagsOnly = new VisualLandingObservation(
            VisualLandingState.ContactLikely,
            confidence: 1d,
            now,
            isSupported: true,
            isValid: true,
            "flags-only");
        var missingTimestamp = new VisualLandingObservation(
            VisualLandingState.ContactLikely,
            confidence: 1d,
            timestamp: 0,
            isSupported: true,
            isValid: true,
            "missing-timestamp",
            telemetry);

        Assert.True(BunnyHopEngine.CanRephaseMemoryCombo(
            fresh,
            isMemoryFeedbackActive: true,
            TimeSpan.FromMilliseconds(50)));
        Assert.False(BunnyHopEngine.CanRephaseMemoryCombo(
            stale,
            isMemoryFeedbackActive: true,
            TimeSpan.FromMilliseconds(50)));
        Assert.False(BunnyHopEngine.CanRephaseMemoryCombo(
            flagsOnly,
            isMemoryFeedbackActive: true,
            TimeSpan.FromMilliseconds(50)));
        Assert.False(BunnyHopEngine.CanRephaseMemoryCombo(
            missingTimestamp,
            isMemoryFeedbackActive: true,
            TimeSpan.FromMilliseconds(50)));
        Assert.False(BunnyHopEngine.CanRephaseMemoryCombo(
            fresh,
            isMemoryFeedbackActive: false,
            TimeSpan.FromMilliseconds(50)));
    }

    [Fact]
    public void StraightCombo_PhysicalHandoffRequiresQuietPostRawReadWindowAndNewCommandTick()
    {
        var rawTimestamp = Stopwatch.GetTimestamp() - FrameTicks(200);
        var quietPeriod = TimeSpan.FromMilliseconds(40);

        VisualLandingObservation Sample(
            int readStartOffsetMilliseconds,
            int commandTick,
            bool includeReadWindow = true)
        {
            var readStart = rawTimestamp + FrameTicks(readStartOffsetMilliseconds);
            var readEnd = readStart + FrameTicks(1);
            var environment = new GameMovementEnvironmentTelemetry(
                fallVelocity: 0d,
                groundNormalX: 0d,
                groundNormalY: 0d,
                groundNormalZ: 1d,
                surfaceFriction: 1d,
                stamina: 0d,
                oldOriginZ: 0d,
                commandTick,
                lastLandedTick: 0,
                lastLandedFraction: 0d,
                lastJumpTick: 0,
                lastJumpFraction: 0d,
                maxJumpHeightLastJump: 0d,
                velocityMultiplierAtJumpStart: 1d,
                wasSurfing: false,
                hasGroundSurface: false,
                hasStamina: false,
                hasTickTelemetry: commandTick >= 0,
                hasOldOrigin: false);
            var movement = new GameMovementTelemetry(
                velocityX: 300d,
                velocityY: 0d,
                velocityZ: 0d,
                viewYawDegrees: 0d,
                isOnGround: false,
                environment);
            return VisualLandingObservation.Unknown(
                readEnd,
                isSupported: true,
                isValid: true,
                "handoff-read-window",
                movement,
                readStartTimestamp: includeReadWindow ? readStart : 0,
                readEndTimestamp: includeReadWindow ? readEnd : 0);
        }

        Assert.False(BunnyHopEngine.CanAcceptPhysicalHandoffObservation(
            Sample(readStartOffsetMilliseconds: -1, commandTick: 101),
            rawTimestamp,
            commandTickFence: 100,
            minimumQuietPeriod: quietPeriod));
        Assert.False(BunnyHopEngine.CanAcceptPhysicalHandoffObservation(
            Sample(readStartOffsetMilliseconds: 20, commandTick: 101),
            rawTimestamp,
            commandTickFence: 100,
            minimumQuietPeriod: quietPeriod));
        Assert.False(BunnyHopEngine.CanAcceptPhysicalHandoffObservation(
            Sample(readStartOffsetMilliseconds: 50, commandTick: 100),
            rawTimestamp,
            commandTickFence: 100,
            minimumQuietPeriod: quietPeriod));
        Assert.False(BunnyHopEngine.CanAcceptPhysicalHandoffObservation(
            Sample(readStartOffsetMilliseconds: 50, commandTick: 101, includeReadWindow: false),
            rawTimestamp,
            commandTickFence: 100,
            minimumQuietPeriod: quietPeriod));
        Assert.True(BunnyHopEngine.CanAcceptPhysicalHandoffObservation(
            Sample(readStartOffsetMilliseconds: 50, commandTick: 101),
            rawTimestamp,
            commandTickFence: 100,
            minimumQuietPeriod: quietPeriod));
        Assert.True(BunnyHopEngine.CanAcceptPhysicalHandoffObservation(
            Sample(readStartOffsetMilliseconds: 50, commandTick: -1),
            rawTimestamp,
            commandTickFence: -1,
            minimumQuietPeriod: quietPeriod));
    }

    [Theory]
    [InlineData(300d, 0d, 14d)]
    [InlineData(0d, 300d, -25d)]
    [InlineData(20d, 0d, 179.5d)]
    public void StraightCombo_PhysicalHandoffUsesPostFenceRawViewAsNewRoute(
        double velocityX,
        double velocityY,
        double viewYawDegrees)
    {
        var telemetry = new GameMovementTelemetry(
            velocityX,
            velocityY,
            velocityZ: 0d,
            viewYawDegrees,
            isOnGround: false);

        Assert.True(BunnyHopEngine.TryResolvePhysicalHandoffRoute(
            telemetry,
            out var routeHeadingDegrees));
        Assert.Equal(viewYawDegrees, routeHeadingDegrees);
    }

    [Fact]
    public async Task Options_RejectMemoryFeedbackOutsideAutomaticStraightLine()
    {
        var engine = CreateEngine(
            new FakeInputState(),
            new RecordingJumpSender(),
            new RecordingMovementSender(),
            new FakeMouseDeltaSource());
        var invalid = AutoStrafeOptions() with
        {
            StrafeMode = BunnyHopStrafeMode.Off,
            StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
        };

        await Assert.ThrowsAsync<ArgumentException>(
            () => engine.RunAsync(invalid, new UpdateRecorder(), CancellationToken.None));
    }

    [Fact]
    public async Task StraightCombo_MemoryFailureReportKeepsSelectedControlMode()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender { FailComboStep = true };
        var updates = new UpdateRecorder();
        var engine = CreateEngine(
            input,
            new RecordingJumpSender(),
            movement,
            new FakeMouseDeltaSource());
        var options = StraightComboOptions() with
        {
            StraightComboControlMode = StraightComboControlMode.MemoryFeedback,
            StraightComboResumeDelay = TimeSpan.Zero,
        };

        var outcome = await engine.RunAsync(options, updates, CancellationToken.None);

        Assert.Equal(BunnyHopOutcome.Failed, outcome);
        Assert.Contains(updates.Items, static update =>
            update.Phase == BunnyHopPhase.Failed &&
            update.StraightComboControlMode == StraightComboControlMode.MemoryFeedback);
    }

    [Fact]
    public async Task VisualEstimate_CanAdvanceButNeverReplacesBaselinePulses()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var updates = new UpdateRecorder();
        var visual = new FakeVisualLandingEstimator(
            () => new VisualLandingObservation(
                VisualLandingState.ContactLikely,
                confidence: 0.96,
                Stopwatch.GetTimestamp(),
                isSupported: true,
                isValid: true,
                "test-contact"));
        var engine = CreateEngine(
            input,
            jump,
            new RecordingMovementSender(),
            new FakeMouseDeltaSource(),
            visual);
        using var cancellation = new CancellationTokenSource();

        var options = AutoStrafeOptions() with
        {
            StrafeMode = BunnyHopStrafeMode.Off,
            UseVisualLandingEstimate = true,
            JumpInterval = TimeSpan.FromMilliseconds(50),
            ProgressInterval = TimeSpan.FromMilliseconds(50),
        };
        var session = engine.RunAsync(options, updates, cancellation.Token);

        await WaitUntilAsync(() => jump.PulseCount >= 5);
        await WaitUntilAsync(() => updates.Items.Any(update => update.AdaptiveJumpCount >= 1));
        await cancellation.CancelAsync();

        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        Assert.True(jump.PulseCount >= 5);
        Assert.Contains(updates.Items, update => update.VisualLandingState == VisualLandingState.ContactLikely);
        var pulseTimes = jump.PulseTimestamps;
        for (var index = 1; index < pulseTimes.Count; index++)
        {
            var interval = Stopwatch.GetElapsedTime(pulseTimes[index - 1], pulseTimes[index]);
            Assert.True(interval >= TimeSpan.FromMilliseconds(4));
            Assert.True(interval < TimeSpan.FromMilliseconds(80));
        }
    }

    [Fact]
    public async Task VisualEstimate_ExceptionFallsBackWithoutStoppingBaseline()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var visual = new FakeVisualLandingEstimator(() => throw new InvalidOperationException("capture failed"));
        var engine = CreateEngine(
            input,
            jump,
            new RecordingMovementSender(),
            new FakeMouseDeltaSource(),
            visual);
        using var cancellation = new CancellationTokenSource();
        var options = AutoStrafeOptions() with
        {
            StrafeMode = BunnyHopStrafeMode.Off,
            UseVisualLandingEstimate = true,
        };

        var session = engine.RunAsync(options, new UpdateRecorder(), cancellation.Token);
        await WaitUntilAsync(() => jump.PulseCount >= 3);
        await cancellation.CancelAsync();

        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        Assert.True(visual.AnalyzeCount >= 1);
        Assert.Equal(1, jump.ReleaseCount);
    }

    [Theory]
    [InlineData(0.80, 0)]
    [InlineData(0.96, 500)]
    public async Task VisualEstimate_LowConfidenceOrStaleObservationNeverAdjusts(
        double confidence,
        int ageMilliseconds)
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var updates = new UpdateRecorder();
        var visual = new FakeVisualLandingEstimator(
            () => new VisualLandingObservation(
                VisualLandingState.ContactLikely,
                confidence,
                Stopwatch.GetTimestamp() - FrameTicks(ageMilliseconds),
                isSupported: true,
                isValid: true,
                "test-contact"));
        var engine = CreateEngine(
            input,
            jump,
            new RecordingMovementSender(),
            new FakeMouseDeltaSource(),
            visual);
        using var cancellation = new CancellationTokenSource();
        var options = AutoStrafeOptions() with
        {
            StrafeMode = BunnyHopStrafeMode.Off,
            UseVisualLandingEstimate = true,
            JumpInterval = TimeSpan.FromMilliseconds(50),
            ProgressInterval = TimeSpan.FromMilliseconds(50),
        };

        var session = engine.RunAsync(options, updates, cancellation.Token);
        await WaitUntilAsync(() => jump.PulseCount >= 2);
        await cancellation.CancelAsync();

        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        Assert.All(updates.Items, update => Assert.Equal(0, update.AdaptiveJumpCount));
    }

    [Fact]
    public async Task VisualEstimate_HungAnalysisCannotDelayInputReleaseOrShutdownIndefinitely()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        using var visual = new BlockingVisualLandingEstimator();
        var engine = CreateEngine(input, jump, movement, new FakeMouseDeltaSource(), visual);
        using var cancellation = new CancellationTokenSource();
        var options = AutoStrafeOptions() with
        {
            StrafeMode = BunnyHopStrafeMode.Off,
            UseVisualLandingEstimate = true,
        };
        var session = engine.RunAsync(options, new UpdateRecorder(), cancellation.Token);

        await visual.Started.WaitAsync(TimeSpan.FromSeconds(3));
        var shutdownClock = Stopwatch.StartNew();
        await cancellation.CancelAsync();

        try
        {
            Assert.Equal(BunnyHopOutcome.Stopped, await session.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.True(shutdownClock.Elapsed < TimeSpan.FromSeconds(1.5));
            Assert.Equal(1, jump.ReleaseCount);
            Assert.Equal(1, movement.ReleaseAllCount);
        }
        finally
        {
            visual.Release();
            await visual.Completed.WaitAsync(TimeSpan.FromSeconds(2));
        }
    }

    [Fact]
    public async Task RunAsync_RejectsConcurrentSessionWithoutReleasingTheOwnerInputs()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        var engine = CreateEngine(input, jump, movement, new FakeMouseDeltaSource());
        using var firstCancellation = new CancellationTokenSource();

        var first = engine.RunAsync(AutoStrafeOptions(), new UpdateRecorder(), firstCancellation.Token);
        await WaitUntilAsync(() => jump.PulseCount >= 1);

        var secondUpdates = new UpdateRecorder();
        var second = await engine.RunAsync(AutoStrafeOptions(), secondUpdates, CancellationToken.None);

        Assert.Equal(BunnyHopOutcome.Failed, second);
        Assert.Equal(0, jump.ReleaseCount);
        Assert.Equal(0, movement.ReleaseAllCount);
        Assert.Contains(secondUpdates.Items, update => update.Message?.Contains("một phiên đang chạy") == true);

        await firstCancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await first);
        Assert.Equal(1, jump.ReleaseCount);
        Assert.Equal(1, movement.ReleaseAllCount);
    }

    [Fact]
    public async Task AutoStrafe_RejectsStaleDeltaAndReleasesAfterMotionTimeout()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var engine = CreateEngine(input, new RecordingJumpSender(), movement, mouse);
        using var cancellation = new CancellationTokenSource();

        var session = engine.RunAsync(AutoStrafeOptions(), new UpdateRecorder(), cancellation.Token);
        await Task.Delay(15);
        mouse.Add(-20, Stopwatch.GetTimestamp() - FrameTicks(500));
        await Task.Delay(15);
        Assert.Equal(MovementKeys.None, movement.Current);

        mouse.Add(20);
        await WaitUntilAsync(() => movement.Current == MovementKeys.Right);
        await WaitUntilAsync(() => movement.Current == MovementKeys.None);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
    }

    [Fact]
    public async Task AutoStrafe_MessagePumpHealthFailureStopsAndReleases()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        var movement = new RecordingMovementSender();
        var mouse = new FakeMouseDeltaSource();
        var updates = new UpdateRecorder();
        var engine = CreateEngine(input, jump, movement, mouse);

        var session = engine.RunAsync(AutoStrafeOptions(), updates, CancellationToken.None);
        await WaitUntilAsync(() => jump.PulseCount >= 1);
        mouse.IsHealthy = false;

        Assert.Equal(BunnyHopOutcome.Failed, await session);
        Assert.Contains(updates.Items, update => update.Message?.Contains("Raw Input đã dừng") == true);
        Assert.Equal(1, jump.ReleaseCount);
        Assert.Equal(1, movement.ReleaseAllCount);
    }

    [Fact]
    public async Task AutoStrafeDisabled_DoesNotObserveFaultedRawInputSource()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var jump = new RecordingJumpSender();
        using var mouse = new FakeMouseDeltaSource(
            Task.FromException(new InvalidOperationException("must stay unobserved")))
        {
            IsHealthy = false,
        };
        var engine = CreateEngine(input, jump, new RecordingMovementSender(), mouse);
        using var cancellation = new CancellationTokenSource();
        var options = AutoStrafeOptions() with { StrafeMode = BunnyHopStrafeMode.Off };

        var session = engine.RunAsync(options, new UpdateRecorder(), cancellation.Token);
        await WaitUntilAsync(() => jump.PulseCount >= 2);
        await cancellation.CancelAsync();

        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        await Assert.ThrowsAsync<InvalidOperationException>(() => mouse.Ready);
    }

    [Fact]
    public async Task Options_RejectNonFiniteVisualConfidenceAndReleaseSessionGate()
    {
        var engine = CreateEngine(
            new FakeInputState(),
            new RecordingJumpSender(),
            new RecordingMovementSender(),
            new FakeMouseDeltaSource());
        var invalid = AutoStrafeOptions() with { MinimumVisualConfidence = double.NaN };

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => engine.RunAsync(invalid, new UpdateRecorder(), CancellationToken.None));

        using var cancellation = new CancellationTokenSource();
        var validSession = engine.RunAsync(
            AutoStrafeOptions() with { StrafeMode = BunnyHopStrafeMode.Off },
            new UpdateRecorder(),
            cancellation.Token);
        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await validSession);
    }

    private static BunnyHopEngine CreateEngine(
        IBunnyHopInputState input,
        IJumpInputSender jump,
        IStraightComboInputSender movement,
        IMouseDeltaSource mouse,
        IVisualLandingEstimator? visual = null) =>
        new(input, jump, movement, mouse, visual ?? new FakeVisualLandingEstimator());

    private static BunnyHopOptions AutoStrafeOptions() => new()
    {
        ActivationKey = BunnyHopActivationKey.Mouse4,
        JumpInterval = TimeSpan.FromMilliseconds(8),
        PollInterval = TimeSpan.FromMilliseconds(1),
        ProgressInterval = TimeSpan.FromMilliseconds(50),
        RequireCs2Foreground = true,
        StrafeMode = BunnyHopStrafeMode.FollowPhysicalMouse,
        StrafeDeadZone = 1,
        StrafeReleaseDelay = TimeSpan.FromMilliseconds(120),
    };

    private static BunnyHopOptions StraightComboOptions() => AutoStrafeOptions() with
    {
        StrafeMode = BunnyHopStrafeMode.AutomaticStraightLine,
        StraightComboSensitivity = 1d,
        StraightComboDirectionHold = TimeSpan.FromMilliseconds(32),
        StraightComboMouseStepInterval = TimeSpan.FromMilliseconds(2),
        StraightComboMaximumMouseStep = 24,
        StraightComboResumeDelay = TimeSpan.FromMilliseconds(4),
    };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!condition())
        {
            await Task.Delay(5, timeout.Token);
        }
    }

    private static long FrameTicks(int milliseconds) =>
        checked((long)Math.Ceiling(Stopwatch.Frequency * milliseconds / 1000d));

    private sealed class FakeInputState : IBunnyHopInputState
    {
        private int _activationKeyDown;
        private int _cs2Foreground;
        private int _forwardKeyDown;

        public bool ActivationKeyDown
        {
            get => Volatile.Read(ref _activationKeyDown) != 0;
            set => Volatile.Write(ref _activationKeyDown, value ? 1 : 0);
        }

        public bool Cs2Foreground
        {
            get => Volatile.Read(ref _cs2Foreground) != 0;
            set => Volatile.Write(ref _cs2Foreground, value ? 1 : 0);
        }

        public bool ForwardKeyDown
        {
            get => Volatile.Read(ref _forwardKeyDown) != 0;
            set => Volatile.Write(ref _forwardKeyDown, value ? 1 : 0);
        }

        public bool IsActivationKeyDown(BunnyHopActivationKey key) => ActivationKeyDown;

        public bool IsCs2Foreground() => Cs2Foreground;

        public bool IsForwardKeyDown() => ForwardKeyDown;
    }

    private sealed class RecordingJumpSender : IJumpInputSender
    {
        private readonly ConcurrentQueue<long> _pulseTimestamps = new();
        private int _pulseCount;
        private int _releaseCount;

        public int PulseCount => Volatile.Read(ref _pulseCount);

        public int ReleaseCount => Volatile.Read(ref _releaseCount);

        public IReadOnlyList<long> PulseTimestamps => _pulseTimestamps.ToArray();

        public bool TryPulseJump()
        {
            _pulseTimestamps.Enqueue(Stopwatch.GetTimestamp());
            Interlocked.Increment(ref _pulseCount);
            return true;
        }

        public void ReleaseJump() => Interlocked.Increment(ref _releaseCount);
    }

    private sealed class RecordingMovementSender : IStraightComboInputSender
    {
        private readonly object _gate = new();
        private MovementKeys _current;
        private int _releaseAllCount;
        private readonly ConcurrentQueue<(MovementKeys Movement, int DeltaX)> _comboSteps = new();
        private readonly ConcurrentQueue<MovementKeys> _setRequests = new();

        public MovementKeys Current
        {
            get
            {
                lock (_gate)
                {
                    return _current;
                }
            }
        }

        public int ReleaseAllCount => Volatile.Read(ref _releaseAllCount);

        public bool FailTrySet { get; set; }

        public bool FailComboStep { get; set; }

        public IReadOnlyCollection<(MovementKeys Movement, int DeltaX)> ComboSteps => _comboSteps.ToArray();

        public IReadOnlyCollection<MovementKeys> SetRequests => _setRequests.ToArray();

        public bool TrySet(MovementKeys desired)
        {
            lock (_gate)
            {
                if (FailTrySet)
                {
                    return false;
                }

                _setRequests.Enqueue(desired);
                _current = desired;
                return true;
            }
        }

        public bool TryApplyStep(MovementKeys desired, int horizontalMouseDelta)
        {
            if (horizontalMouseDelta == 0 || Math.Abs((long)horizontalMouseDelta) > 64L)
            {
                throw new ArgumentOutOfRangeException(nameof(horizontalMouseDelta));
            }

            lock (_gate)
            {
                if (FailComboStep)
                {
                    return false;
                }

                _current = desired;
                _comboSteps.Enqueue((desired, horizontalMouseDelta));
                return true;
            }
        }

        public void ReleaseAll()
        {
            lock (_gate)
            {
                _current = MovementKeys.None;
            }

            Interlocked.Increment(ref _releaseAllCount);
        }
    }

    private sealed class FakeMouseDeltaSource : IMouseDeltaSource
    {
        private readonly object _gate = new();
        private readonly Task _ready;
        private long _x;
        private long _sampleCount;
        private long _lastTimestamp;
        private long _latestSignedX;
        private int _readyReadCount;

        public FakeMouseDeltaSource(Task? ready = null)
        {
            _ready = ready ?? Task.CompletedTask;
        }

        public Task Ready
        {
            get
            {
                Interlocked.Increment(ref _readyReadCount);
                return _ready;
            }
        }

        public int ReadyReadCount => Volatile.Read(ref _readyReadCount);

        public bool IsHealthy { get; set; } = true;

        public void Add(long x, long timestamp = 0)
        {
            lock (_gate)
            {
                AddCore(x, timestamp);
            }
        }

        public void AddBatch(params long[] deltas)
        {
            lock (_gate)
            {
                foreach (var delta in deltas)
                {
                    AddCore(delta, timestamp: 0);
                }
            }
        }

        public MouseDelta Drain()
        {
            lock (_gate)
            {
                var x = _x;
                var timestamp = _lastTimestamp == 0 ? Stopwatch.GetTimestamp() : _lastTimestamp;
                var sampleCount = _sampleCount;
                var latestSignedX = _latestSignedX;
                _x = 0;
                _sampleCount = 0;
                _lastTimestamp = 0;
                _latestSignedX = 0;
                return sampleCount == 0
                    ? default
                    : new MouseDelta(x, 0, sampleCount, timestamp, latestSignedX);
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _x = 0;
                _sampleCount = 0;
                _lastTimestamp = 0;
                _latestSignedX = 0;
            }
        }

        private void AddCore(long x, long timestamp)
        {
            _x += x;
            _sampleCount++;
            _lastTimestamp = timestamp;
            if (x != 0)
            {
                _latestSignedX = _latestSignedX != 0 && Math.Sign(_latestSignedX) == Math.Sign(x)
                    ? _latestSignedX + x
                    : x;
            }
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeVisualLandingEstimator : IVisualLandingEstimator
    {
        private readonly Func<VisualLandingObservation> _factory;
        private int _analyzeCount;

        public FakeVisualLandingEstimator(Func<VisualLandingObservation>? factory = null)
        {
            _factory = factory ?? (() => VisualLandingObservation.Unknown(
                Stopwatch.GetTimestamp(),
                isSupported: true,
                isValid: true,
                "test-unknown"));
        }

        public int AnalyzeCount => Volatile.Read(ref _analyzeCount);

        public VisualLandingObservation Analyze()
        {
            Interlocked.Increment(ref _analyzeCount);
            return _factory();
        }

        public void Reset()
        {
        }
    }

    private sealed class BlockingVisualLandingEstimator : IVisualLandingEstimator, IDisposable
    {
        private readonly ManualResetEventSlim _release = new(initialState: false);
        private readonly TaskCompletionSource _started =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _completed =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public Task Completed => _completed.Task;

        public VisualLandingObservation Analyze()
        {
            _started.TrySetResult();
            try
            {
                _release.Wait();
                return VisualLandingObservation.Unknown(
                    Stopwatch.GetTimestamp(),
                    isSupported: true,
                    isValid: false,
                    "released-test-analysis");
            }
            finally
            {
                _completed.TrySetResult();
            }
        }

        public void Reset()
        {
        }

        public void Release() => _release.Set();

        public void Dispose()
        {
            _release.Set();
            _release.Dispose();
        }
    }

    private sealed class UpdateRecorder : IProgress<BunnyHopUpdate>
    {
        private readonly ConcurrentQueue<BunnyHopUpdate> _items = new();

        public IReadOnlyCollection<BunnyHopUpdate> Items => _items.ToArray();

        public void Report(BunnyHopUpdate value) => _items.Enqueue(value);

        public Task WaitForPhaseAsync(BunnyHopPhase phase) =>
            WaitUntilAsync(() => _items.Any(update => update.Phase == phase));
    }
}
