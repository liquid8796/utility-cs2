using System.Runtime.InteropServices;

namespace CS2Utility.Core.Services.AutoConnect;

/// <summary>Một cửa sổ của Steam mà bộ chắn đang cân nhắc.</summary>
internal readonly record struct SteamWindow(IntPtr Handle, string Title, IntPtr Owner);

/// <summary>
/// Phần quyết định thuần tuý của <see cref="SteamPopupGuard"/>: cửa sổ nào thuộc về
/// popup do <c>steam://connect</c> bật lên. Tách khỏi phần Win32 để kiểm thử được.
/// </summary>
internal static class SteamPopupMatcher
{
    /// <summary>Modal lỗi là cửa sổ con của Game Info — lần theo tối đa ngần này tầng.</summary>
    private const int OwnerChainDepth = 3;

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

    public static bool IsPopupTitle(string title, string server, string host)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        var trimmed = title.Trim();

        // Khớp theo địa chỉ server hoạt động với mọi ngôn ngữ giao diện Steam.
        return trimmed.Contains(server, StringComparison.OrdinalIgnoreCase)
               || trimmed.Contains(host, StringComparison.OrdinalIgnoreCase)
               || PopupTitles.Contains(trimmed);
    }

    /// <summary>
    /// Các cửa sổ cần chặn: cửa sổ khớp tiêu đề popup, cửa sổ do một cửa sổ đã chặn làm
    /// chủ, và toàn bộ chuỗi con cháu của chúng.
    /// </summary>
    public static HashSet<IntPtr> SelectTargets(
        IReadOnlyList<SteamWindow> windows,
        string server,
        string host,
        IReadOnlySet<IntPtr> alreadyHeld)
    {
        var targets = new HashSet<IntPtr>();
        foreach (var window in windows)
        {
            if (IsPopupTitle(window.Title, server, host) ||
                (window.Owner != IntPtr.Zero && alreadyHeld.Contains(window.Owner)))
            {
                targets.Add(window.Handle);
            }
        }

        if (targets.Count == 0)
        {
            return targets;
        }

        for (var depth = 0; depth < OwnerChainDepth; depth++)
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

        return targets;
    }
}

/// <summary>
/// Chặn các cửa sổ mà <c>steam://connect</c> bật lên mỗi lần retry (cửa sổ "Game Info"
/// và modal lỗi kèm theo). Steam không có tuỳ chọn nào tắt chúng.
///
/// Nguyên tắc an toàn: CHỈ đụng vào cửa sổ thuộc steam.exe / steamwebhelper.exe.
/// Tiến trình game không bao giờ được mở, đọc hay ghi.
///
/// Cách chặn — quan trọng là phải chặn TRƯỚC khi cửa sổ kịp hiện:
/// <list type="number">
///   <item>Bắt <c>EVENT_OBJECT_CREATE</c> qua WinEvent hook. Lúc này cửa sổ đã tồn tại
///   nhưng CHƯA được show, nên đẩy nó ra ngoài màn hình ở đây là nó không bao giờ được
///   vẽ lên. Rình theo vòng lặp polling thì luôn muộn — cửa sổ đã hiện và đã cướp focus
///   từ trước đó rồi.</item>
///   <item>Đóng dấu <c>WS_EX_NOACTIVATE</c>: dù Steam có gọi SetForegroundWindow thì
///   Windows cũng từ chối kích hoạt, nên app khác không hề mất focus. Kèm
///   <c>WS_EX_TOOLWINDOW</c> để không có nút nhấp nháy dưới taskbar.</item>
///   <item>Lưới cuối: bắt <c>EVENT_SYSTEM_FOREGROUND</c>, nếu Steam vẫn giành được
///   foreground thì trả lại ngay cho cửa sổ người dùng đang làm việc.</item>
/// </list>
///
/// Ở thời điểm CREATE, cửa sổ thường CHƯA có tiêu đề nên chưa thể khẳng định đó là popup.
/// Vì vậy trong lúc <see cref="Arm"/> còn hiệu lực, mọi cửa sổ Steam mới đều bị giữ
/// <i>tạm</i>; cái nào sau <see cref="ProvisionalGrace"/> vẫn không nhận dạng được thì được
/// <b>trả lại nguyên trạng</b> (đúng vị trí, đúng style) — người dùng tự mở cửa sổ Steam
/// nào đó ngay lúc retry cũng không bị ảnh hưởng.
///
/// Cửa sổ được đẩy đi chứ không đóng ngay: chính cửa sổ Game Info là thứ chuyển lệnh join
/// sang game đang chạy, đóng sớm là huỷ luôn lần connect đó. Sau <see cref="CloseDelay"/>
/// mới gửi WM_CLOSE.
/// </summary>
internal sealed class SteamPopupGuard : IAsyncDisposable
{
    /// <summary>Nhịp quét vét — hook lo phần nhanh, đây chỉ là lưới đỡ.</summary>
    private const uint SweepIntervalMs = 200;

