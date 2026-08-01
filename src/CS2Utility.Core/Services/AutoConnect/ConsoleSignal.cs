using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace CS2Utility.Core.Services.AutoConnect;

/// <summary>
/// Một sự kiện từ console CS2: hoặc là một dòng text, hoặc là tín hiệu kênh đã đứt.
/// </summary>
internal readonly record struct ConsoleSignal(string? Line)
{
    /// <summary>Kênh tới game đã đóng — phải kết nối lại.</summary>
    public static ConsoleSignal Disconnected => new((string?)null);

    public bool IsDisconnected => Line is null;
}

/// <summary>Chuẩn hoá và đẩy các dòng console vào hàng đợi dùng chung.</summary>
internal static partial class ConsoleSink
{
    /// <summary>Đẩy một dòng thô vào hàng đợi; bỏ qua dòng rỗng sau khi làm sạch.</summary>
    public static void Publish(ChannelWriter<ConsoleSignal> sink, string raw)
    {
        var line = AnsiEscapeRegex().Replace(raw, string.Empty).TrimEnd('\r');
        if (line.Length > 0)
        {
            sink.TryWrite(new ConsoleSignal(line));
        }
    }

    [GeneratedRegex("\x1b\\[[0-9;]*[A-Za-z]")]
    private static partial Regex AnsiEscapeRegex();
}
