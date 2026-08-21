using System.Diagnostics;

namespace CS2Utility.Core.Services.AutoConnect;

/// <summary>CS2 có đang chạy không — chỉ đọc danh sách tiến trình, không mở/đọc/ghi gì vào game.</summary>
internal static class Cs2Process
{
    private const string ProcessName = "cs2";

    public static bool IsRunning()
    {
        var processes = Process.GetProcessesByName(ProcessName);
        try
        {
            return processes.Length > 0;
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }
}

/// <summary>
/// Quyết định khi nào thôi chờ cổng console của CS2.
///
/// Chờ mãi là ĐÚNG khi CS2 chưa bật — người dùng đang mở game, cổng sẽ có sau. Nhưng CS2
/// đã chạy sẵn một lúc mà cổng vẫn đóng thì chờ thêm cũng vô ích: bản CS2 bán lẻ trên
/// Windows không mở cổng console, kể cả khi Launch Options đã có <c>-vconsole</c>. Trước
/// đây tool cứ thử lại mỗi 3 giây vô tận kèm lời khuyên "hãy thêm -vconsole" — người dùng
/// đã thêm rồi vẫn bị nhắc, và không bao giờ thoát ra được.
/// </summary>
internal sealed class ConsolePortWaiter(TimeSpan grace)
{
    /// <summary>Mốc bắt đầu tính giờ: lần đầu thấy CS2 chạy mà cổng vẫn không mở.</summary>
    private TimeSpan? _closedSince;

    /// <summary>Nối được cổng rồi — quên mốc cũ đi, lần rớt sau tính lại từ đầu.</summary>
    public void Reset() => _closedSince = null;

    /// <summary>
    /// Đã đến lúc bỏ cổng này để chuyển phương án khác chưa?
    /// </summary>
    /// <param name="cs2Running">CS2 có đang chạy không.</param>
    /// <param name="now">Đồng hồ của phiên.</param>
    public bool ShouldGiveUp(bool cs2Running, TimeSpan now)
    {
        if (!cs2Running)
        {
            // Game chưa bật thì cổng đóng là chuyện đương nhiên, không tính là hết cách.
            _closedSince = null;
            return false;
        }

        _closedSince ??= now;
        return now - _closedSince.Value >= grace;
    }
}
