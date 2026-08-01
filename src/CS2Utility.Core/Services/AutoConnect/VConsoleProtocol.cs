using System.Buffers.Binary;
using System.Text;

namespace CS2Utility.Core.Services.AutoConnect;

/// <summary>
/// Giao thức VConsole2 — kênh console chính chủ mà CS2 mở ở TCP 29000 khi chạy
/// với launch option <c>-vconsole</c>. Chỉ đọc/ghi socket, không đụng tới tiến trình game.
///
/// Khung tin: 12 byte header (4 byte loại + 4 byte cờ + 2 byte tổng độ dài BE + 2 byte đệm)
/// rồi tới payload. Gói <c>PRNT</c> có 28 byte metadata trước phần text kết thúc bằng NUL.
/// </summary>
public static class VConsoleProtocol
{
    public const int HeaderSize = 12;

    /// <summary>Số byte metadata đứng trước phần text trong payload của gói PRNT.</summary>
    public const int PrintPrefixSize = 28;

    private static readonly byte[] CommandTag = "CMND"u8.ToArray();
    private static readonly byte[] CommandFlags = [0x00, 0xD2, 0x00, 0x00];

    /// <summary>Đóng gói một lệnh console thành gói CMND.</summary>
    public static byte[] BuildCommand(string command)
    {
        ArgumentNullException.ThrowIfNull(command);

        var body = Encoding.UTF8.GetBytes(command);
        var total = HeaderSize + body.Length + 1;   // + NUL kết thúc
        var packet = new byte[total];

        CommandTag.CopyTo(packet, 0);
        CommandFlags.CopyTo(packet, 4);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(8, 2), (ushort)total);
        // packet[10..12] để 0
        body.CopyTo(packet, HeaderSize);
        packet[^1] = 0;

        return packet;
    }

    /// <summary>
    /// Đọc header. Trả về false khi khung tin lệch nhịp — lúc đó phải bỏ socket
    /// và kết nối lại, vì không còn cách nào tìm lại ranh giới gói.
    /// </summary>
    public static bool TryReadHeader(ReadOnlySpan<byte> header, out string type, out int payloadLength)
    {
        type = string.Empty;
        payloadLength = 0;

        if (header.Length < HeaderSize)
        {
            return false;
        }

        foreach (var b in header[..4])
        {
            if (!char.IsAsciiLetter((char)b))
            {
                return false;
            }
        }

        var total = BinaryPrimitives.ReadUInt16BigEndian(header.Slice(8, 2));
        if (total < HeaderSize)
        {
            return false;
        }

        type = Encoding.ASCII.GetString(header[..4]);
        payloadLength = total - HeaderSize;
        return true;
    }

    /// <summary>Lấy phần text của gói PRNT (bỏ metadata, cắt ở NUL đầu tiên).</summary>
    public static bool TryReadPrintText(ReadOnlySpan<byte> payload, out string text)
    {
        text = string.Empty;
        if (payload.Length <= PrintPrefixSize)
        {
            return false;
        }

        var body = payload[PrintPrefixSize..];
        var nul = body.IndexOf((byte)0);
        if (nul >= 0)
        {
            body = body[..nul];
        }

        text = Encoding.UTF8.GetString(body);
        return true;
    }
}
