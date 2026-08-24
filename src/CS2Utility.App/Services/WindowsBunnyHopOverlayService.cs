using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using CS2Utility.Views;

namespace CS2Utility.Services;

/// <summary>
/// Overlay read-only cho CS2. Window chỉ được dựng khi người dùng bật option và một phiên
/// Bunny Hop đang chạy; foreground/rect vẫn được kiểm tra lại bằng Win32 ở mỗi nhịp.
/// </summary>
public sealed class WindowsBunnyHopOverlayService : IBunnyHopOverlayService, IDisposable
{
    private static readonly TimeSpan TrackingInterval = TimeSpan.FromMilliseconds(100);

    private readonly Dispatcher _dispatcher;
    private DispatcherTimer? _trackingTimer;
    private BunnyHopOverlayWindow? _window;
    private BunnyHopOverlayUpdate? _latestUpdate;
    private int _disposed;

    public WindowsBunnyHopOverlayService()
    {
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
    }

    public void Publish(BunnyHopOverlayUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        Dispatch(() => PublishCore(update));
    }

    public void Hide()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        Dispatch(() =>
        {
            _latestUpdate = null;
            StopTrackingAndHide();
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
        {
            return;
        }

        if (_dispatcher.CheckAccess())
        {
            DisposeCore();
            return;
        }

        try
        {
            _dispatcher.Invoke(DisposeCore);
        }
        catch (Exception ex) when (ex is TaskCanceledException or InvalidOperationException)
        {
            // Dispatcher đang shutdown; WPF sẽ tự hủy native window còn lại.
        }
    }

    private void PublishCore(BunnyHopOverlayUpdate update)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _latestUpdate = update;
        if (!update.IsEnabled || !update.IsRunning)
        {
            StopTrackingAndHide();
            return;
        }

        EnsureTrackingTimer();
        _trackingTimer!.Start();
        RefreshOverlay();
    }

    private void EnsureTrackingTimer()
    {
        if (_trackingTimer is not null)
        {
            return;
        }

        _trackingTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TrackingInterval,
        };
        _trackingTimer.Tick += OnTrackingTick;
    }

    private void OnTrackingTick(object? sender, EventArgs e) => RefreshOverlay();

    private void RefreshOverlay()
    {
        try
        {
            RefreshOverlayCore();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Overlay là UI phụ. Nếu WPF/Win32 không dựng được cửa sổ, dừng tracking
            // để không tạo một chuỗi exception trên Dispatcher và không ảnh hưởng input.
            StopTrackingAndHide();
        }
    }

    private void RefreshOverlayCore()
    {
        var update = _latestUpdate;
        if (update is null ||
            !update.IsEnabled ||
            !update.IsRunning ||
            !update.IsCs2Foreground ||
            !BunnyHopOverlayNative.TryGetForegroundCs2ClientBounds(out var bounds))
        {
            HideCore();
            return;
        }

        var window = _window;
        if (window is null)
        {
            window = new BunnyHopOverlayWindow();
            window.Closed += OnOverlayWindowClosed;
            _window = window;
        }

        window.UpdatePresentation(BunnyHopOverlayPresentation.Create(update, Stopwatch.GetTimestamp()));

        if (!window.IsVisible)
        {
            // ShowActivated=false + WS_EX_NOACTIVATE được áp dụng trong SourceInitialized.
            window.Show();
        }

        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || !BunnyHopOverlayNative.TryPlaceTopmostNoActivate(handle, bounds))
        {
            HideCore();
        }
    }

    private void OnOverlayWindowClosed(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, _window))
        {
            _window = null;
        }
    }

    private void StopTrackingAndHide()
    {
        _trackingTimer?.Stop();
        HideCore();
    }

    private void HideCore()
    {
        if (_window is { IsVisible: true } window)
        {
            window.Hide();
        }
    }

    private void DisposeCore()
    {
        if (_trackingTimer is not null)
        {
            _trackingTimer.Stop();
            _trackingTimer.Tick -= OnTrackingTick;
            _trackingTimer = null;
        }

        _latestUpdate = null;
        if (_window is not null)
        {
            _window.Closed -= OnOverlayWindowClosed;
            _window.Close();
            _window = null;
        }
    }

    private void Dispatch(Action action)
    {
        if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
        {
            return;
        }

        if (_dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _ = _dispatcher.InvokeAsync(action, DispatcherPriority.Background);
        }
    }
}

