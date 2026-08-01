using System.Runtime.InteropServices;

namespace CS2Utility.Core.Services.AutoConnect;

/// <summary>
/// Dọn các cửa sổ mà <c>steam://connect</c> bật lên mỗi lần retry (cửa sổ
/// "Game Info" và modal lỗi kèm theo). Steam không có tuỳ chọn nào tắt chúng.
///
/// Nguyên tắc an toàn: CHỈ đụng vào cửa sổ thuộc steam.exe / steamwebhelper.exe.
/// Tiến trình game không bao giờ được mở, đọc hay ghi.
///
/// Cửa sổ được <b>đẩy ra ngoài màn hình</b> chứ không đóng ngay: chính cửa sổ
/// Game Info là thứ chuyển lệnh join sang game đang chạy, đóng sớm là huỷ luôn
/// lần connect đó. Sau <see cref="CloseDelay"/> mới gửi WM_CLOSE.
/// </summary>
internal sealed class SteamPopupGuard : IAsyncDisposable
{
    private static readonly TimeSpan PollArmed = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan PollIdle = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan ArmWindow = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan CloseDelay = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan CloseRetry = TimeSpan.FromMilliseconds(500);
    private const int CloseTries = 4;

    private static readonly HashSet<string> SteamProcesses =
        new(StringComparer.OrdinalIgnoreCase) { "steam.exe", "steamwebhelper.exe" };

