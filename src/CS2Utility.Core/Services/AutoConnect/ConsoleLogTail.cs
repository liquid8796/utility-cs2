using System.Text;
using System.Threading.Channels;
using CS2Utility.Core.Abstractions;

namespace CS2Utility.Core.Services.AutoConnect;

/// <summary>
/// Dò file console.log mà launch option <c>-condebug</c> sinh ra.
/// Ưu tiên bản cài CS2 mà tool đã phát hiện, sau đó tới các đường dẫn Steam mặc định.
/// Không hề đọc tiến trình game — chỉ đi từ registry Steam như phần còn lại của tool.
/// </summary>
internal static class ConsoleLogLocator
{
    private static readonly string[] DefaultPaths =
    [
        @"C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive\game\csgo\console.log",
        @"C:\Program Files\Steam\steamapps\common\Counter-Strike Global Offensive\game\csgo\console.log",
    ];

    /// <summary>Đường dẫn console.log đang tồn tại, hoặc null.</summary>
    public static string? FindExisting(ICs2Locator locator)
    {
        foreach (var candidate in Candidates(locator))
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// Đường dẫn tốt nhất để chờ file xuất hiện: ưu tiên file đã có, sau đó là
    /// đường dẫn có thư mục cha tồn tại (tức CS2 nằm ở đó nhưng chưa bật -condebug).
    /// </summary>
    public static string? BestGuess(ICs2Locator locator)
    {
        var candidates = Candidates(locator).ToList();

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        foreach (var candidate in candidates)
        {
            var folder = Path.GetDirectoryName(candidate);
            if (folder is not null && Directory.Exists(folder))
            {
                return candidate;
            }
        }

        return null;
    }

    private static IEnumerable<string> Candidates(ICs2Locator locator)
    {
        if (locator.Locate() is { } installation)
        {
            yield return installation.ConsoleLogPath;
        }

        foreach (var path in DefaultPaths)
        {
            yield return path;
        }
    }
}

/// <summary>
/// Đọc đuôi file console.log theo thời gian thực (như <c>tail -f</c>) và đẩy
/// từng dòng mới vào hàng đợi console dùng chung.
/// </summary>
internal sealed class ConsoleLogTail : IAsyncDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(200);

    private readonly Task _loop;
    private readonly CancellationTokenSource _cts;

    private ConsoleLogTail(string path, ChannelWriter<ConsoleSignal> sink, CancellationToken cancellationToken)
    {
        Path = path;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _loop = Task.Run(() => TailAsync(path, sink, _cts.Token), CancellationToken.None);
    }

    public string Path { get; }

    public static ConsoleLogTail Start(
        string path,
        ChannelWriter<ConsoleSignal> sink,
        CancellationToken cancellationToken) => new(path, sink, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);

        try
        {
            await _loop.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Vòng đọc dừng bằng cancel — không có gì để xử lý.
        }

        _cts.Dispose();
    }

    private static async Task TailAsync(
        string path,
        ChannelWriter<ConsoleSignal> sink,
        CancellationToken cancellationToken)
    {
        // FileShare rộng nhất có thể: CS2 đang mở file này để ghi liên tục.
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);

        stream.Seek(0, SeekOrigin.End);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);

        while (!cancellationToken.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
                continue;
            }

            ConsoleSink.Publish(sink, line);
        }
    }
}
