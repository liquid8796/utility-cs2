using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services.BunnyHop;

/// <summary>Đọc bit phím và xác thực cửa sổ foreground thuộc cs2.exe, không mở handle tới game.</summary>
public sealed class WindowsBunnyHopInputState : IBunnyHopInputState
{
    private const int KeyDownMask = 0x8000;
    private const int ForwardVirtualKey = 0x57;
    private const int WindowTitleCapacity = 256;

    private IntPtr _cachedWindow;
    private uint _cachedProcessId;
    private bool _cachedIsCs2;

    public bool IsActivationKeyDown(BunnyHopActivationKey key) =>
        (GetAsyncKeyState((int)key) & KeyDownMask) != 0;

    public bool IsForwardKeyDown() =>
        (GetAsyncKeyState(ForwardVirtualKey) & KeyDownMask) != 0;

    public bool IsCs2Foreground()
    {
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero)
        {
            _cachedWindow = IntPtr.Zero;
            _cachedProcessId = 0;
            _cachedIsCs2 = false;
            return false;
        }

        _ = GetWindowThreadProcessId(window, out var foregroundProcessId);

        // PID được đọc lại để không tin nhầm nếu Windows tái sử dụng cùng giá trị HWND.
        // Chỉ phần quét process/title đắt hơn mới được cache.
        if (window == _cachedWindow && foregroundProcessId == _cachedProcessId)
        {
            return _cachedIsCs2;
        }

        _cachedWindow = window;
        _cachedProcessId = foregroundProcessId;
        if (!IsCs2Process(foregroundProcessId))
        {
            return _cachedIsCs2 = false;
        }

        var title = new StringBuilder(WindowTitleCapacity);
        _cachedIsCs2 = GetWindowText(window, title, title.Capacity) > 0 &&
                       title.ToString().Contains("Counter-Strike 2", StringComparison.OrdinalIgnoreCase);
        return _cachedIsCs2;
    }

    private static bool IsCs2Process(uint foregroundProcessId)
    {
        var processes = Process.GetProcessesByName("cs2");
        try
        {
            return processes.Any(process => process.Id == foregroundProcessId);
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextW")]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int maximumCount);
}
