using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using CS2Utility.Core.Services.AutoConnect;

namespace CS2Utility.Core.Tests;

/// <summary>
/// Giả lập console VConsole2 của CS2 trên loopback: nhận gói CMND, trả gói PRNT.
/// Cho phép chạy nguyên vòng đời của engine mà không cần mở game.
/// </summary>
internal sealed class FakeVConsoleServer : IAsyncDisposable
{
    /// <summary>
    /// Dòng đặc biệt trong respond: đóng kết nối hiện tại ngay sau các dòng trước đó —
    /// giả lập CS2 chớp socket VConsole (reject, chuyển map, khởi động lại...).
    /// </summary>
    public const string CloseConnection = "\0__CLOSE__";

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _accept;
    private readonly Func<string, int, IEnumerable<string>> _respond;

    private int _connectCount;

    /// <param name="respond">(lệnh nhận được, số lần connect tính cả lần này) → các dòng console trả về.</param>
    public FakeVConsoleServer(Func<string, int, IEnumerable<string>> respond)
    {
        _respond = respond;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accept = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public int Port { get; }

    /// <summary>Mọi lệnh console đã nhận, theo thứ tự.</summary>
    public ConcurrentQueue<string> Received { get; } = new();

    public int ConnectCount => Volatile.Read(ref _connectCount);

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        _listener.Stop();

        try
        {
            await _accept;
        }
        catch (Exception)
        {
            // Listener bị đóng — vòng accept kết thúc bằng exception là bình thường.
        }

        _cts.Dispose();
    }

    /// <summary>Đóng gói một dòng console thành khung PRNT y như game gửi.</summary>
    private static byte[] BuildPrint(string text)
    {
        var body = Encoding.UTF8.GetBytes(text);
        var total = VConsoleProtocol.HeaderSize + VConsoleProtocol.PrintPrefixSize + body.Length + 1;
        var packet = new byte[total];

        Encoding.ASCII.GetBytes("PRNT").CopyTo(packet, 0);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(8, 2), (ushort)total);
        body.CopyTo(packet, VConsoleProtocol.HeaderSize + VConsoleProtocol.PrintPrefixSize);

        return packet;
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var client = await _listener.AcceptTcpClientAsync(cancellationToken);
            _ = Task.Run(() => ServeAsync(client, cancellationToken), CancellationToken.None);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            var stream = client.GetStream();
            var header = new byte[VConsoleProtocol.HeaderSize];

            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    if (!await ReadExactAsync(stream, header, cancellationToken))
                    {
                        return;
                    }

                    var total = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(8, 2));
                    var payload = new byte[total - VConsoleProtocol.HeaderSize];
                    if (!await ReadExactAsync(stream, payload, cancellationToken))
                    {
                        return;
                    }

                    var command = Encoding.UTF8.GetString(payload).TrimEnd('\0');
                    Received.Enqueue(command);

                    var count = command.StartsWith("connect ", StringComparison.Ordinal)
                        ? Interlocked.Increment(ref _connectCount)
                        : ConnectCount;

                    foreach (var line in _respond(command, count))
                    {
                        if (line == CloseConnection)
                        {
                            return;   // using đóng client — engine sẽ phải kết nối lại
                        }

                        await stream.WriteAsync(BuildPrint(line + "\n"), cancellationToken);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException)
            {
                // Client ngắt kết nối.
            }
        }
    }

    private static async Task<bool> ReadExactAsync(
        NetworkStream stream,
        Memory<byte> buffer,
        CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[offset..], cancellationToken);
            if (read == 0)
            {
                return false;
            }

            offset += read;
        }

        return true;
    }
}
