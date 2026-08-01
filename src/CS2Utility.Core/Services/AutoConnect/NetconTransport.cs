using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

namespace CS2Utility.Core.Services.AutoConnect;

/// <summary>
/// Kênh text thuần từ launch option <c>-netconport</c>. CS2 trên Windows không mở
/// cổng này (chỉ Linux / Workshop Tools) nên chỉ dùng làm phương án dự phòng.
/// </summary>
internal sealed class NetconTransport(ChannelWriter<ConsoleSignal> sink) : SocketConsoleTransport(sink)
{
    private const int BufferSize = 4096;

    public override string Name => "netcon";

    protected override ReadOnlyMemory<byte> Encode(string command) => Encoding.UTF8.GetBytes(command + "\n");

    protected override async Task ReadLoopAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[BufferSize];
        var pending = new StringBuilder();

        while (!cancellationToken.IsCancellationRequested)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return;
            }

            pending.Append(Encoding.UTF8.GetString(buffer, 0, read));

            int newline;
            while ((newline = IndexOfNewline(pending)) >= 0)
            {
                Publish(pending.ToString(0, newline));
                pending.Remove(0, newline + 1);
            }
        }
    }

    private static int IndexOfNewline(StringBuilder builder)
    {
        for (var i = 0; i < builder.Length; i++)
        {
            if (builder[i] == '\n')
            {
                return i;
            }
        }

        return -1;
    }
}
