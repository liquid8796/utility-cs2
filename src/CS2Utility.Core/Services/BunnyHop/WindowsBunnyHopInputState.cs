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
    private const int WindowTitleCapacity = 256;

    private IntPtr _cachedWindow;
    private bool _cachedIsCs2;

    public bool IsActivationKeyDown(BunnyHopActivationKey key) =>
        (GetAsyncKeyState((int)key) & KeyDownMask) != 0;

    public bool IsCs2Foreground()
    {
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero)
        {
            _cachedWindow = IntPtr.Zero;
            _cachedIsCs2 = false;
            return false;
        }

        // Foreground chỉ đổi khi người dùng chuyển cửa sổ. Cache theo HWND để vòng poll
        // 2 ms không phải quét danh sách process hàng trăm lần mỗi giây.
        if (window == _cachedWindow)
        {
            return _cachedIsCs2;
        }

        _cachedWindow = window;
        _ = GetWindowThreadProcessId(window, out var foregroundProcessId);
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
