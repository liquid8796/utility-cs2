using System.Net.Sockets;
using System.Threading.Channels;

namespace CS2Utility.Core.Services.AutoConnect;

/// <summary>
/// Kênh VConsole2 (TCP 29000, launch option <c>-vconsole</c>) — cách sạch nhất trên
/// Windows: không popup, không cướp focus, không tiếng thông báo.
/// </summary>
internal sealed class VConsoleTransport(ChannelWriter<ConsoleSignal> sink) : SocketConsoleTransport(sink)
{
    public override string Name => "vconsole";

    protected override ReadOnlyMemory<byte> Encode(string command) => VConsoleProtocol.BuildCommand(command);

    protected override async Task ReadLoopAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var header = new byte[VConsoleProtocol.HeaderSize];

        while (!cancellationToken.IsCancellationRequested)
        {
            if (!await ReadExactAsync(stream, header, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            if (!VConsoleProtocol.TryReadHeader(header, out var type, out var payloadLength))
            {
                // Lệch khung tin — không thể tìm lại ranh giới gói, bỏ socket để kết nối lại.
                return;
            }

            var payload = payloadLength > 0 ? new byte[payloadLength] : [];
            if (payloadLength > 0 &&
                !await ReadExactAsync(stream, payload, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            if (type != "PRNT" || !VConsoleProtocol.TryReadPrintText(payload, out var text))
            {
                continue;
            }

            foreach (var line in text.Split('\n'))
            {
                Publish(line);
            }
        }
    }
}