    /// <summary>
    /// Tiêu đề chính xác của các hộp thoại steam://connect bật lên. Việc khớp theo
    /// địa chỉ server mới là chính; danh sách này chỉ vớt các biến thể không mang địa chỉ.
    /// </summary>
    private static readonly HashSet<string> PopupTitles =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "game info",
            "failure",
            "error",
            "steam - error",
            "connection error",
        };

    private readonly string _server;
    private readonly string _host;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _cts;
    private readonly Task _loop;

    private readonly HashSet<IntPtr> _seen = [];
    private readonly List<ParkedWindow> _parked = [];
    private readonly Dictionary<uint, string> _processNames = [];

    private long _armedUntilTicks;
    private volatile bool _rearm;
    private IntPtr _restoreFocusTo;
    private int _handled;

    private SteamPopupGuard(string server, string host, Action<string> log, CancellationToken cancellationToken)
    {
        _server = server;
        _host = host;
        _log = log;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _loop = Task.Run(() => RunAsync(_cts.Token), CancellationToken.None);
    }

    public static SteamPopupGuard Start(
        string server,
        string host,
        Action<string> log,
        CancellationToken cancellationToken) => new(server, host, log, cancellationToken);

    /// <summary>Gọi ngay TRƯỚC khi bắn steam://connect, để bắt kịp popup đầu tiên.</summary>
    public void Arm()
    {
        var foreground = GetForegroundWindow();
        _restoreFocusTo = foreground != IntPtr.Zero && !IsSteamWindow(foreground) ? foreground : IntPtr.Zero;
        _rearm = true;
        Interlocked.Exchange(ref _armedUntilTicks, DateTime.UtcNow.Add(ArmWindow).Ticks);
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);

        try
        {
            await _loop.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Vòng canh dừng bằng cancel.
        }

        // Không bao giờ để lại cửa sổ nằm ngoài màn hình.
        for (var i = _parked.Count - 1; i >= 0; i--)
        {
            PostMessage(_parked[i].Handle, WmClose, IntPtr.Zero, IntPtr.Zero);
        }

        _parked.Clear();
        _cts.Dispose();
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var armed = DateTime.UtcNow.Ticks < Interlocked.Read(ref _armedUntilTicks);
            if (!armed && _parked.Count == 0)
            {
                await Task.Delay(PollIdle, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (_rearm)
            {
                // Lần connect mới — quên handle của vòng trước để HWND tái sử dụng không bị bỏ qua.
                _rearm = false;
                _seen.Clear();
            }

            try
            {
                if (armed)
                {
                    Sweep();
                }

                Reap();
            }
            catch (Exception ex) when (ex is SEHException or ArgumentException)
            {
                // Cửa sổ biến mất giữa chừng — vòng sau quét lại.
            }

            await Task.Delay(PollArmed, cancellationToken).ConfigureAwait(false);
        }
    }

    private void Sweep()
    {
        var windows = EnumerateSteamWindows();
        if (windows.Count == 0)
        {
            return;
        }

        var targets = new HashSet<IntPtr>();
        foreach (var window in windows)
        {
            // Modal mà chủ của nó đã bị đẩy đi ở vòng trước thuộc cùng một popup.
            if (IsPopupTitle(window.Title) || (window.Owner != IntPtr.Zero && _seen.Contains(window.Owner)))
            {
                targets.Add(window.Handle);
            }
        }

        if (targets.Count == 0)
        {
            return;
        }

        // Modal lỗi là cửa sổ con của Game Info — kéo theo luôn (tối đa 3 tầng).
        for (var depth = 0; depth < 3; depth++)
        {
            var added = false;
            foreach (var window in windows)
            {
                if (window.Owner != IntPtr.Zero && targets.Contains(window.Owner) && targets.Add(window.Handle))
                {
                    added = true;
                }
            }

            if (!added)
            {
                break;
            }
        }

        var fresh = targets.Where(handle => !_seen.Contains(handle)).ToList();
        if (fresh.Count == 0)
        {
            return;
        }

        var closeAt = DateTime.UtcNow.Add(CloseDelay);
        foreach (var handle in fresh)
        {
            Park(handle);
            _seen.Add(handle);

            // Steam dùng lại một cửa sổ Game Info cho mọi lần retry, mỗi lần lại đẩy
            // một lệnh join mới qua đó — nên gia hạn thay vì giữ deadline của lần trước.
            var existing = _parked.FindIndex(p => p.Handle == handle);
            if (existing >= 0)
            {
                _parked[existing] = new ParkedWindow(handle, closeAt, 0);
            }
            else
            {
                _parked.Add(new ParkedWindow(handle, closeAt, 0));
            }
        }

        _handled += fresh.Count;
        if (_handled == fresh.Count)
        {
            _log("Đã bật bộ chắn popup: hộp thoại 'Game Info' của Steam sẽ bị đẩy ra ngoài màn hình mỗi lần retry.");
        }

        RestoreFocus();
    }

    /// <summary>
    /// Đẩy popup ra ngoài màn hình thay vì đóng. Cửa sổ vẫn sống nguyên nên Steam
    /// vẫn chuyển được lệnh join sang game; ẩn đi chỉ là chuyện thị giác.
    /// </summary>
    private static void Park(IntPtr handle)
    {
        var moved = SetWindowPos(
            handle,
            IntPtr.Zero,
            ParkX,
            ParkY,
            0,
            0,
            SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpNoOwnerZOrder);

        if (!moved)
        {
            // Phương án cuối — có thể làm Steam khựng phần JS của nó.
            ShowWindow(handle, SwHide);
        }
    }

    /// <summary>Đóng các popup đã đẩy đi, sau khi lệnh join đã có đủ thời gian đi qua.</summary>
    private void Reap()
    {
        var now = DateTime.UtcNow;

        // Duyệt ngược: modal phải đóng trước cửa sổ chủ của nó.
        for (var i = _parked.Count - 1; i >= 0; i--)
        {
            var parked = _parked[i];
            if (now < parked.CloseAt)
            {
                continue;
            }

            if (parked.Tries >= CloseTries || !IsWindow(parked.Handle))
            {
                _parked.RemoveAt(i);
                continue;
            }

            ShowWindow(parked.Handle, SwHide);
            PostMessage(parked.Handle, WmClose, IntPtr.Zero, IntPtr.Zero);
            _parked[i] = parked with { CloseAt = now.Add(CloseRetry), Tries = parked.Tries + 1 };
        }
    }

    private bool IsPopupTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        var trimmed = title.Trim();

        // Khớp theo địa chỉ server hoạt động với mọi ngôn ngữ giao diện Steam.
        return trimmed.Contains(_server, StringComparison.OrdinalIgnoreCase)
               || trimmed.Contains(_host, StringComparison.OrdinalIgnoreCase)
               || PopupTitles.Contains(trimmed);
    }

    private List<SteamWindow> EnumerateSteamWindows()
    {
        var found = new List<SteamWindow>();
        var buffer = new char[256];

        // Callback phải sống hết lời gọi EnumWindows — biến cục bộ là đủ vì gọi đồng bộ.
        bool Visit(IntPtr handle, IntPtr _)
        {
            if (handle == IntPtr.Zero || !IsWindowVisible(handle) || !IsSteamWindow(handle))
            {
                return true;
            }

            var length = GetWindowText(handle, buffer, buffer.Length);
            var title = length > 0 ? new string(buffer, 0, length) : string.Empty;
            found.Add(new SteamWindow(handle, title, GetWindow(handle, GwOwner)));
            return true;
        }

        EnumWindows(Visit, IntPtr.Zero);
        return found;
    }

    private bool IsSteamWindow(IntPtr handle)
    {
        GetWindowThreadProcessId(handle, out var pid);
        return SteamProcesses.Contains(ProcessNameOf(pid));
    }

    private string ProcessNameOf(uint pid)
    {
        if (_processNames.TryGetValue(pid, out var cached))
        {
            return cached;
        }

        var name = string.Empty;
        var process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process != IntPtr.Zero)
        {
            try
            {
                var buffer = new char[260];
                var size = (uint)buffer.Length;
                if (QueryFullProcessImageName(process, 0, buffer, ref size))
                {
                    name = Path.GetFileName(new string(buffer, 0, (int)size));
                }
            }
            finally
            {
                CloseHandle(process);
            }
        }

        if (_processNames.Count > 512)
        {
            _processNames.Clear();
        }

        _processNames[pid] = name;
        return name;
    }

    /// <summary>Steam cướp foreground — trả lại cho cửa sổ đang giữ trước đó (thường là game).</summary>
    private void RestoreFocus()
    {
        if (_restoreFocusTo == IntPtr.Zero)
        {
            return;
        }

        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero || IsSteamWindow(foreground))
        {
            SetForegroundWindow(_restoreFocusTo);
        }
    }

    private readonly record struct SteamWindow(IntPtr Handle, string Title, IntPtr Owner);

    private readonly record struct ParkedWindow(IntPtr Handle, DateTime CloseAt, int Tries);

    // ------------------------------------------------------------------ Win32
    private const int ParkX = -32000;
    private const int ParkY = -32000;
    private const int SwHide = 0;
    private const uint WmClose = 0x0010;
    private const uint GwOwner = 4;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoOwnerZOrder = 0x0200;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    private delegate bool EnumWindowsProc(IntPtr handle, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr handle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextW")]
    private static extern int GetWindowText(IntPtr handle, [Out] char[] text, int maxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr handle, uint command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr handle, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr handle,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(
        IntPtr process,
        uint flags,
        [Out] char[] name,
        ref uint size);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
