using System.Diagnostics.CodeAnalysis;
using System.Net;

namespace CS2Utility.Core.Models;

/// <summary>
/// Địa chỉ server CS2 đã được kiểm tra hợp lệ (host + port).
/// Chấp nhận cả dạng người dùng hay dán: <c>connect 1.2.3.4:27015</c>,
/// <c>steam://connect/1.2.3.4:27015</c> hoặc chỉ mỗi IP.
/// </summary>
public sealed record ServerAddress(string Host, int Port)
{
    /// <summary>Port mặc định của server CS2 khi người dùng không gõ.</summary>
    public const int DefaultPort = 27015;

    private const string SteamPrefix = "steam://connect/";
    private const string ConnectPrefix = "connect ";

    public override string ToString() => $"{Host}:{Port}";

    /// <summary>Phân tích chuỗi người dùng nhập. Trả về false kèm thông điệp tiếng Việt nếu sai.</summary>
    public static bool TryParse(
        string? raw,
        [NotNullWhen(true)] out ServerAddress? address,
        out string error)
    {
        address = null;
        error = string.Empty;

        var text = (raw ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            error = "Nhập địa chỉ server, ví dụ 103.90.1.5:27015";
            return false;
        }

        if (text.StartsWith(SteamPrefix, StringComparison.OrdinalIgnoreCase))
        {
            text = text[SteamPrefix.Length..];
        }
        else if (text.StartsWith(ConnectPrefix, StringComparison.OrdinalIgnoreCase))
        {
            text = text[ConnectPrefix.Length..];
        }

        // steam://connect/<ip>/<password> — chỉ lấy phần địa chỉ.
        var slash = text.IndexOf('/');
        if (slash >= 0)
        {
            text = text[..slash];
        }

        text = text.Trim();
        var host = text;
        var port = DefaultPort;

        var colon = text.LastIndexOf(':');
        if (colon >= 0)
        {
            host = text[..colon];
            var portText = text[(colon + 1)..];
            if (!int.TryParse(portText, out port) || port is < 1 or > 65535)
            {
                error = $"Port '{portText}' không hợp lệ (phải là số 1–65535).";
                return false;
            }
        }

        host = host.Trim();
        if (host.Length == 0)
        {
            error = "Thiếu địa chỉ IP hoặc tên miền của server.";
            return false;
        }

        if (!IsValidHost(host))
        {
            error = $"Địa chỉ '{host}' không hợp lệ — dùng IP (103.90.1.5) hoặc tên miền.";
            return false;
        }

        address = new ServerAddress(host, port);
        return true;
    }

    private static bool IsValidHost(string host)
    {
        if (IPAddress.TryParse(host, out _))
        {
            return true;
        }

        // Tên miền: nhãn chỉ gồm chữ/số/gạch ngang, không bắt đầu hay kết thúc bằng gạch.
        if (host.Length > 253 || !host.Contains('.'))
        {
            return false;
        }

        foreach (var label in host.Split('.'))
        {
            if (label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-')
            {
                return false;
            }

            foreach (var c in label)
            {
                if (!char.IsAsciiLetterOrDigit(c) && c != '-')
                {
                    return false;
                }
            }
        }

        return true;
    }
}
