using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services.BunnyHop;

/// <summary>
/// Nhận chuyển động chuột tương đối qua Raw Input trên một message-only
/// window riêng. Service chỉ thu thập delta; engine là nơi quyết định foreground
/// và phát phím, nhờ vậy callback Win32 luôn ngắn và không bị block.
/// </summary>
public sealed class WindowsRawMouseDeltaSource : IMouseDeltaSource
{
    private static readonly TimeSpan ThreadExitTimeout = TimeSpan.FromSeconds(3);
    private static readonly ConcurrentDictionary<IntPtr, WindowsRawMouseDeltaSource> Sources = [];
    private static readonly WindowProc WindowProcedure = WindowProcedureThunk;
    private static int ActiveProcessOwner;

    private static readonly uint RawInputDeviceSize = (uint)Marshal.SizeOf<RawInputDevice>();
    private static readonly uint RawInputHeaderSize = (uint)Marshal.SizeOf<RawInputHeader>();
    private static readonly uint RawInputSize = (uint)Marshal.SizeOf<RawInput>();
    private static readonly uint RawMouseSize = (uint)Marshal.SizeOf<RawMouse>();

    private readonly RawMouseDeltaAccumulator _accumulator = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly object _startGate = new();
    private readonly TaskCompletionSource _ready =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Thread? _thread;
    private IntPtr _window;
    private uint _threadId;
    private int _healthState;
    private int _disposed;

    public Task Ready
    {
        get
        {
            EnsureStarted();
            return _ready.Task;
        }
    }

    public bool IsHealthy => Volatile.Read(ref _healthState) == 1;

    public MouseDelta Drain() => _accumulator.Drain();

    public void Clear() => _accumulator.Clear();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stopping.Cancel();

        Thread? thread;
        lock (_startGate)
        {
            thread = _thread;
        }

        if (thread is null)
        {
            _ready.TrySetCanceled(_stopping.Token);
            _stopping.Dispose();
            _accumulator.Clear();
            return;
        }

        // Không join chính message thread nếu Dispose vô tình được gọi từ callback.
        if (Environment.CurrentManagedThreadId != thread.ManagedThreadId &&
            thread.Join(ThreadExitTimeout))
        {
            _stopping.Dispose();
        }

