using System.Runtime.InteropServices;
using System.Threading;

namespace CS2Utility.Services;

/// <summary>
/// Giữ cho mỗi phiên đăng nhập chỉ có một CS2 Utility đang chạy.
///
/// Mở app lần hai không tạo thêm cửa sổ mà đánh thức bản đang chạy rồi tự thoát. Điều này
/// thành ra quan trọng từ khi có tuỳ chọn thu xuống khay: bản đầu nằm ẩn dưới khay nên
/// người dùng không thấy nó, bấm shortcut lần nữa là có hai bản cùng lái auto connect và
/// bunny hop mà không ai hay.
///
/// Dùng mutex có tên (ai giữ chỗ) + event có tên (gọi bản đang giữ chỗ ra), đều mang tiền tố
/// <c>Local\</c> nên phạm vi là từng phiên đăng nhập: hai người dùng chung một máy vẫn mở
/// được app riêng.
/// </summary>
internal sealed class SingleInstanceGuard : IDisposable
{
    // GUID để không đụng tên với bất kỳ ứng dụng nào khác trên máy.
    private const string MutexName = @"Local\CS2Utility.Instance.43b280ce-0ebf-4d75-8716-080b069facc1";
    private const string SignalName = @"Local\CS2Utility.Activate.43b280ce-0ebf-4d75-8716-080b069facc1";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _signal;
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread _listener;

    private bool _disposed;

    private SingleInstanceGuard(Mutex mutex, EventWaitHandle signal)
    {
        _mutex = mutex;
        _signal = signal;

        _listener = new Thread(Listen)
        {
            IsBackground = true,
            Name = "SingleInstanceListener",
        };

        _listener.Start();
    }

    /// <summary>Bản đang chạy được gọi ra trước mặt người dùng. Bắn trên thread nền.</summary>
    public event EventHandler? ActivationRequested;

    /// <summary>
    /// Giành quyền làm bản duy nhất.
    /// </summary>
    /// <returns>
    /// <see langword="null"/> nếu đã có bản khác đang chạy — lúc đó bản kia đã được đánh thức
    /// và tiến trình hiện tại nên thoát ngay.
    /// </returns>
    public static SingleInstanceGuard? TryAcquire() => TryAcquire(string.Empty);

    /// <param name="scope">
    /// Hậu tố cho tên mutex/event. Chỉ test truyền vào: tên thật mang phạm vi toàn máy nên
    /// test chạy lúc app đang mở sẽ đỏ oan, và các test cũng sẽ giành chỗ lẫn nhau.
    /// </param>
    internal static SingleInstanceGuard? TryAcquire(string scope)
    {
        var mutexName = MutexName + scope;
        var signalName = SignalName + scope;

        for (var attempt = 0; ; attempt++)
        {
            if (TryOwnSlot(mutexName) is { } mutex)
            {
                return new SingleInstanceGuard(
                    mutex,
                    new EventWaitHandle(initialState: false, EventResetMode.AutoReset, signalName));
            }

            if (WakeExistingInstance(signalName) || attempt >= RetryAttempts)
            {
                return null;
            }

            // Giành hụt chỗ nhưng lại không tìm thấy ai để gọi ⇒ bản kia đang tắt dở, vừa nhả
            // event xong mà chưa nhả mutex. Thử lại đúng một lần: để người dùng bấm mở app mà
            // chẳng có gì chạy lên thì khó hiểu hơn nhiều so với việc chờ thêm một nhịp.
            Thread.Sleep(RetryDelayMs);
        }
    }

    /// <summary>Giành mutex. Trả về null nếu bản khác đang giữ.</summary>
    private static Mutex? TryOwnSlot(string mutexName)
    {
        var mutex = new Mutex(initiallyOwned: false, mutexName);

        bool owned;
        try
        {
            owned = mutex.WaitOne(TimeSpan.Zero, exitContext: false);
        }
        catch (AbandonedMutexException)
        {
            // Bản trước chết mà chưa kịp nhả (crash, bị kill). Mutex vẫn về tay mình — coi như
            // giành được, đừng để một lần crash khoá app lại cho tới khi đăng xuất Windows.
            owned = true;
        }

        if (owned)
        {
            return mutex;
        }

        mutex.Dispose();
        return null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _stop.Cancel();
        _listener.Join(ListenerExitTimeoutMs);

        // ReleaseMutex phải gọi từ đúng thread đã giành nó — cả TryAcquire lẫn Dispose đều
        // chạy trên thread UI nên điều kiện này luôn đúng.
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Không phải chủ sở hữu (đã bị bỏ rơi từ trước) — đóng handle là đủ.
        }

        _mutex.Dispose();
        _signal.Dispose();
        _stop.Dispose();
    }

    /// <returns><see langword="false"/> nếu không tìm thấy bản nào để gọi.</returns>
    private static bool WakeExistingInstance(string signalName)
    {
        // Nhường quyền đưa cửa sổ lên trước. SetForegroundWindow gọi từ tiến trình nền bị
        // Windows chặn thẳng; bản đang chạy chỉ dựng được cửa sổ lên nếu tiến trình vừa được
        // người dùng khởi động (chính mình) cho phép trước khi thoát.
        AllowSetForegroundWindow(AsfwAny);

        if (!EventWaitHandle.TryOpenExisting(signalName, out var signal))
        {
            // Bản kia đang tắt dở hoặc chưa kịp tạo event — không có ai để gọi.
            return false;
        }

        using (signal)
        {
            signal.Set();
        }

        return true;
    }

    private void Listen()
    {
        var handles = new WaitHandle[] { _signal, _stop.Token.WaitHandle };

        while (WaitHandle.WaitAny(handles) == SignalIndex)
        {
            ActivationRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private const int SignalIndex = 0;
    private const int RetryAttempts = 1;
    private const int RetryDelayMs = 250;
    private const int ListenerExitTimeoutMs = 2000;
    private const uint AsfwAny = 0xFFFFFFFF;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
