using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using CS2Utility.Core.Abstractions;

namespace CS2Utility.Core.Services.BunnyHop;

/// <summary>
/// Scheduler one-shot dành cho vòng lặp input ngắn. Worker nền chờ đồng thời
/// timer, cancellation và dispose nên không cần busy-spin và không tạo backlog.
/// </summary>
internal sealed class WindowsHighResolutionTickScheduler : IInputTickScheduler
{
    private static readonly TimeSpan WorkerExitTimeout = TimeSpan.FromSeconds(3);

    private readonly object _gate = new();
    private readonly AutoResetEvent _requestAvailable = new(initialState: false);
    private readonly ManualResetEvent _cancellationRequested = new(initialState: false);
    private readonly ManualResetEvent _stopRequested = new(initialState: false);
    private readonly IOneShotWaitableTimer _timer;
    private readonly Thread _worker;

    private TickRequest? _activeRequest;
    private Exception? _terminalFailure;
    private bool _disposed;
    private int _resourcesDisposed;

    internal WindowsHighResolutionTickScheduler()
        : this(static highResolution => WindowsOneShotWaitableTimer.Create(highResolution))
    {
    }

    internal WindowsHighResolutionTickScheduler(OneShotTimerFactory timerFactory)
    {
        ArgumentNullException.ThrowIfNull(timerFactory);

        _timer = CreateTimerWithFallback(timerFactory);
        IsHighResolution = _timer.IsHighResolution;
        _worker = new Thread(RunWorker)
        {
            IsBackground = true,
            Name = "CS2 input tick scheduler",
        };

        try
        {
            _worker.Start();
        }
        catch
        {
            DisposeResources();
            throw;
        }
    }

    public bool IsHighResolution { get; }