        _accumulator.Clear();
    }

    private void EnsureStarted()
    {
        lock (_startGate)
        {
            if (_thread is not null)
            {
                return;
            }

            if (Volatile.Read(ref _disposed) != 0)
            {
                _ready.TrySetException(new ObjectDisposedException(nameof(WindowsRawMouseDeltaSource)));
                return;
            }

            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "CS2 Raw Mouse",
            };
            _thread.Start();
        }
    }

    private void Run()
    {
        var instance = GetModuleHandle(null);
        var className = $"CS2Utility.RawMouse.{Environment.ProcessId}.{GetCurrentThreadId()}";
        ushort classAtom = 0;
        var window = IntPtr.Zero;
        var rawInputRegistered = false;
        var ownsProcessLease = false;
        CancellationTokenRegistration stopRegistration = default;

        try
        {
            if (Interlocked.CompareExchange(ref ActiveProcessOwner, 1, 0) != 0)
            {
                throw new InvalidOperationException("Process đã có một Raw Input mouse source đang hoạt động.");
            }

            ownsProcessLease = true;

            // PostThreadMessage chỉ hoạt động sau khi thread có message queue.
            _ = PeekMessage(out _, IntPtr.Zero, 0, 0, PeekMessageNoRemove);
            Volatile.Write(ref _threadId, GetCurrentThreadId());
            stopRegistration = _stopping.Token.Register(
                static state => ((WindowsRawMouseDeltaSource)state!).SignalStop(),
                this);
            _stopping.Token.ThrowIfCancellationRequested();

            var windowClass = new WindowClassEx
            {
                Size = (uint)Marshal.SizeOf<WindowClassEx>(),
                WindowProcedure = WindowProcedure,
                Instance = instance,
                ClassName = className,
            };

            classAtom = RegisterClassEx(ref windowClass);
            if (classAtom == 0)
            {
                throw Win32Failure("Không thể đăng ký window class cho Raw Input.");
            }

            _stopping.Token.ThrowIfCancellationRequested();
            window = CreateWindowEx(
                0,
                className,
                string.Empty,
                0,
                0,
                0,
                0,
                0,
                HwndMessage,
                IntPtr.Zero,
                instance,
                IntPtr.Zero);
            if (window == IntPtr.Zero)
            {
                throw Win32Failure("Không thể tạo message-only window cho Raw Input.");
            }

            Sources[window] = this;
            Volatile.Write(ref _window, window);
            _stopping.Token.ThrowIfCancellationRequested();

            var devices = new[]
            {
                new RawInputDevice
                {
                    UsagePage = HidUsagePageGenericDesktop,
                    Usage = HidUsageGenericMouse,
                    Flags = RidevInputSink | RidevDeviceNotify,
                    Target = window,
                },
            };

            if (!RegisterRawInputDevices(devices, 1, RawInputDeviceSize))
            {
                throw Win32Failure("Windows từ chối đăng ký Raw Input cho chuột.");
            }

            rawInputRegistered = true;
            Volatile.Write(ref _healthState, 1);
            _ready.TrySetResult();

            while (true)
            {
                var result = GetMessage(out var message, IntPtr.Zero, 0, 0);
                if (result == 0)
                {
                    if (!_stopping.IsCancellationRequested)
                    {
                        throw new InvalidOperationException("Message loop Raw Input đã dừng ngoài dự kiến.");
                    }

                    break;
                }

                if (result == -1)
                {
                    throw Win32Failure("Message loop của Raw Input bị lỗi.");
                }

                _ = TranslateMessage(ref message);
                _ = DispatchMessage(ref message);
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            Volatile.Write(ref _healthState, 0);
            _ready.TrySetCanceled(_stopping.Token);
        }
        catch (Exception exception)
        {
            Volatile.Write(ref _healthState, 0);
            // Ready có thể đã xong nếu message loop hỏng muộn; TrySet không ghi đè.
            _ready.TrySetException(exception);
        }
        finally
        {
            Volatile.Write(ref _healthState, 0);

            if (rawInputRegistered)
            {
                var devices = new[]
                {
                    new RawInputDevice
                    {
                        UsagePage = HidUsagePageGenericDesktop,
                        Usage = HidUsageGenericMouse,
                        Flags = RidevRemove,
                        // RIDEV_REMOVE bắt buộc target phải là NULL.
                        Target = IntPtr.Zero,
                    },
                };
                _ = RegisterRawInputDevices(devices, 1, RawInputDeviceSize);
            }

            if (window != IntPtr.Zero)
            {
                Sources.TryRemove(window, out _);
                Volatile.Write(ref _window, IntPtr.Zero);
                if (IsWindow(window))
                {
                    _ = DestroyWindow(window);
                }
            }

            if (classAtom != 0)
            {
                _ = UnregisterClass(className, instance);
            }

            if (ownsProcessLease)
            {
                Volatile.Write(ref ActiveProcessOwner, 0);
            }

            stopRegistration.Dispose();
            _accumulator.Clear();

            // Mọi đường thoát trước registration đều phải giải phóng caller.
            if (!_ready.Task.IsCompleted)
            {
                _ready.TrySetException(new InvalidOperationException("Raw Input đã dừng trước khi sẵn sàng."));
            }
        }
    }

    private void SignalStop()
    {
        var window = Volatile.Read(ref _window);
        if (window != IntPtr.Zero && PostMessage(window, WmClose, UIntPtr.Zero, IntPtr.Zero))
        {
            return;
        }

        var threadId = Volatile.Read(ref _threadId);
        if (threadId != 0)
        {
            _ = PostThreadMessage(threadId, WmQuit, UIntPtr.Zero, IntPtr.Zero);
        }
    }

    private void OnRawInput(IntPtr handle)
    {
        var size = RawInputSize;
        var copied = GetRawInputData(handle, RidInput, out var input, ref size, RawInputHeaderSize);
        if (copied == uint.MaxValue ||
            copied < RawInputHeaderSize ||
            input.Header.Size < RawInputHeaderSize + RawMouseSize)
        {
            return;
        }

        var packet = new RawMousePacket(
            input.Header.Type,
            input.Data.Mouse.Flags,
            input.Data.Mouse.LastX,
            input.Data.Mouse.LastY,
            input.Header.Device,
            input.Data.Mouse.ExtraInformation);

        if (RawMousePacketDecoder.TryGetRelativeDelta(packet, out var x, out var y))
        {
            _accumulator.Add(x, y, Stopwatch.GetTimestamp());
        }
    }

    private static IntPtr WindowProcedureThunk(
        IntPtr window,
        uint message,
        UIntPtr wParam,
        IntPtr lParam)
    {
        if (message == WmInput)
        {
            try
            {
                if (Sources.TryGetValue(window, out var source))
                {
                    source.OnRawInput(lParam);
                }
            }
            catch (Exception)
            {
                // Không để managed exception thoát qua ranh giới callback native.
                // Packet lỗi được bỏ qua; packet kế tiếp vẫn được xử lý.
            }
            finally
            {
                // WM_INPUT foreground yêu cầu DefWindowProc để hệ thống cleanup.
                if (wParam.ToUInt64() == RimInput)
                {
                    _ = DefWindowProc(window, message, wParam, lParam);
                }
            }

            return IntPtr.Zero;
        }

        try
        {
            switch (message)
            {
                case WmClose:
                    _ = DestroyWindow(window);
                    return IntPtr.Zero;

                case WmDestroy:
                    if (Sources.TryRemove(window, out var source))
                    {
                        Volatile.Write(ref source._window, IntPtr.Zero);
                    }

                    PostQuitMessage(0);
                    return IntPtr.Zero;

                default:
                    return DefWindowProc(window, message, wParam, lParam);
            }
        }
        catch (Exception)
        {
            return DefWindowProc(window, message, wParam, lParam);
        }
    }

    private static Win32Exception Win32Failure(string message) =>
        new(Marshal.GetLastWin32Error(), message);

    // RegisterRawInputDevices chỉ cho phép một target cho mỗi device class trong
    // một process. Composition root phải giữ service này là singleton duy nhất.
    private const ushort HidUsagePageGenericDesktop = 0x01;
    private const ushort HidUsageGenericMouse = 0x02;
    private const uint RidevRemove = 0x00000001;
    private const uint RidevInputSink = 0x00000100;
    private const uint RidevDeviceNotify = 0x00002000;

    private const uint WmDestroy = 0x0002;
    private const uint WmClose = 0x0010;
    private const uint WmQuit = 0x0012;
    private const uint WmInput = 0x00FF;
    private const uint RidInput = 0x10000003;
    private const ulong RimInput = 0;
    private const uint PeekMessageNoRemove = 0x0000;
    private static readonly IntPtr HwndMessage = new(-3);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WindowProc(IntPtr window, uint message, UIntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClassEx
    {
        public uint Size;
        public uint Style;

        [MarshalAs(UnmanagedType.FunctionPtr)]
        public WindowProc? WindowProcedure;

        public int ClassExtra;
        public int WindowExtra;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr Background;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string? MenuName;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string? ClassName;

        public IntPtr SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public IntPtr Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint Type;
        public uint Size;
        public IntPtr Device;
        public UIntPtr WParam;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct RawMouseButtons
    {
        [FieldOffset(0)]
        public uint Buttons;

        [FieldOffset(0)]
        public ushort ButtonFlags;

        [FieldOffset(2)]
        public ushort ButtonData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawMouse
    {
        public ushort Flags;
        public RawMouseButtons Buttons;
        public uint RawButtons;
        public int LastX;
        public int LastY;
        public uint ExtraInformation;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct RawInputData
    {
        [FieldOffset(0)]
        public RawMouse Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInput
    {
        public RawInputHeader Header;
        public RawInputData Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public IntPtr Window;
        public uint Id;
        public UIntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public Point Point;
        public uint Private;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClassExW", SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WindowClassEx windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW", SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        uint extendedStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        IntPtr parent,
        IntPtr menu,
        IntPtr instance,
        IntPtr parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "UnregisterClassW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClass(string className, IntPtr instance);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices(
        [In] RawInputDevice[] devices,
        uint deviceCount,
        uint structureSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(
        IntPtr rawInput,
        uint command,
        out RawInput data,
        ref uint dataSize,
        uint headerSize);

    [DllImport("user32.dll", EntryPoint = "PeekMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(
        out Message message,
        IntPtr window,
        uint minimum,
        uint maximum,
        uint removeMessage);

    [DllImport("user32.dll", EntryPoint = "GetMessageW", SetLastError = true)]
    private static extern int GetMessage(
        out Message message,
        IntPtr window,
        uint minimum,
        uint maximum);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref Message message);

    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static extern IntPtr DispatchMessage(ref Message message);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProc(
        IntPtr window,
        uint message,
        UIntPtr wParam,
        IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(
        IntPtr window,
        uint message,
        UIntPtr wParam,
        IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "PostThreadMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(
        uint threadId,
        uint message,
        UIntPtr wParam,
        IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int exitCode);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetModuleHandleW")]
    private static extern IntPtr GetModuleHandle(string? moduleName);
}

internal readonly record struct RawMousePacket(
    uint Type,
    ushort Flags,
    int DeltaX,
    int DeltaY,
    IntPtr Device,
    uint ExtraInformation = 0);

internal static class RawMousePacketDecoder
{
    private const uint RimTypeMouse = 0;
    private const ushort MouseMoveAbsolute = 0x0001;

    internal static bool TryGetRelativeDelta(in RawMousePacket packet, out int x, out int y)
    {
        x = 0;
        y = 0;

        if (packet.Type != RimTypeMouse ||
            (packet.Flags & MouseMoveAbsolute) != 0 ||
            packet.Device == IntPtr.Zero ||
            packet.ExtraInformation == WindowsJumpInputSender.SyntheticMouseExtraInformation ||
            (packet.DeltaX == 0 && packet.DeltaY == 0))
        {
            return false;
        }

        x = packet.DeltaX;
        y = packet.DeltaY;
        return true;
    }
}

internal sealed class RawMouseDeltaAccumulator
{
    private readonly object _gate = new();
    private long _x;
    private long _y;
    private long _sampleCount;
    private long _lastTimestamp;
    private long _latestSignedX;

    internal void Add(int x, int y, long timestamp)
    {
        lock (_gate)
        {
            _x += x;
            _y += y;
            _sampleCount++;
            _lastTimestamp = timestamp;
            if (x != 0)
            {
                _latestSignedX = _latestSignedX != 0 && Math.Sign(_latestSignedX) == Math.Sign(x)
                    ? SaturatingAdd(_latestSignedX, x)
                    : x;
            }
        }
    }

    internal MouseDelta Drain()
    {
        lock (_gate)
        {
            var snapshot = new MouseDelta(
                _x,
                _y,
                _sampleCount,
                _lastTimestamp,
                _latestSignedX);
            _x = 0;
            _y = 0;
            _sampleCount = 0;
            _lastTimestamp = 0;
            _latestSignedX = 0;
            return snapshot;
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _x = 0;
            _y = 0;
            _sampleCount = 0;
            _lastTimestamp = 0;
            _latestSignedX = 0;
        }
    }

    private static long SaturatingAdd(long current, int delta)
    {
        if (delta > 0 && current > long.MaxValue - delta)
        {
            return long.MaxValue;
        }

        if (delta < 0 && current < long.MinValue - delta)
        {
            return long.MinValue;
        }

        return current + delta;
    }
}
