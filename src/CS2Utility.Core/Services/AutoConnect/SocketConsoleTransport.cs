using System.Net.Sockets;
using System.Threading.Channels;

namespace CS2Utility.Core.Services.AutoConnect;

/// <summary>
/// Kênh console chạy trên TCP tới localhost. Lớp con quyết định cách mã hoá lệnh
/// gửi đi và cách bóc các dòng nhận về.
/// </summary>
internal abstract class SocketConsoleTransport : IAsyncDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);

    private readonly ChannelWriter<ConsoleSignal> _sink;
    private TcpClient? _client;
    private NetworkStream? _stream;
    private Task? _readLoop;

    protected SocketConsoleTransport(ChannelWriter<ConsoleSignal> sink) => _sink = sink;

    /// <summary>Tên hiển thị của kênh (vconsole / netcon).</summary>
    public abstract string Name { get; }

    /// <summary>Kết nối và bắt đầu đọc. Trả về false nếu cổng không mở.</summary>
    public async Task<bool> TryConnectAsync(int port, CancellationToken cancellationToken)
    {
        var client = new TcpClient();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ConnectTimeout);
            await client.ConnectAsync("127.0.0.1", port, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException)
        {
            client.Dispose();
            return false;
        }

        _client = client;
        _stream = client.GetStream();
        _readLoop = Task.Run(() => RunReadLoopAsync(_stream, cancellationToken), CancellationToken.None);
        return true;
    }

    /// <summary>Gửi một lệnh console. Trả về false nếu socket đã chết.</summary>
    public async Task<bool> SendAsync(string command, CancellationToken cancellationToken)
    {
        if (_stream is not { } stream)
        {
            return false;
        }

        try
        {
            await stream.WriteAsync(Encode(command), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stream?.Dispose();
        _client?.Dispose();
        _stream = null;
        _client = null;

        if (_readLoop is { } loop)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Vòng đọc luôn kết thúc bằng exception khi socket bị đóng — đó là ý đồ.
            }

            _readLoop = null;
        }
    }

    protected abstract ReadOnlyMemory<byte> Encode(string command);

    protected abstract Task ReadLoopAsync(NetworkStream stream, CancellationToken cancellationToken);

    protected void Publish(string raw) => ConsoleSink.Publish(_sink, raw);

    /// <summary>Đọc đủ <paramref name="buffer"/> byte; false nếu socket đóng giữa chừng.</summary>
    protected static async Task<bool> ReadExactAsync(
        NetworkStream stream,
        Memory<byte> buffer,
        CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[offset..], cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return false;
            }

            offset += read;
        }

        return true;
    }

    private async Task RunReadLoopAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        try
        {
            await ReadLoopAsync(stream, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException
                                       or OperationCanceledException)
        {
            // Socket đứt hoặc bị huỷ — báo cho engine biết qua tín hiệu bên dưới.
        }
        finally
        {
            _sink.TryWrite(ConsoleSignal.Disconnected);
        }
    }
}
