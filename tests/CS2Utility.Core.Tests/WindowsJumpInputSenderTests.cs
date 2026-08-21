using CS2Utility.Core.Models;
using CS2Utility.Core.Services.BunnyHop;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class WindowsJumpInputSenderTests
{
    [Fact]
    public void TrySet_SwitchesDirectionWithUpsBeforeDownsAndTracksDuck()
    {
        var native = new RecordingBatchSender();
        using var sender = new WindowsJumpInputSender(native.Send);

        Assert.True(sender.TrySet(MovementKeys.Left | MovementKeys.Duck));
        Assert.True(sender.TrySet(MovementKeys.Right | MovementKeys.Duck));
        Assert.True(sender.TrySet(MovementKeys.Right | MovementKeys.Duck));
        sender.ReleaseAll();

        Assert.Collection(
            native.Calls,
            call => AssertStrokes(call, Down(0x1E), Down(0x1D)),
            call => AssertStrokes(call, Up(0x1E), Down(0x20)),
            call => AssertStrokes(call, Up(0x20), Up(0x1D)));
    }

    [Fact]
    public void TrySet_RejectsUnsupportedOrOpposingDirectionsWithoutSending()
    {
        var native = new RecordingBatchSender();
        using var sender = new WindowsJumpInputSender(native.Send);

        Assert.Throws<ArgumentException>(() => sender.TrySet(MovementKeys.Left | MovementKeys.Right));
        Assert.Throws<ArgumentOutOfRangeException>(() => sender.TrySet((MovementKeys)8));
        Assert.Empty(native.Calls);
    }

    [Fact]
    public void TrySet_PartialBatchImmediatelyReleasesAcceptedDownPrefix()
    {
        var native = new RecordingBatchSender(1, 1);
        using var sender = new WindowsJumpInputSender(native.Send);

        Assert.False(sender.TrySet(MovementKeys.Left | MovementKeys.Duck));
        sender.ReleaseAll();

        Assert.Collection(
            native.Calls,
            call => AssertStrokes(call, Down(0x1E), Down(0x1D)),
            call => AssertStrokes(call, Up(0x1E)));
    }

    [Fact]
    public void ReleaseAll_RetainsOnlyKeysWhoseKeyUpWasNotAccepted()
    {
        var native = new RecordingBatchSender();
        using var sender = new WindowsJumpInputSender(native.Send);

        Assert.True(sender.TrySet(MovementKeys.Right | MovementKeys.Duck));
        native.Results.Enqueue(1);
        sender.ReleaseAll();
        sender.ReleaseAll();

        Assert.Collection(
            native.Calls,
            call => AssertStrokes(call, Down(0x20), Down(0x1D)),
            call => AssertStrokes(call, Up(0x20), Up(0x1D)),
            call => AssertStrokes(call, Up(0x1D)));
    }

    [Fact]
    public void TryPulseJump_ReturnsFalseForPartialBatchAndReleaseJumpSendsSpaceUp()
    {
        var native = new RecordingBatchSender(1, 1);
        using var sender = new WindowsJumpInputSender(native.Send);

        Assert.False(sender.TryPulseJump());
        sender.ReleaseJump();

        Assert.Collection(
            native.Calls,
            call => AssertStrokes(call, Down(0x39), Up(0x39)),
            call => AssertStrokes(call, Up(0x39)));
    }

    [Fact]
    public void Dispose_ReleasesOwnedMovementAndSpaceOnce()
    {
        var native = new RecordingBatchSender();
        var sender = new WindowsJumpInputSender(native.Send);

        Assert.True(sender.TrySet(MovementKeys.Left));
        sender.Dispose();
        sender.Dispose();

        Assert.False(sender.TrySet(MovementKeys.Right));
        Assert.False(sender.TryPulseJump());
        Assert.Collection(
            native.Calls,
            call => AssertStrokes(call, Down(0x1E)),
            call => AssertStrokes(call, Up(0x1E)),
            call => AssertStrokes(call, Up(0x39)));
    }

    private static WindowsJumpInputSender.KeyboardStroke Down(ushort scanCode) => new(scanCode, IsKeyUp: false);

    private static WindowsJumpInputSender.KeyboardStroke Up(ushort scanCode) => new(scanCode, IsKeyUp: true);

    private static void AssertStrokes(
        IReadOnlyList<WindowsJumpInputSender.KeyboardStroke> actual,
        params WindowsJumpInputSender.KeyboardStroke[] expected) =>
        Assert.Equal(expected, actual);

    private sealed class RecordingBatchSender
    {
        public RecordingBatchSender(params uint[] results)
        {
            Results = new Queue<uint>(results);
        }

        public List<WindowsJumpInputSender.KeyboardStroke[]> Calls { get; } = [];

        public Queue<uint> Results { get; }

        public uint Send(IReadOnlyList<WindowsJumpInputSender.KeyboardStroke> strokes)
        {
            Calls.Add(strokes.ToArray());
            return Results.TryDequeue(out var result) ? result : (uint)strokes.Count;
        }
    }
}
