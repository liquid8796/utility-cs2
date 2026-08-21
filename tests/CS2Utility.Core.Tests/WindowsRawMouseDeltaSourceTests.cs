using CS2Utility.Core.Services.BunnyHop;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class WindowsRawMouseDeltaSourceTests
{
    [Fact]
    public async Task NativeSource_RegistersMessageWindowAndStopsCleanly()
    {
        using var source = new WindowsRawMouseDeltaSource();

        Assert.False(source.IsHealthy);
        await Task.Delay(10);
        Assert.False(source.IsHealthy);

        await source.Ready.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.True(source.IsHealthy);
        Assert.Equal(default, source.Drain());
    }

    [Fact]
    public async Task NativeSource_RejectsSecondProcessOwnerAndReleasesLeaseOnDispose()
    {
        using (var first = new WindowsRawMouseDeltaSource())
        {
            await first.Ready.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(first.IsHealthy);

            using var second = new WindowsRawMouseDeltaSource();
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => second.Ready.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.False(second.IsHealthy);
        }

        using var replacement = new WindowsRawMouseDeltaSource();
        await replacement.Ready.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(replacement.IsHealthy);
    }

    [Fact]
    public void Decoder_ReturnsSignedRelativeMovement()
    {
        var packet = new RawMousePacket(
            Type: 0,
            Flags: 0,
            DeltaX: -17,
            DeltaY: 9,
            Device: new IntPtr(123));

        var accepted = RawMousePacketDecoder.TryGetRelativeDelta(packet, out var x, out var y);

        Assert.True(accepted);
        Assert.Equal(-17, x);
        Assert.Equal(9, y);
    }

    [Theory]
    [InlineData(1u, (ushort)0, 5, 0)]       // keyboard/non-mouse packet
    [InlineData(0u, (ushort)1, 5, 0)]       // absolute pointer coordinates
    [InlineData(0u, (ushort)0, 0, 0)]       // no movement
    public void Decoder_RejectsPacketsThatAreNotRelativeMouseMovement(
        uint type,
        ushort flags,
        int x,
        int y)
    {
        var packet = new RawMousePacket(type, flags, x, y, IntPtr.Zero);

        Assert.False(RawMousePacketDecoder.TryGetRelativeDelta(packet, out _, out _));
    }

    [Fact]
    public void Accumulator_DrainReturnsAtomicAggregateAndClearsIt()
    {
        var accumulator = new RawMouseDeltaAccumulator();
        accumulator.Add(4, -2, 100);
        accumulator.Add(-1, 7, 150);

        var snapshot = accumulator.Drain();

        Assert.Equal(3, snapshot.X);
        Assert.Equal(5, snapshot.Y);
        Assert.Equal(2, snapshot.SampleCount);
        Assert.Equal(150, snapshot.LastTimestamp);
        Assert.True(snapshot.HasMovement);
        Assert.Equal(default, accumulator.Drain());
    }

    [Fact]
    public void Accumulator_ClearDropsAllStaleMovement()
    {
        var accumulator = new RawMouseDeltaAccumulator();
        accumulator.Add(30, 10, 250);

        accumulator.Clear();

        Assert.Equal(default, accumulator.Drain());
    }

    [Fact]
    public void Accumulator_DoesNotLoseConcurrentSamples()
    {
        const int sampleCount = 10_000;
        var accumulator = new RawMouseDeltaAccumulator();

        Parallel.For(0, sampleCount, index => accumulator.Add(1, -1, index + 1));
        var snapshot = accumulator.Drain();

        Assert.Equal(sampleCount, snapshot.X);
        Assert.Equal(-sampleCount, snapshot.Y);
        Assert.Equal(sampleCount, snapshot.SampleCount);
        Assert.InRange(snapshot.LastTimestamp, 1, sampleCount);
    }
}
