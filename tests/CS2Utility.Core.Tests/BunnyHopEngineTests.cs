using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;
using CS2Utility.Core.Services.BunnyHop;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class BunnyHopEngineTests
{
    [Fact]
    public async Task RunAsync_PulsesOnlyWhileHeldAndCs2IsForeground()
    {
        var input = new FakeInputState { ActivationKeyDown = true };
        var sender = new RecordingJumpSender();
        var updates = new UpdateRecorder();
        var engine = new BunnyHopEngine(input, sender);
        using var cancellation = new CancellationTokenSource();

        var session = engine.RunAsync(TestOptions(), updates, cancellation.Token);
        await updates.WaitForPhaseAsync(BunnyHopPhase.WaitingForGame);
        Assert.Equal(0, sender.PulseCount);

        input.Cs2Foreground = true;
        await WaitUntilAsync(() => sender.PulseCount >= 2);

        input.Cs2Foreground = false;
        await updates.WaitForPhaseAsync(BunnyHopPhase.Paused);
        var countWhenPaused = sender.PulseCount;
        await Task.Delay(30);
        Assert.Equal(countWhenPaused, sender.PulseCount);

        await cancellation.CancelAsync();
        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        Assert.Equal(1, sender.ReleaseCount);
    }

    [Fact]
    public async Task RunAsync_CanRunWithoutForegroundRequirement()
    {
        var input = new FakeInputState { ActivationKeyDown = true };
        var sender = new RecordingJumpSender();
        var engine = new BunnyHopEngine(input, sender);
        using var cancellation = new CancellationTokenSource();

        var options = TestOptions() with { RequireCs2Foreground = false };
        var session = engine.RunAsync(options, new UpdateRecorder(), cancellation.Token);

        await WaitUntilAsync(() => sender.PulseCount >= 2);
        await cancellation.CancelAsync();

        Assert.Equal(BunnyHopOutcome.Stopped, await session);
        Assert.True(sender.PulseCount >= 2);
        Assert.Equal(1, sender.ReleaseCount);
    }

    [Fact]
    public async Task RunAsync_SendInputFailureReturnsFailedAndReleasesSpace()
    {
        var input = new FakeInputState
        {
            ActivationKeyDown = true,
            Cs2Foreground = true,
        };
        var sender = new RecordingJumpSender { PulseSucceeds = false };
        var updates = new UpdateRecorder();
        var engine = new BunnyHopEngine(input, sender);

        var outcome = await engine.RunAsync(TestOptions(), updates, CancellationToken.None);

        Assert.Equal(BunnyHopOutcome.Failed, outcome);
        Assert.Contains(updates.Items, update => update.Phase == BunnyHopPhase.Failed);
        Assert.Equal(BunnyHopPhase.Failed, updates.Items[^1].Phase);
        Assert.Equal(1, sender.ReleaseCount);
    }

    [Fact]
    public async Task RunAsync_AlreadyCancelledStillReleasesSpace()
    {
        var sender = new RecordingJumpSender();
        var engine = new BunnyHopEngine(new FakeInputState(), sender);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var outcome = await engine.RunAsync(TestOptions(), new UpdateRecorder(), cancellation.Token);

        Assert.Equal(BunnyHopOutcome.Stopped, outcome);
        Assert.Equal(1, sender.ReleaseCount);
        Assert.Equal(0, sender.PulseCount);
    }

    private static BunnyHopOptions TestOptions() => new()
    {
        ActivationKey = BunnyHopActivationKey.Mouse4,
        JumpInterval = TimeSpan.FromMilliseconds(4),
        PollInterval = TimeSpan.FromMilliseconds(1),
        ProgressInterval = TimeSpan.FromMilliseconds(50),
        RequireCs2Foreground = true,
    };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (!condition())
        {
            await Task.Delay(5, timeout.Token);
        }
    }

    private sealed class FakeInputState : IBunnyHopInputState
    {
        private int _activationKeyDown;
        private int _cs2Foreground;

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

        public bool IsActivationKeyDown(BunnyHopActivationKey key) => ActivationKeyDown;

        public bool IsCs2Foreground() => Cs2Foreground;

        public bool IsForwardKeyDown() => false;
    }

    private sealed class RecordingJumpSender : IJumpInputSender
    {
        private int _pulseCount;
        private int _releaseCount;

        public bool PulseSucceeds { get; init; } = true;

        public int PulseCount => Volatile.Read(ref _pulseCount);

        public int ReleaseCount => Volatile.Read(ref _releaseCount);

        public bool TryPulseJump()
        {
            if (!PulseSucceeds)
            {
                return false;
            }

            Interlocked.Increment(ref _pulseCount);
            return true;
        }

        public void ReleaseJump() => Interlocked.Increment(ref _releaseCount);
    }

    private sealed class UpdateRecorder : IProgress<BunnyHopUpdate>
    {
        private readonly object _gate = new();

        public List<BunnyHopUpdate> Items { get; } = [];

        public void Report(BunnyHopUpdate value)
        {
            lock (_gate)
            {
                Items.Add(value);
            }
        }

        public async Task WaitForPhaseAsync(BunnyHopPhase phase)
        {
            await WaitUntilAsync(
                () =>
                {
                    lock (_gate)
                    {
                        return Items.Any(update => update.Phase == phase);
                    }
                });
        }
    }
}
