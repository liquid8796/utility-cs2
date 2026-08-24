using System.Runtime.InteropServices;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services.BunnyHop;

/// <summary>
/// Phát scan code vật lý của Space/A/D/Ctrl qua SendInput; không inject hay đụng
/// memory game. Sender chỉ nhả các phím movement mà chính nó đã nhấn xuống.
/// </summary>
public sealed class WindowsJumpInputSender : IJumpInputSender, IStraightComboInputSender, IDisposable
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const ushort SpaceScanCode = 0x39;
    private const ushort LeftScanCode = 0x1E;
    private const ushort RightScanCode = 0x20;
    private const ushort DuckScanCode = 0x1D;
    private const uint KeyEventKeyUp = 0x0002;
    private const uint KeyEventScanCode = 0x0008;
    private const uint MouseEventMove = 0x0001;
    private const uint MouseEventMoveNoCoalesce = 0x2000;
    private const int MaximumHorizontalMouseStep = 64;

    // ASCII "CS2U". Raw Input dùng marker này để bỏ packet do chính tool phát.
    internal const uint SyntheticMouseExtraInformation = 0x43533255;

    private static readonly int InputSize = Marshal.SizeOf<Input>();

    private readonly object _gate = new();
    private readonly NativeBatchSender _sendBatch;

    private MovementKeys _heldMovement;
    private bool _disposed;

    public WindowsJumpInputSender()
        : this(SendNativeBatch)
    {
    }

    internal WindowsJumpInputSender(KeyboardBatchSender sendBatch)
        : this(strokes => AdaptKeyboardBatch(sendBatch, strokes))
    {
    }

    internal WindowsJumpInputSender(NativeBatchSender sendBatch)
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

            InputStroke[] strokes =
            [
                InputStroke.Keyboard(new(SpaceScanCode, IsKeyUp: false)),
                InputStroke.Keyboard(new(SpaceScanCode, IsKeyUp: true)),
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
            var strokes = transitions
                .Select(static transition => InputStroke.Keyboard(transition.Stroke))
                .ToArray();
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

    public bool TryApplyStep(MovementKeys desired, int horizontalMouseDelta)
    {
        ValidateStraightComboStep(desired, horizontalMouseDelta);

        lock (_gate)
        {
            if (_disposed)
            {
                return false;
            }

            var transitions = BuildMovementTransitions(_heldMovement, desired);
            var strokes = new List<InputStroke>(transitions.Count + 1);
            strokes.AddRange(transitions.Select(static transition => InputStroke.Keyboard(transition.Stroke)));
            strokes.Add(InputStroke.MouseMove(horizontalMouseDelta));

            var sent = Math.Min(_sendBatch(strokes), (uint)strokes.Count);
            ApplyMovementPrefix(transitions, Math.Min(sent, (uint)transitions.Count));
            if (sent == strokes.Count)
            {
                return true;
            }

            // Mouse MOVE không có trạng thái giữ. Với bất kỳ prefix lỗi nào, nhả
            // toàn bộ A/D đã được nhận rồi kết thúc phiên ở engine.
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
        InputStroke[] strokes = [InputStroke.Keyboard(new(SpaceScanCode, IsKeyUp: true))];
        _ = _sendBatch(strokes);
    }

    private void ReleaseOwnedMovementLocked()
    {
        if (_heldMovement == MovementKeys.None)
        {
            return;
        }

        var transitions = BuildMovementTransitions(_heldMovement, MovementKeys.None);
        var strokes = transitions
            .Select(static transition => InputStroke.Keyboard(transition.Stroke))
            .ToArray();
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

    private static void ValidateStraightComboStep(MovementKeys desired, int horizontalMouseDelta)
    {
        if (desired is not MovementKeys.None and not MovementKeys.Left and not MovementKeys.Right)
        {
            throw new ArgumentException("Combo chuột chỉ hỗ trợ neutral, A hoặc D.", nameof(desired));
        }

        if (horizontalMouseDelta == 0 || Math.Abs((long)horizontalMouseDelta) > MaximumHorizontalMouseStep)
        {
            throw new ArgumentOutOfRangeException(
                nameof(horizontalMouseDelta),
                horizontalMouseDelta,
                $"Mouse delta phải khác 0 và có trị tuyệt đối không quá {MaximumHorizontalMouseStep}.");
        }

        // Memory route recovery đôi khi phải counter-steer: ví dụ giữ D để kéo
        // velocity về route trong khi camera còn quay trái. Vì vậy dấu mouse không
        // được buộc cứng theo A/D; planner mặc định vẫn tự phát cặp cùng dấu cũ.
    }

    private static uint AdaptKeyboardBatch(
        KeyboardBatchSender sendBatch,
        IReadOnlyList<InputStroke> strokes)
    {
        if (strokes.Any(static stroke => stroke.Kind != InputStrokeKind.Keyboard))
        {
            throw new InvalidOperationException("Keyboard-only test sender không hỗ trợ mouse MOVE.");
        }

        return sendBatch(strokes.Select(static stroke => stroke.KeyboardStroke).ToArray());
    }

    private static uint SendNativeBatch(IReadOnlyList<InputStroke> strokes)
    {
        var inputs = strokes.Select(static stroke => stroke.Kind switch
        {
            InputStrokeKind.Keyboard => KeyboardInput(stroke.KeyboardStroke),
            InputStrokeKind.MouseMove => MouseInput(stroke.MouseDeltaX),
            _ => throw new ArgumentOutOfRangeException(nameof(strokes)),
        }).ToArray();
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

    private static Input MouseInput(int horizontalDelta) => new()
    {
        Type = InputMouse,
        Data = new InputUnion
        {
            Mouse = new MouseInputData
            {
                X = horizontalDelta,
                Y = 0,
                Flags = MouseEventMove | MouseEventMoveNoCoalesce,
                ExtraInfo = new UIntPtr(SyntheticMouseExtraInformation),
            },
        },
    };

    internal static MouseInputDescriptor DescribeMouseInput(int horizontalDelta)
    {
        var input = MouseInput(horizontalDelta);
        return new MouseInputDescriptor(
            input.Type,
            input.Data.Mouse.X,
            input.Data.Mouse.Y,
            input.Data.Mouse.Flags,
            input.Data.Mouse.ExtraInfo);
    }

    internal delegate uint KeyboardBatchSender(IReadOnlyList<KeyboardStroke> strokes);

    internal delegate uint NativeBatchSender(IReadOnlyList<InputStroke> strokes);

    internal readonly record struct KeyboardStroke(ushort ScanCode, bool IsKeyUp);

    internal readonly record struct MouseInputDescriptor(
        uint Type,
        int X,
        int Y,
        uint Flags,
        UIntPtr ExtraInfo);

    internal enum InputStrokeKind
    {
        Keyboard,
        MouseMove,
    }

    internal readonly record struct InputStroke(
        InputStrokeKind Kind,
        KeyboardStroke KeyboardStroke,
        int MouseDeltaX)
    {
        internal static InputStroke Keyboard(KeyboardStroke stroke) =>
            new(InputStrokeKind.Keyboard, stroke, MouseDeltaX: 0);

        internal static InputStroke MouseMove(int horizontalDelta) =>
            new(InputStrokeKind.MouseMove, default, horizontalDelta);
    }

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