    public ValueTask WaitForNextTickAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        if (delay <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(delay), delay, "Độ trễ phải lớn hơn zero.");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return new ValueTask(Task.FromCanceled(cancellationToken));
        }

        TickRequest request;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_terminalFailure is { } terminalFailure)
            {
                return new ValueTask(Task.FromException(terminalFailure));
            }

            if (_activeRequest is not null)
            {
                throw new InvalidOperationException("Scheduler chỉ hỗ trợ một tick đang chờ.");
            }

            // Mọi callback cancellation của request trước đã được Dispose trước
            // khi _activeRequest được gỡ, nên reset ở đây không thể nuốt tín hiệu mới.
            _cancellationRequested.Reset();
            request = new TickRequest(delay, cancellationToken);
            _activeRequest = request;

            try
            {
                if (cancellationToken.CanBeCanceled)
                {
                    request.CancellationRegistration = cancellationToken.UnsafeRegister(
                        static state => ((WindowsHighResolutionTickScheduler)state!).SignalCancellation(),
                        this);
                }

                _requestAvailable.Set();
            }
            catch
            {
                _activeRequest = null;
                request.CancellationRegistration.Dispose();
                throw;
            }
        }

        return new ValueTask(request.Completion.Task);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        // Stop nằm trong cả hai wait-set (idle và active), nên chỉ cần phát đúng
        // event này. Phát thêm event sau Stop tạo race: worker có thể cleanup các
        // handle ngay giữa hai lệnh Set của chính Dispose.
        try
        {
            _stopRequested.Set();
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _resourcesDisposed) != 0)
        {
            // Worker đã quan sát Stop/terminal state và hoàn tất cleanup.
        }

        // Không join chính worker nếu Dispose vô tình được gọi từ callback nội bộ.
        if (Environment.CurrentManagedThreadId == _worker.ManagedThreadId)
        {
            return;
        }

        if (_worker.Join(WorkerExitTimeout))
        {
            DisposeResources();
        }
        // Nếu một primitive native bất thường giữ worker quá lâu, giữ nguyên các
        // handle để thread nền không dùng phải handle đã đóng. Worker sẽ tự cleanup.
    }

    private void RunWorker()
    {
        WaitHandle[] idleHandles = [_stopRequested, _requestAvailable];
        WaitHandle[] activeHandles = [_stopRequested, _cancellationRequested, _timer.Signal];

        try
        {
            while (true)
            {
                var idleResult = WaitHandle.WaitAny(idleHandles);
                if (idleResult == 0)
                {
                    CompleteActiveRequest(RequestCompletion.Disposed, exception: null);
                    return;
                }

                var request = GetActiveRequest();
                if (request is null)
                {
                    continue;
                }

                if (request.CancellationToken.IsCancellationRequested)
                {
                    CompleteActiveRequest(RequestCompletion.Canceled, exception: null);
                    continue;
                }

                // Relative one-shot: deadline luôn tính từ lần arm hiện tại. Không
                // có period native nên scheduler không thể dồn tick sau một stall.
                _timer.ArmRelative(request.Delay);

                var activeResult = WaitHandle.WaitAny(activeHandles);
                switch (activeResult)
                {
                    case 0:
                        _timer.Cancel();
                        CompleteActiveRequest(RequestCompletion.Disposed, exception: null);
                        return;

                    case 1:
                        _timer.Cancel();
                        CompleteActiveRequest(RequestCompletion.Canceled, exception: null);
                        break;

                    case 2:
                        CompleteActiveRequest(RequestCompletion.Succeeded, exception: null);
                        break;

                    default:
                        throw new InvalidOperationException("WaitAny trả về chỉ số handle không hợp lệ.");
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            lock (_gate)
            {
                _terminalFailure ??= exception;
            }

            TryCancelTimer();
            CompleteActiveRequest(RequestCompletion.Faulted, exception);
        }
        finally
        {
            if (Volatile.Read(ref _disposed))
            {
                DisposeResources();
            }
        }
    }

    private TickRequest? GetActiveRequest()
    {
        lock (_gate)
        {
            return _activeRequest;
        }
    }

    private void CompleteActiveRequest(RequestCompletion completion, Exception? exception)
    {
        TickRequest? request;
        lock (_gate)
        {
            request = _activeRequest;
        }

        if (request is null)
        {
            return;
        }

        // Dispose registration trước khi cho phép request kế tiếp để callback cũ
        // không thể để lại cancellation event cho một tick mới.
        request.CancellationRegistration.Dispose();
        _cancellationRequested.Reset();

        lock (_gate)
        {
            if (!ReferenceEquals(_activeRequest, request))
            {
                return;
            }

            _activeRequest = null;
        }

        if (completion == RequestCompletion.Succeeded && request.CancellationToken.IsCancellationRequested)
        {
            completion = RequestCompletion.Canceled;
        }

        switch (completion)
        {
            case RequestCompletion.Succeeded:
                request.Completion.TrySetResult();
                break;

            case RequestCompletion.Canceled:
                request.Completion.TrySetCanceled(request.CancellationToken);
                break;

            case RequestCompletion.Disposed:
                request.Completion.TrySetException(
                    new ObjectDisposedException(nameof(WindowsHighResolutionTickScheduler)));
                break;

            case RequestCompletion.Faulted:
                request.Completion.TrySetException(
                    exception ?? new InvalidOperationException("Input tick scheduler đã dừng ngoài dự kiến."));
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(completion));
        }
    }

    private void SignalCancellation()
    {
        try
        {
            _cancellationRequested.Set();
        }
        catch (ObjectDisposedException)
        {
            // Registration luôn được dọn trước handle; nhánh này chỉ là bảo vệ
            // cuối cùng nếu runtime gọi callback đồng thời với process shutdown.
        }
    }

    private void TryCancelTimer()
    {
        try
        {
            _timer.Cancel();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Scheduler đã terminal; cancellation ở đây chỉ là cleanup best effort.
        }
    }

    private void DisposeResources()
    {
        if (Interlocked.Exchange(ref _resourcesDisposed, 1) != 0)
        {
            return;
        }

        _timer.Dispose();
        _cancellationRequested.Dispose();
        _requestAvailable.Dispose();
        _stopRequested.Dispose();
    }

    private static IOneShotWaitableTimer CreateTimerWithFallback(OneShotTimerFactory timerFactory)
    {
        try
        {
            return timerFactory(highResolution: true) ??
                   throw new InvalidOperationException("Timer factory trả về null.");
        }
        catch (Exception exception) when (IsHighResolutionCreationFailure(exception))
        {
            return timerFactory(highResolution: false) ??
                   throw new InvalidOperationException("Fallback timer factory trả về null.");
        }
    }

    private static bool IsHighResolutionCreationFailure(Exception exception) =>
        exception is Win32Exception or EntryPointNotFoundException or PlatformNotSupportedException;

    internal delegate IOneShotWaitableTimer OneShotTimerFactory(bool highResolution);

    internal interface IOneShotWaitableTimer : IDisposable
    {
        bool IsHighResolution { get; }

        WaitHandle Signal { get; }

        void ArmRelative(TimeSpan delay);

        void Cancel();
    }

    private sealed class TickRequest(TimeSpan delay, CancellationToken cancellationToken)
    {
        internal TimeSpan Delay { get; } = delay;

        internal CancellationToken CancellationToken { get; } = cancellationToken;

        internal TaskCompletionSource Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal CancellationTokenRegistration CancellationRegistration { get; set; }
    }

    private enum RequestCompletion
    {
        Succeeded,
        Canceled,
        Disposed,
        Faulted,
    }
}