    private static readonly TimeSpan ArmWindow = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan CloseDelay = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan CloseRetry = TimeSpan.FromMilliseconds(500);

    /// <summary>Giữ tạm một cửa sổ chưa nhận dạng được bao lâu trước khi trả lại nguyên trạng.</summary>
    private static readonly TimeSpan ProvisionalGrace = TimeSpan.FromMilliseconds(800);

    private static readonly TimeSpan ThreadExitTimeout = TimeSpan.FromSeconds(3);
    private const int CloseTries = 4;

    private static readonly HashSet<string> SteamProcesses =
        new(StringComparer.OrdinalIgnoreCase) { "steam.exe", "steamwebhelper.exe" };

    private readonly string _server;
    private readonly string _host;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _cts;
    private readonly Thread _thread;
    private readonly TaskCompletionSource _ready =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Toàn bộ state dưới đây chỉ được đụng tới trên _thread — không cần khoá.
    private readonly Dictionary<IntPtr, HeldWindow> _held = [];
    private readonly Dictionary<uint, string> _processNames = [];
    private WinEventProc? _callback;
    private bool _announced;

    // State dùng chung với luồng gọi Arm().
    private long _armedUntilTicks;
    private IntPtr _userWindow;
    private uint _threadId;

    private SteamPopupGuard(string server, string host, Action<string> log, CancellationToken cancellationToken)
    {
        _server = server;
        _host = host;
        _log = log;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "SteamPopupGuard",
        };

