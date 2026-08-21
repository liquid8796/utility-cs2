using System.Threading;
using CS2Utility.Services;
using Xunit;

namespace CS2Utility.Tests;

/// <summary>
/// Mutex Windows thuộc sở hữu của THREAD, và cùng một thread giành lại thì luôn thành công.
/// Nên mọi lần "giả làm bản thứ hai" ở đây đều phải chạy trên thread khác, không thì test
/// xanh giả trong khi ngoài đời vẫn mở được hai app.
/// </summary>
public sealed class SingleInstanceGuardTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>Tên riêng cho mỗi test: tên thật là toàn máy, dùng nó là đỏ oan khi app đang mở.</summary>
    private readonly string _scope = ".test." + Guid.NewGuid().ToString("N");

    private static T OnSeparateThread<T>(Func<T> work)
    {
        var result = default(T)!;
        var thread = new Thread(() => result = work()) { IsBackground = true };
        thread.Start();

        Assert.True(thread.Join(Timeout), "Thread phụ không kết thúc kịp.");
        return result;
    }

    [Fact]
    public void FirstLaunch_TakesTheSlot()
    {
        using var guard = SingleInstanceGuard.TryAcquire(_scope);

        Assert.NotNull(guard);
    }

    [Fact]
    public void SecondLaunch_IsRefused()
    {
        using var first = SingleInstanceGuard.TryAcquire(_scope);
        Assert.NotNull(first);

        var second = OnSeparateThread(() => SingleInstanceGuard.TryAcquire(_scope));

        Assert.Null(second);
    }

    [Fact]
    public void SecondLaunch_WakesTheRunningInstance()
    {
        // Đây mới là điểm mấu chốt của tính năng: bản đang chạy có thể đang ẩn dưới khay,
        // nên bản thứ hai từ chối chưa đủ — nó phải gọi được bản kia ra trước mặt người dùng.
        using var first = SingleInstanceGuard.TryAcquire(_scope);
        Assert.NotNull(first);

        using var woken = new ManualResetEventSlim(false);
        first.ActivationRequested += (_, _) => woken.Set();

        var second = OnSeparateThread(() => SingleInstanceGuard.TryAcquire(_scope));
        Assert.Null(second);

        Assert.True(woken.Wait(Timeout), "Bản đang chạy không nhận được tín hiệu đánh thức.");
    }

    [Fact]
    public void SlotIsFreed_AfterTheRunningInstanceExits()
    {
        // Đóng app rồi mở lại phải vào được. Nếu Dispose không nhả mutex thì người dùng
        // không bao giờ mở lại được app cho tới khi đăng xuất Windows.
        var first = SingleInstanceGuard.TryAcquire(_scope);
        Assert.NotNull(first);
        first.Dispose();

        using var second = OnSeparateThread(() => SingleInstanceGuard.TryAcquire(_scope));

        Assert.NotNull(second);
    }

    [Fact]
    public void CrashedInstance_DoesNotLockTheAppForever()
    {
        // App bị kill / crash: thread đang giữ mutex chết mà không nhả. Windows đánh dấu mutex
        // là "bỏ rơi" và lần chờ kế tiếp NÉM exception thay vì trả về true — nuốt sai chỗ đó là
        // một lần crash khoá luôn app cho tới khi đăng xuất Windows.
        SingleInstanceGuard? orphan = null;
        var crashed = new Thread(() => orphan = SingleInstanceGuard.TryAcquire(_scope)) { IsBackground = true };
        crashed.Start();
        Assert.True(crashed.Join(Timeout), "Thread giả lập crash không kết thúc kịp.");
        Assert.NotNull(orphan);

        using var afterCrash = OnSeparateThread(() => SingleInstanceGuard.TryAcquire(_scope));

        Assert.NotNull(afterCrash);
        orphan.Dispose();
    }

    [Fact]
    public void WakeSignal_ArrivesEveryTime_NotJustOnce()
    {
        // Event dùng AutoReset: phải tự nhả sau mỗi lần bắn, không thì mở app lần thứ ba
        // trở đi sẽ im ru.
        using var first = SingleInstanceGuard.TryAcquire(_scope);
        Assert.NotNull(first);

        var count = 0;
        using var woken = new SemaphoreSlim(0);
        first.ActivationRequested += (_, _) =>
        {
            Interlocked.Increment(ref count);
            woken.Release();
        };

        for (var attempt = 0; attempt < 3; attempt++)
        {
            Assert.Null(OnSeparateThread(() => SingleInstanceGuard.TryAcquire(_scope)));
            Assert.True(woken.Wait(Timeout), $"Không nhận được tín hiệu ở lần mở thứ {attempt + 2}.");
        }

        Assert.Equal(3, Volatile.Read(ref count));
    }
}
