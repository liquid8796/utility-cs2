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

    [Fact]
    public void TryApplyStep_BatchesDirectionTransitionBeforeSignedMouseMove()
    {
        var native = new RecordingNativeBatchSender();
        using var sender = new WindowsJumpInputSender(native.Send);

        Assert.True(sender.TryApplyStep(MovementKeys.Left, -64));
        Assert.True(sender.TryApplyStep(MovementKeys.Right, 64));

        Assert.Collection(
            native.Calls,
            call => Assert.Equal(
                [KeyDown(0x1E), MouseMove(-64)],
                call),
            call => Assert.Equal(
                [KeyUp(0x1E), KeyDown(0x20), MouseMove(64)],
                call));
    }

    [Fact]
    public void TryApplyStep_AllowsCounterSteerMouseSignForMemoryRouteRecovery()
    {
        var native = new RecordingNativeBatchSender();
        using var sender = new WindowsJumpInputSender(native.Send);

        Assert.True(sender.TryApplyStep(MovementKeys.Right, -7));
        Assert.True(sender.TryApplyStep(MovementKeys.Left, 5));
        Assert.True(sender.TryApplyStep(MovementKeys.None, -3));

        Assert.Collection(
            native.Calls,
            call => Assert.Equal([KeyDown(0x20), MouseMove(-7)], call),
            call => Assert.Equal(
                [KeyUp(0x20), KeyDown(0x1E), MouseMove(5)],
                call),
            call => Assert.Equal([KeyUp(0x1E), MouseMove(-3)], call));
    }

    [Fact]
    public void NativeMouseMove_IsRelativeHorizontalNonCoalescedAndMarked()
    {
        var descriptor = WindowsJumpInputSender.DescribeMouseInput(-13);

        Assert.Equal(0u, descriptor.Type);
        Assert.Equal(-13, descriptor.X);
        Assert.Equal(0, descriptor.Y);
        Assert.Equal(0x2001u, descriptor.Flags);
        Assert.Equal(
            new UIntPtr(WindowsJumpInputSender.SyntheticMouseExtraInformation),
            descriptor.ExtraInfo);
    }

    [Fact]
    public void TryApplyStep_PartialPrefixTracksAcceptedKeyAndFailsSafeRelease()
    {
        var native = new RecordingNativeBatchSender(1);
        using var sender = new WindowsJumpInputSender(native.Send);

        Assert.False(sender.TryApplyStep(MovementKeys.Left, -5));
        sender.ReleaseAll();

        Assert.Collection(
            native.Calls,
            call => Assert.Equal([KeyDown(0x1E), MouseMove(-5)], call),
            call => Assert.Equal([KeyUp(0x1E)], call));
    }

    [Theory]
    [InlineData(MovementKeys.Left, 0)]
    [InlineData(MovementKeys.Left, -65)]
    [InlineData(MovementKeys.Right, 65)]
    [InlineData(MovementKeys.Left, -256)]
    [InlineData(MovementKeys.Right, 256)]
    [InlineData(MovementKeys.Left, int.MinValue)]
    public void TryApplyStep_RejectsUnsafeDirectionOrDelta(MovementKeys movement, int delta)
    {
        var native = new RecordingNativeBatchSender();
        using var sender = new WindowsJumpInputSender(native.Send);

        Assert.ThrowsAny<ArgumentException>(() => sender.TryApplyStep(movement, delta));
        Assert.Empty(native.Calls);
    }

    private static WindowsJumpInputSender.KeyboardStroke Down(ushort scanCode) => new(scanCode, IsKeyUp: false);

    private static WindowsJumpInputSender.KeyboardStroke Up(ushort scanCode) => new(scanCode, IsKeyUp: true);

    private static WindowsJumpInputSender.InputStroke KeyDown(ushort scanCode) =>
        WindowsJumpInputSender.InputStroke.Keyboard(Down(scanCode));

    private static WindowsJumpInputSender.InputStroke KeyUp(ushort scanCode) =>
        WindowsJumpInputSender.InputStroke.Keyboard(Up(scanCode));

    private static WindowsJumpInputSender.InputStroke MouseMove(int delta) =>
        WindowsJumpInputSender.InputStroke.MouseMove(delta);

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

    private sealed class RecordingNativeBatchSender
    {
        public RecordingNativeBatchSender(params uint[] results)
        {
            Results = new Queue<uint>(results);
        }

        public List<WindowsJumpInputSender.InputStroke[]> Calls { get; } = [];

        public Queue<uint> Results { get; }

        public uint Send(IReadOnlyList<WindowsJumpInputSender.InputStroke> strokes)
        {
            Calls.Add(strokes.ToArray());
            return Results.TryDequeue(out var result) ? result : (uint)strokes.Count;
        }
    }
}