        _thread.Start();
    }

    public static SteamPopupGuard Start(
        string server,
        string host,
        Action<string> log,
        CancellationToken cancellationToken) => new(server, host, log, cancellationToken);

    /// <summary>Hook đã cài xong và vòng lặp thông điệp đã chạy.</summary>
    public Task Ready => _ready.Task;

    /// <summary>Gọi ngay TRƯỚC khi bắn steam://connect, để bắt kịp popup đầu tiên.</summary>
    public void Arm()
    {
        var foreground = GetForegroundWindow();
        if (foreground != IntPtr.Zero && !IsSteamProcessWindow(foreground))
        {
            Volatile.Write(ref _userWindow, foreground);
        }

        Interlocked.Exchange(ref _armedUntilTicks, DateTime.UtcNow.Add(ArmWindow).Ticks);
    }

    public async ValueTask DisposeAsync()
    {
        // Đăng ký huỷ bên trong _thread sẽ đẩy WM_QUIT vào hàng đợi, GetMessage thoát.
        await _cts.CancelAsync().ConfigureAwait(false);
        await Task.Run(() => _thread.Join(ThreadExitTimeout)).ConfigureAwait(false);
        _cts.Dispose();
    }

    // ------------------------------------------------------------------ vòng lặp thông điệp
    private void Run()
    {
        // Công bố thread id trước mọi thứ khác: huỷ sớm vẫn phải đánh thức được GetMessage.
        Volatile.Write(ref _threadId, GetCurrentThreadId());

        using var stop = _cts.Token.Register(
            static state =>
            {
                var guard = (SteamPopupGuard)state!;
                var id = Volatile.Read(ref guard._threadId);
                if (id != 0)
                {
                    PostThreadMessage(id, WmQuit, IntPtr.Zero, IntPtr.Zero);
                }
            },
            this);

        var createHook = IntPtr.Zero;
        var foregroundHook = IntPtr.Zero;
        var timer = IntPtr.Zero;

        try
        {
            // Giữ delegate trong field: GC thu nó là callback trở thành con trỏ rác.
            _callback = OnWinEvent;

            createHook = SetWinEventHook(
                EventObjectCreate, EventObjectShow, IntPtr.Zero, _callback, 0, 0, HookFlags);
            foregroundHook = SetWinEventHook(
                EventSystemForeground, EventSystemForeground, IntPtr.Zero, _callback, 0, 0, HookFlags);
            timer = SetTimer(IntPtr.Zero, IntPtr.Zero, SweepIntervalMs, IntPtr.Zero);

            if (createHook == IntPtr.Zero)
            {
                // Vẫn chạy được bằng nhịp quét vét, chỉ là chậm hơn nên popup có thể kịp loé.
                _log("Không cài được WinEvent hook — bộ chắn popup lùi về chế độ quét định kỳ, " +
                     "hộp thoại Steam có thể loé lên trong tích tắc.");
            }
        }
        finally
        {
            // Dù cài hook có hỏng thì Ready cũng phải hoàn tất, nếu không người gọi treo.
            _ready.TrySetResult();
        }

        try
        {
            while (GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
            {
                if (message.Message == WmTimer)
                {
                    SafeTick();
                }

                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
        }
        finally
        {
            if (timer != IntPtr.Zero)
            {
                KillTimer(IntPtr.Zero, timer);
            }

            if (createHook != IntPtr.Zero)
            {
                UnhookWinEvent(createHook);
            }

            if (foregroundHook != IntPtr.Zero)
            {
                UnhookWinEvent(foregroundHook);
            }

            ReleaseEverything();
            _callback = null;
        }
    }

    /// <summary>Nhịp quét vét: bắt cửa sổ hook bỏ lỡ, xác nhận/thả cửa sổ giữ tạm, đóng cửa sổ đã xong việc.</summary>
    private void SafeTick()
    {
        try
        {
            if (IsArmed)
            {
                Sweep();
            }

            Settle();
        }
        catch (Exception ex) when (ex is SEHException or ArgumentException)
        {
            // Cửa sổ biến mất giữa chừng — nhịp sau quét lại.
        }
    }

    private void OnWinEvent(
        IntPtr hook,
        uint eventType,
        IntPtr handle,
        int objectId,
        int childId,
        uint threadId,
        uint timestamp)
    {
        // Chỉ quan tâm bản thân cửa sổ, bỏ qua caret/menu/scrollbar…
        if (handle == IntPtr.Zero || objectId != ObjidWindow || childId != ChildidSelf)
        {
            return;
        }

        try
        {
            if (eventType == EventSystemForeground)
            {
                OnForegroundChanged(handle);
                return;
            }

            if (eventType is EventObjectCreate or EventObjectShow)
            {
                OnWindowAppeared(handle);
            }
        }
        catch (Exception ex) when (ex is SEHException or ArgumentException)
        {
            // Cửa sổ chết ngay khi vừa sinh ra — không có gì để làm.
        }
    }

    /// <summary>Cửa sổ Steam vừa được tạo hoặc vừa được show.</summary>
    private void OnWindowAppeared(IntPtr handle)
    {
        if (_held.TryGetValue(handle, out var existing))
        {
            if (existing.Confirmed)
            {
                // Steam dùng lại một cửa sổ Game Info cho mọi lần retry, mỗi lần lại đẩy một
                // lệnh join mới qua đó — gia hạn, không thì đóng mất lệnh vừa gửi.
                _held[handle] = existing with { CloseAt = DateTime.UtcNow.Add(CloseDelay), Tries = 0 };
            }
            else
            {
                Identify(handle);
            }

            return;
        }

        if (!IsSteamProcessWindow(handle))
        {
            return;
        }

        var title = TitleOf(handle);
        if (SteamPopupMatcher.IsPopupTitle(title, _server, _host))
        {
            Hold(handle);
            Identify(handle);
            return;
        }

        // Đã có tiêu đề mà không khớp ⇒ cửa sổ của người dùng, tuyệt đối không đụng vào.
        // Còn tiêu đề rỗng thì chưa kết luận được — mà lúc CREATE hầu như luôn rỗng, và đó
        // lại đúng là khoảnh khắc duy nhất chặn kịp trước khi cửa sổ hiện lên. Nên giữ TẠM,
        // rồi Settle() trả lại nguyên trạng nếu hoá ra không phải popup của mình.
        if (IsArmed && title.Length == 0)
        {
            Hold(handle);
        }
    }

    /// <summary>Steam giành được foreground — trả lại ngay cho cửa sổ người dùng đang làm việc.</summary>
    private void OnForegroundChanged(IntPtr handle)
    {
        if (!_held.ContainsKey(handle) && !IsSteamProcessWindow(handle))
        {
            // Người dùng chuyển app — ghi nhớ để còn biết đường trả focus về đúng chỗ.
            Volatile.Write(ref _userWindow, handle);
            return;
        }

        if (!IsArmed && !_held.ContainsKey(handle))
        {
            // Người dùng tự bấm vào Steam, không phải do mình gây ra.
            return;
        }

        RestoreUserFocus();
    }

    // ------------------------------------------------------------------ giữ / thả cửa sổ
    /// <summary>
    /// Đẩy cửa sổ ra ngoài màn hình và cấm nó kích hoạt, nhớ lại nguyên trạng để còn trả về
    /// được. Cửa sổ vẫn sống nguyên nên Steam vẫn chuyển được lệnh join sang game.
    /// </summary>
    private void Hold(IntPtr handle)
    {
        if (!GetWindowRect(handle, out var rect))
        {
            return;
        }

        var exStyle = GetWindowLong(handle, GwlExstyle);
        _held[handle] = new HeldWindow(rect, exStyle, DateTime.UtcNow);

        SetWindowLong(handle, GwlExstyle, exStyle | WsExNoactivate | WsExToolwindow);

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

    /// <summary>Đọc tiêu đề: nhận ra là popup thì hẹn giờ đóng.</summary>
    private void Identify(IntPtr handle)
    {
        if (!_held.TryGetValue(handle, out var held) || held.Confirmed)
        {
            return;
        }

        if (!SteamPopupMatcher.IsPopupTitle(TitleOf(handle), _server, _host))
        {
            return;
        }

        Confirm(handle, held);
    }

    private void Confirm(IntPtr handle, HeldWindow held)
    {
        // Steam dùng lại một cửa sổ Game Info cho mọi lần retry, mỗi lần lại đẩy một lệnh
        // join mới qua đó — nên gia hạn thay vì giữ deadline của lần trước.
        _held[handle] = held with
        {
            Confirmed = true,
            CloseAt = DateTime.UtcNow.Add(CloseDelay),
            Tries = 0,
        };

        if (!_announced)
        {
            _announced = true;
            _log("Đã bật bộ chắn popup: hộp thoại 'Game Info' của Steam bị chặn ngay lúc vừa tạo, " +
                 "không kịp hiện lên và không cướp focus của app nào.");
        }
    }

    /// <summary>
    /// Quét vét bằng danh sách cửa sổ thật — bắt những cửa sổ hook bỏ lỡ, và lần ra modal
    /// con của cửa sổ đang bị giữ.
    /// </summary>
    private void Sweep()
    {
        var windows = EnumerateSteamWindows();
        if (windows.Count == 0)
        {
            return;
        }

        foreach (var handle in SteamPopupMatcher.SelectTargets(windows, _server, _host, _held.Keys.ToHashSet()))
        {
            if (!_held.ContainsKey(handle))
            {
                Hold(handle);
            }

            Identify(handle);
        }
    }

    /// <summary>Thả cửa sổ không phải popup, đóng cửa sổ đã hết thời gian giữ.</summary>
    private void Settle()
    {
        var now = DateTime.UtcNow;

        foreach (var (handle, held) in _held.ToList())
        {
            if (!IsWindow(handle))
            {
                _held.Remove(handle);
                continue;
            }

            if (!held.Confirmed)
            {
                // Thử nhận dạng lần nữa — tiêu đề có thể vừa được gán.
                Identify(handle);
                if (!_held[handle].Confirmed && now - held.HeldSince >= ProvisionalGrace)
                {
                    Release(handle, _held[handle]);
                    _held.Remove(handle);
                }

                continue;
            }

            if (now < held.CloseAt)
            {
                continue;
            }

            if (held.Tries >= CloseTries)
            {
                // Steam phớt lờ WM_CLOSE. Thôi gõ cửa, nhưng VẪN giữ trong sổ: cửa sổ đang
                // nằm ngoài màn hình với style đã bị sửa, bỏ quên là để lại xác treo lơ lửng —
                // ReleaseEverything lúc tắt phải còn biết mà dọn.
                continue;
            }

            ShowWindow(handle, SwHide);
            PostMessage(handle, WmClose, IntPtr.Zero, IntPtr.Zero);
            _held[handle] = held with { CloseAt = now.Add(CloseRetry), Tries = held.Tries + 1 };
        }
    }

    /// <summary>Trả cửa sổ về đúng vị trí và style ban đầu — nó không phải popup của mình.</summary>
    private static void Release(IntPtr handle, HeldWindow held)
    {
        if (!IsWindow(handle))
        {
            return;
        }

        SetWindowLong(handle, GwlExstyle, held.ExStyle);
        SetWindowPos(
            handle,
            IntPtr.Zero,
            held.Rect.Left,
            held.Rect.Top,
            held.Rect.Right - held.Rect.Left,
            held.Rect.Bottom - held.Rect.Top,
            SwpNoZOrder | SwpNoActivate | SwpNoOwnerZOrder | SwpFramechanged);
    }

    /// <summary>Lúc tắt: không bao giờ để lại cửa sổ nằm ngoài màn hình.</summary>
    private void ReleaseEverything()
    {
        foreach (var (handle, held) in _held)
        {
            if (held.Confirmed)
            {
                PostMessage(handle, WmClose, IntPtr.Zero, IntPtr.Zero);
            }
            else
            {
                Release(handle, held);
            }
        }

        _held.Clear();
    }

    // ------------------------------------------------------------------ focus
    /// <summary>
    /// Trả foreground về cửa sổ người dùng đang dùng. SetForegroundWindow gọi từ tiến trình
    /// nền thường bị Windows chặn thẳng; phải nối hàng đợi input với luồng đang giữ
    /// foreground thì mới ăn.
    /// </summary>
    private void RestoreUserFocus()
    {
        var target = Volatile.Read(ref _userWindow);
        if (target == IntPtr.Zero || !IsWindow(target) || GetForegroundWindow() == target)
        {
            return;
        }

        if (SetForegroundWindow(target) && GetForegroundWindow() == target)
        {
            return;
        }

        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            return;
        }

        var holder = GetWindowThreadProcessId(foreground, out _);
        var self = GetCurrentThreadId();
        if (holder == 0 || holder == self)
        {
            return;
        }

        if (!AttachThreadInput(self, holder, true))
        {
            return;
        }

        try
        {
            SetForegroundWindow(target);
        }
        finally
        {
            AttachThreadInput(self, holder, false);
        }
    }

    // ------------------------------------------------------------------ tra cứu cửa sổ
    private bool IsArmed => DateTime.UtcNow.Ticks < Interlocked.Read(ref _armedUntilTicks);

    private static string TitleOf(IntPtr handle)
    {
        var buffer = new char[256];
        var length = GetWindowText(handle, buffer, buffer.Length);
        return length > 0 ? new string(buffer, 0, length) : string.Empty;
    }

    private List<SteamWindow> EnumerateSteamWindows()
    {
        var found = new List<SteamWindow>();

        // Callback phải sống hết lời gọi EnumWindows — biến cục bộ là đủ vì gọi đồng bộ.
        bool Visit(IntPtr handle, IntPtr _)
        {
            if (handle != IntPtr.Zero && IsWindowVisible(handle) && IsSteamProcessWindow(handle))
            {
                found.Add(new SteamWindow(handle, TitleOf(handle), GetWindow(handle, GwOwner)));
            }

            return true;
        }

        EnumWindows(Visit, IntPtr.Zero);
        return found;
    }

    private bool IsSteamProcessWindow(IntPtr handle)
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

    /// <summary>Nguyên trạng của một cửa sổ đang bị giữ, để trả về được nếu hoá ra không phải popup.</summary>
    private readonly record struct HeldWindow(
        Rect Rect,
        int ExStyle,
        DateTime HeldSince,
        bool Confirmed = false,
        DateTime CloseAt = default,
        int Tries = 0);

    // ------------------------------------------------------------------ Win32
    private const int ParkX = -32000;
    private const int ParkY = -32000;
    private const int SwHide = 0;
    private const uint WmClose = 0x0010;
    private const uint WmTimer = 0x0113;
    private const uint WmQuit = 0x0012;
    private const uint GwOwner = 4;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFramechanged = 0x0020;
    private const uint SwpNoOwnerZOrder = 0x0200;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    private const int GwlExstyle = -20;
    private const int WsExToolwindow = 0x00000080;
    private const int WsExNoactivate = 0x08000000;

    private const uint EventSystemForeground = 0x0003;
    private const uint EventObjectCreate = 0x8000;
    private const uint EventObjectShow = 0x8002;
    private const int ObjidWindow = 0;
    private const int ChildidSelf = 0;

    /// <summary>Nhận sự kiện ngoài tiến trình (không inject DLL) và bỏ qua cửa sổ của chính tool.</summary>
    private const uint HookFlags = 0x0000 | 0x0002;   // WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS

    private delegate bool EnumWindowsProc(IntPtr handle, IntPtr lParam);

    private delegate void WinEventProc(
        IntPtr hook,
        uint eventType,
        IntPtr handle,
        int objectId,
        int childId,
        uint threadId,
        uint timestamp);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr Hwnd;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int PointX;
        public int PointY;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr module,
        WinEventProc callback,
        uint processId,
        uint threadId,
        uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll", EntryPoint = "GetMessageW")]
    private static extern int GetMessage(out Msg message, IntPtr handle, uint filterMin, uint filterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref Msg message);

    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static extern IntPtr DispatchMessage(ref Msg message);

    [DllImport("user32.dll", EntryPoint = "PostThreadMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(uint threadId, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr SetTimer(IntPtr handle, IntPtr eventId, uint intervalMs, IntPtr callback);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool KillTimer(IntPtr handle, IntPtr eventId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint attachTo, uint attachFrom, [MarshalAs(UnmanagedType.Bool)] bool attach);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr handle, out Rect rect);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr handle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr handle, int index, int value);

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
