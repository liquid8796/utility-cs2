using System.Collections.Concurrent;
using System.ComponentModel;
using CS2Utility.Core.Services.BunnyHop;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class WindowsHighResolutionTickSchedulerTests
{
    [Fact]
    public async Task WaitForNextTickAsync_ArmsIndependentOneShotsWithoutPeriodicCatchUp()
    {
        using var timer = new FakeOneShotTimer(isHighResolution: true);
        using var scheduler = CreateScheduler(timer);

        var first = scheduler.WaitForNextTickAsync(TimeSpan.FromMilliseconds(2), CancellationToken.None);
        Assert.True(timer.WaitForArmCount(1));
        Assert.False(first.IsCompleted);

        timer.Fire();
        await first.AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(20);
        Assert.Equal(1, timer.ArmCount);

        var second = scheduler.WaitForNextTickAsync(TimeSpan.FromMilliseconds(7), CancellationToken.None);
        Assert.True(timer.WaitForArmCount(2));
        Assert.False(second.IsCompleted);
        timer.Fire();
        await second.AsTask().WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(
            [TimeSpan.FromMilliseconds(2), TimeSpan.FromMilliseconds(7)],
            timer.ArmedDelays);
    }

    [Fact]
    public async Task Cancellation_PreemptsPendingTimerAndSchedulerCanBeReused()
    {
        using var timer = new FakeOneShotTimer(isHighResolution: true);
        using var scheduler = CreateScheduler(timer);
        using var cancellation = new CancellationTokenSource();

        var pending = scheduler.WaitForNextTickAsync(TimeSpan.FromMinutes(1), cancellation.Token);
        Assert.True(timer.WaitForArmCount(1));

        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => pending.AsTask().WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.True(timer.CancelCount >= 1);

        var next = scheduler.WaitForNextTickAsync(TimeSpan.FromMilliseconds(2), CancellationToken.None);
        Assert.True(timer.WaitForArmCount(2));
        timer.Fire();
        await next.AsTask().WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task PreCanceledRequest_NeverArmsNativeTimer()
    {
        using var timer = new FakeOneShotTimer(isHighResolution: true);
        using var scheduler = CreateScheduler(timer);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var pending = scheduler.WaitForNextTickAsync(TimeSpan.FromMilliseconds(2), cancellation.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.AsTask());
        Assert.Equal(0, timer.ArmCount);
    }

    [Fact]
    public async Task Dispose_PreemptsPendingWaitAndClosesTimer()
    {
        // Lặp đủ nhiều để bắt race giữa thread gọi Dispose và worker vừa được
        // Stop đánh thức rồi cleanup native/event handles.
        for (var iteration = 0; iteration < 50; iteration++)
        {
            using var timer = new FakeOneShotTimer(isHighResolution: true);
            var scheduler = CreateScheduler(timer);
            var pending = scheduler.WaitForNextTickAsync(TimeSpan.FromMinutes(1), CancellationToken.None);
            Assert.True(timer.WaitForArmCount(1));

            scheduler.Dispose();

            await Assert.ThrowsAsync<ObjectDisposedException>(
                () => pending.AsTask().WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.True(timer.IsDisposed);
            Assert.Throws<ObjectDisposedException>(
                () => scheduler.WaitForNextTickAsync(TimeSpan.FromMilliseconds(2), CancellationToken.None));
        }
    }

    [Fact]
    public async Task ConcurrentWait_IsRejectedWithoutDisturbingOwnerRequest()
    {
        using var timer = new FakeOneShotTimer(isHighResolution: true);
        using var scheduler = CreateScheduler(timer);
        var owner = scheduler.WaitForNextTickAsync(TimeSpan.FromMilliseconds(2), CancellationToken.None);
        Assert.True(timer.WaitForArmCount(1));

        Assert.Throws<InvalidOperationException>(
            () => scheduler.WaitForNextTickAsync(TimeSpan.FromMilliseconds(2), CancellationToken.None));

        timer.Fire();
        await owner.AsTask().WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void HighResolutionCreationFailure_FallsBackToRegularWaitableTimer()
    {
        using var fallbackTimer = new FakeOneShotTimer(isHighResolution: false);
        var attempts = new List<bool>();
        using var scheduler = new WindowsHighResolutionTickScheduler(highResolution =>
        {
            attempts.Add(highResolution);
            if (highResolution)
            {
                throw new Win32Exception(87, "high-resolution flag unavailable");
            }

            return fallbackTimer;
        });

        Assert.False(scheduler.IsHighResolution);
        Assert.Equal([true, false], attempts);
    }

    [Fact]
    public async Task NativeScheduler_CompletesShortOneShotWithoutTimingThresholdAssumption()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var scheduler = new WindowsHighResolutionTickScheduler();

        await scheduler
            .WaitForNextTickAsync(TimeSpan.FromMilliseconds(2), CancellationToken.None)
            .AsTask()
            .WaitAsync(TimeSpan.FromSeconds(3));
    }

    private static WindowsHighResolutionTickScheduler CreateScheduler(FakeOneShotTimer timer) =>
        new(_ => timer);

    private sealed class FakeOneShotTimer(bool isHighResolution)
        : WindowsHighResolutionTickScheduler.IOneShotWaitableTimer
    {
        private readonly AutoResetEvent _signal = new(initialState: false);
        private readonly ConcurrentQueue<TimeSpan> _armedDelays = new();
        private int _armCount;
        private int _cancelCount;
        private int _disposed;

        public bool IsHighResolution { get; } = isHighResolution;

        public WaitHandle Signal => _signal;

        public int ArmCount => Volatile.Read(ref _armCount);

        public int CancelCount => Volatile.Read(ref _cancelCount);

        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        public IReadOnlyCollection<TimeSpan> ArmedDelays => _armedDelays.ToArray();

        public void ArmRelative(TimeSpan delay)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            _signal.Reset();
            _armedDelays.Enqueue(delay);
            Interlocked.Increment(ref _armCount);
        }

        public void Cancel()
        {
            Interlocked.Increment(ref _cancelCount);
            _signal.Reset();
        }

        public void Fire() => _signal.Set();

        public bool WaitForArmCount(int expected) =>
            SpinWait.SpinUntil(() => ArmCount >= expected, TimeSpan.FromSeconds(3));

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _signal.Dispose();
            }
        }
    }
}