internal sealed class WindowsOneShotWaitableTimer : WindowsHighResolutionTickScheduler.IOneShotWaitableTimer
{
    private const uint CreateWaitableTimerHighResolution = 0x00000002;
    private const uint TimerModifyState = 0x00000002;
    private const uint Synchronize = 0x00100000;

    private readonly SafeWaitHandle _safeHandle;
    private readonly NativeTimerWaitHandle _signal;
    private int _disposed;

    private WindowsOneShotWaitableTimer(SafeWaitHandle safeHandle, bool isHighResolution)
    {
        _safeHandle = safeHandle;
        _signal = new NativeTimerWaitHandle(safeHandle);
        IsHighResolution = isHighResolution;
    }

    public bool IsHighResolution { get; }

    public WaitHandle Signal => _signal;

    internal static WindowsOneShotWaitableTimer Create(bool highResolution)
    {
        var flags = highResolution ? CreateWaitableTimerHighResolution : 0u;
        var safeHandle = CreateWaitableTimerEx(
            IntPtr.Zero,
            timerName: null,
            flags,
            TimerModifyState | Synchronize);

        if (safeHandle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            safeHandle.Dispose();
            throw new Win32Exception(error, highResolution
                ? "Không thể tạo high-resolution waitable timer."
                : "Không thể tạo fallback waitable timer.");
        }

        try
        {
            return new WindowsOneShotWaitableTimer(safeHandle, highResolution);
        }
        catch
        {
            safeHandle.Dispose();
            throw;
        }
    }

    public void ArmRelative(TimeSpan delay)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        // TimeSpan tick và LARGE_INTEGER due-time đều dùng đơn vị 100 ns. Giá trị
        // âm yêu cầu Windows tính deadline tương đối từ thời điểm SetWaitableTimer.
        var dueTime = -Math.Max(1L, delay.Ticks);
        if (!SetWaitableTimer(
                _safeHandle,
                ref dueTime,
                periodMilliseconds: 0,
                completionRoutine: IntPtr.Zero,
                argument: IntPtr.Zero,
                resumeSystem: false))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Không thể arm input waitable timer.");
        }
    }

    public void Cancel()
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            _ = CancelWaitableTimer(_safeHandle);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _signal.Dispose();
    }

    private sealed class NativeTimerWaitHandle : WaitHandle
    {
        internal NativeTimerWaitHandle(SafeWaitHandle safeHandle)
        {
            SafeWaitHandle = safeHandle;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWaitableTimerExW", SetLastError = true)]
    private static extern SafeWaitHandle CreateWaitableTimerEx(
        IntPtr timerAttributes,
        string? timerName,
        uint flags,
        uint desiredAccess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(
        SafeWaitHandle timer,
        ref long dueTime,
        int periodMilliseconds,
        IntPtr completionRoutine,
        IntPtr argument,
        [MarshalAs(UnmanagedType.Bool)] bool resumeSystem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CancelWaitableTimer(SafeWaitHandle timer);
}
