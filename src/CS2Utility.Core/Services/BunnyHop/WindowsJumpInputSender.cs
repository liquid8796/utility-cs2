using System.Runtime.InteropServices;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services.BunnyHop;

/// <summary>
/// Phát scan code vật lý của Space/A/D/Ctrl qua SendInput; không inject hay đụng
/// memory game. Sender chỉ nhả các phím movement mà chính nó đã nhấn xuống.
/// </summary>
public sealed class WindowsJumpInputSender : IJumpInputSender, IMovementInputSender, IDisposable
{
    private const uint InputKeyboard = 1;
    private const ushort SpaceScanCode = 0x39;
    private const ushort LeftScanCode = 0x1E;
    private const ushort RightScanCode = 0x20;
    private const ushort DuckScanCode = 0x1D;
    private const uint KeyEventKeyUp = 0x0002;
    private const uint KeyEventScanCode = 0x0008;

    private static readonly int InputSize = Marshal.SizeOf<Input>();

    private readonly object _gate = new();
    private readonly KeyboardBatchSender _sendBatch;

    private MovementKeys _heldMovement;
    private bool _disposed;

    public WindowsJumpInputSender()
        : this(SendNativeBatch)
    {
    }

    internal WindowsJumpInputSender(KeyboardBatchSender sendBatch)
    {
        ArgumentNullException.ThrowIfNull(sendBatch);
        _sendBatch = sendBatch;
    }

    public bool TryPulseJump()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return false;
            }

            KeyboardStroke[] strokes =
            [
                new(SpaceScanCode, IsKeyUp: false),
                new(SpaceScanCode, IsKeyUp: true),
            ];

            return _sendBatch(strokes) == strokes.Length;
        }
    }

    public void ReleaseJump()
    {
        lock (_gate)
        {
            ReleaseJumpLocked();
        }
    }

    public bool TrySet(MovementKeys desired)
    {
        ValidateMovement(desired);

        lock (_gate)
        {
            if (_disposed)
            {
                return false;
            }

            if (desired == _heldMovement)
            {
                return true;
            }

            var transitions = BuildMovementTransitions(_heldMovement, desired);
            var strokes = transitions.Select(static transition => transition.Stroke).ToArray();
            var sent = Math.Min(_sendBatch(strokes), (uint)transitions.Count);
            ApplyMovementPrefix(transitions, sent);

            if (sent == transitions.Count)
            {
                return true;
            }

            // SendInput có thể nhận một prefix rồi thất bại. Ghi nhận đúng prefix
            // trước khi nhả lại để không bỏ sót phím DOWN mà Windows đã nhận.
            ReleaseOwnedMovementLocked();
            return false;
        }
    }

    public void ReleaseAll()
    {
        lock (_gate)
        {
            ReleaseOwnedMovementLocked();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            ReleaseOwnedMovementLocked();
            ReleaseJumpLocked();
            _disposed = true;
        }
    }

    private void ReleaseJumpLocked()
    {
        KeyboardStroke[] strokes = [new(SpaceScanCode, IsKeyUp: true)];
        _ = _sendBatch(strokes);
    }

    private void ReleaseOwnedMovementLocked()
    {
        if (_heldMovement == MovementKeys.None)
        {
            return;
        }

        var transitions = BuildMovementTransitions(_heldMovement, MovementKeys.None);
        var strokes = transitions.Select(static transition => transition.Stroke).ToArray();
        var sent = Math.Min(_sendBatch(strokes), (uint)transitions.Count);
        ApplyMovementPrefix(transitions, sent);
    }

    private void ApplyMovementPrefix(IReadOnlyList<MovementTransition> transitions, uint sent)
    {
        for (var index = 0; index < sent; index++)
        {
            var transition = transitions[index];
            if (transition.Stroke.IsKeyUp)
            {
                _heldMovement &= ~transition.Key;
            }
            else
            {
                _heldMovement |= transition.Key;
            }
        }
    }

    private static List<MovementTransition> BuildMovementTransitions(MovementKeys held, MovementKeys desired)
    {
        var transitions = new List<MovementTransition>(capacity: 4);
        var released = held & ~desired;
        var pressed = desired & ~held;

        // UP trước DOWN để đổi hướng không có khoảnh khắc A và D cùng được giữ.
        AddTransitions(transitions, released, isKeyUp: true);
        AddTransitions(transitions, pressed, isKeyUp: false);
        return transitions;
    }

    private static void AddTransitions(
        ICollection<MovementTransition> transitions,
        MovementKeys keys,
        bool isKeyUp)
    {
        AddTransition(transitions, keys, MovementKeys.Left, LeftScanCode, isKeyUp);
        AddTransition(transitions, keys, MovementKeys.Right, RightScanCode, isKeyUp);
        AddTransition(transitions, keys, MovementKeys.Duck, DuckScanCode, isKeyUp);
    }

    private static void AddTransition(
        ICollection<MovementTransition> transitions,
        MovementKeys keys,
        MovementKeys key,
        ushort scanCode,
        bool isKeyUp)
    {
        if ((keys & key) != 0)
        {
            transitions.Add(new MovementTransition(key, new KeyboardStroke(scanCode, isKeyUp)));
        }
    }

    private static void ValidateMovement(MovementKeys desired)
    {
        const MovementKeys supported = MovementKeys.Left | MovementKeys.Right | MovementKeys.Duck;
        if ((desired & ~supported) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(desired), desired, "Tập phím movement chứa cờ không được hỗ trợ.");
        }

        if ((desired & (MovementKeys.Left | MovementKeys.Right)) ==
            (MovementKeys.Left | MovementKeys.Right))
        {
            throw new ArgumentException("Không được giữ Left và Right cùng lúc.", nameof(desired));
        }
    }

    private static uint SendNativeBatch(IReadOnlyList<KeyboardStroke> strokes)
    {
        var inputs = strokes.Select(static stroke => KeyboardInput(stroke)).ToArray();
        return SendInput((uint)inputs.Length, inputs, InputSize);
    }

    private static Input KeyboardInput(KeyboardStroke stroke) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion
        {
            Keyboard = new KeyboardInputData
            {
                ScanCode = stroke.ScanCode,
                Flags = KeyEventScanCode | (stroke.IsKeyUp ? KeyEventKeyUp : 0),
            },
        },
    };

    internal delegate uint KeyboardBatchSender(IReadOnlyList<KeyboardStroke> strokes);

    internal readonly record struct KeyboardStroke(ushort ScanCode, bool IsKeyUp);

    private readonly record struct MovementTransition(MovementKeys Key, KeyboardStroke Stroke);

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
