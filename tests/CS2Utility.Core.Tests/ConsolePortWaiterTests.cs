using CS2Utility.Core.Services.AutoConnect;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class ConsolePortWaiterTests
{
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(10);

    private static ConsolePortWaiter NewWaiter() => new(Grace);

    private static TimeSpan Sec(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void Cs2NotRunning_NeverGivesUp()
    {
        // Người dùng đang bật game — cổng đóng là đương nhiên, chờ bao lâu cũng phải chờ.
        var waiter = NewWaiter();

        Assert.False(waiter.ShouldGiveUp(cs2Running: false, Sec(0)));
        Assert.False(waiter.ShouldGiveUp(cs2Running: false, Sec(60)));
        Assert.False(waiter.ShouldGiveUp(cs2Running: false, Sec(3600)));
    }

    [Fact]
    public void Cs2Running_GivesUpOnlyAfterGrace()
    {
        var waiter = NewWaiter();

        Assert.False(waiter.ShouldGiveUp(cs2Running: true, Sec(100)));
        Assert.False(waiter.ShouldGiveUp(cs2Running: true, Sec(105)));
        Assert.False(waiter.ShouldGiveUp(cs2Running: true, Sec(109.9)));

        // Đúng mốc grace mới bỏ cuộc — không sớm hơn.
        Assert.True(waiter.ShouldGiveUp(cs2Running: true, Sec(110)));
    }

    [Fact]
    public void GraceStartsWhenCs2Appears_NotWhenSessionStarts()
    {
        // Phiên chạy từ lâu rồi CS2 mới bật: phải cho game đủ 10s để mở cổng, nếu không
        // lần thử ngay sau khi game vừa hiện lên sẽ bị kết luận "không có cổng" oan.
        var waiter = NewWaiter();

        Assert.False(waiter.ShouldGiveUp(cs2Running: false, Sec(300)));
        Assert.False(waiter.ShouldGiveUp(cs2Running: true, Sec(301)));
        Assert.False(waiter.ShouldGiveUp(cs2Running: true, Sec(310)));
        Assert.True(waiter.ShouldGiveUp(cs2Running: true, Sec(311)));
    }

    [Fact]
    public void Cs2Restarting_ResetsTheGrace()
    {
        // CS2 tắt đi bật lại giữa chừng: đồng hồ phải tính lại từ lần chạy mới, chứ không
        // được cộng dồn thời gian của lần chạy trước.
        var waiter = NewWaiter();

        Assert.False(waiter.ShouldGiveUp(cs2Running: true, Sec(0)));
        Assert.False(waiter.ShouldGiveUp(cs2Running: true, Sec(9)));
        Assert.False(waiter.ShouldGiveUp(cs2Running: false, Sec(10)));   // game tắt
        Assert.False(waiter.ShouldGiveUp(cs2Running: true, Sec(11)));    // bật lại
        Assert.False(waiter.ShouldGiveUp(cs2Running: true, Sec(20)));
        Assert.True(waiter.ShouldGiveUp(cs2Running: true, Sec(21)));
    }

    [Fact]
    public void Reset_AfterSuccessfulConnect_StartsCountingAgain()
    {
        // Setup dùng được cổng thật (Workshop Tools): nối được rồi mà lát sau rớt thì lần
        // rớt đó phải được chờ lại đủ grace, không được bỏ cuộc ngay vì đồng hồ cũ.
        var waiter = NewWaiter();

        Assert.False(waiter.ShouldGiveUp(cs2Running: true, Sec(0)));
        Assert.False(waiter.ShouldGiveUp(cs2Running: true, Sec(9)));

        waiter.Reset();

        Assert.False(waiter.ShouldGiveUp(cs2Running: true, Sec(10)));
        Assert.False(waiter.ShouldGiveUp(cs2Running: true, Sec(19)));
        Assert.True(waiter.ShouldGiveUp(cs2Running: true, Sec(20)));
    }

    [Fact]
    public void GivingUp_IsSticky_WhileCs2KeepsRunning()
    {
        // Đã kết luận là không có cổng thì mọi lần hỏi sau vẫn phải là "bỏ cuộc", nếu không
        // vòng ngoài sẽ lại rơi vào chờ đợi vô tận.
        var waiter = NewWaiter();

        Assert.False(waiter.ShouldGiveUp(cs2Running: true, Sec(0)));
        Assert.True(waiter.ShouldGiveUp(cs2Running: true, Sec(10)));
        Assert.True(waiter.ShouldGiveUp(cs2Running: true, Sec(11)));
        Assert.True(waiter.ShouldGiveUp(cs2Running: true, Sec(500)));
    }
}
