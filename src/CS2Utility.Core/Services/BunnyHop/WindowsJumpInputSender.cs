using System.Runtime.InteropServices;
using CS2Utility.Core.Abstractions;

namespace CS2Utility.Core.Services.BunnyHop;

/// <summary>Phát scan code vật lý của Space qua SendInput; không inject hay đụng memory game.</summary>
public sealed class WindowsJumpInputSender : IJumpInputSender
{
    private const uint InputKeyboard = 1;
    private const ushort SpaceScanCode = 0x39;
    private const uint KeyEventKeyUp = 0x0002;
    private const uint KeyEventScanCode = 0x0008;

    private static readonly int InputSize = Marshal.SizeOf<Input>();

    public bool TryPulseJump()
    {
        var inputs = new[]
        {
            KeyboardInput(KeyEventScanCode),
            KeyboardInput(KeyEventScanCode | KeyEventKeyUp),
        };

        return SendInput((uint)inputs.Length, inputs, InputSize) == inputs.Length;
    }

    public void ReleaseJump()
    {
        var input = new[] { KeyboardInput(KeyEventScanCode | KeyEventKeyUp) };
        _ = SendInput(1, input, InputSize);
    }

    private static Input KeyboardInput(uint flags) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion
        {
            Keyboard = new KeyboardInputData
            {
                ScanCode = SpaceScanCode,
                Flags = flags,
            },
        },
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        // Mouse giữ union đúng kích thước native INPUT (40 byte trên x64).
        [FieldOffset(0)]
        public MouseInputData Mouse;

        [FieldOffset(0)]
        public KeyboardInputData Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInputData
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInputData
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputCount, Input[] inputs, int inputSize);
}