internal readonly record struct BunnyHopOverlayPixelBounds(int Left, int Top, int Width, int Height);

internal static class BunnyHopOverlayNative
{
    internal const int GwlExStyle = -20;
    internal const long WsExTransparent = 0x00000020L;
    internal const long WsExToolWindow = 0x00000080L;
    internal const long WsExLayered = 0x00080000L;
    internal const long WsExNoActivate = 0x08000000L;
    internal const int WmNcHitTest = 0x0084;
    internal const int WmMouseActivate = 0x0021;
    internal const int HtTransparent = -1;
    internal const int MaNoActivate = 3;

    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoOwnerZOrder = 0x0200;
    private const uint SwpShowWindow = 0x0040;
    private static readonly IntPtr HwndTopmost = new(-1);

    internal static bool TryGetForegroundCs2ClientBounds(out BunnyHopOverlayPixelBounds bounds)
    {
        bounds = default;
        try
        {
            var foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero || !IsWindowVisible(foreground))
            {
                return false;
            }

            _ = GetWindowThreadProcessId(foreground, out var processId);
            if (processId == 0 || processId > int.MaxValue)
            {
                return false;
            }

            using var process = Process.GetProcessById((int)processId);
            if (process.HasExited || !process.ProcessName.Equals("cs2", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (TryGetClientBounds(foreground, out bounds))
            {
                return true;
            }

            if (!GetWindowRect(foreground, out var windowRect))
            {
                return false;
            }

            return TryCreateBounds(windowRect.Left, windowRect.Top, windowRect.Right, windowRect.Bottom, out bounds);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    internal static void ApplyClickThroughNoActivateStyles(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var current = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        var desired = current | WsExTransparent | WsExToolWindow | WsExLayered | WsExNoActivate;
        _ = SetWindowLongPtr(handle, GwlExStyle, new IntPtr(desired));
    }

    internal static bool TryPlaceTopmostNoActivate(IntPtr handle, BunnyHopOverlayPixelBounds bounds) =>
        SetWindowPos(
            handle,
            HwndTopmost,
            bounds.Left,
            bounds.Top,
            bounds.Width,
            bounds.Height,
            SwpNoActivate | SwpNoOwnerZOrder | SwpShowWindow);

    private static bool TryGetClientBounds(IntPtr handle, out BunnyHopOverlayPixelBounds bounds)
    {
        bounds = default;
        if (!GetClientRect(handle, out var clientRect))
        {
            return false;
        }

        var topLeft = new NativePoint(clientRect.Left, clientRect.Top);
        var bottomRight = new NativePoint(clientRect.Right, clientRect.Bottom);
        if (!ClientToScreen(handle, ref topLeft) || !ClientToScreen(handle, ref bottomRight))
        {
            return false;
        }

        return TryCreateBounds(topLeft.X, topLeft.Y, bottomRight.X, bottomRight.Y, out bounds);
    }

    private static bool TryCreateBounds(
        int left,
        int top,
        int right,
        int bottom,
        out BunnyHopOverlayPixelBounds bounds)
    {
        var width = (long)right - left;
        var height = (long)bottom - top;
        if (width is <= 0 or > int.MaxValue || height is <= 0 or > int.MaxValue)
        {
            bounds = default;
            return false;
        }

        bounds = new BunnyHopOverlayPixelBounds(left, top, (int)width, (int)height);
        return true;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr handle, out NativeRect rect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr handle, ref NativePoint point);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr handle, out NativeRect rect);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr handle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr handle, int index, IntPtr value);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr handle,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        internal NativePoint(int x, int y)
        {
            X = x;
            Y = y;
        }

        internal int X;
        internal int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }
}
