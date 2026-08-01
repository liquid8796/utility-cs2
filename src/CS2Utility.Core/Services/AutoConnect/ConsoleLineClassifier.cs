namespace CS2Utility.Core.Services.AutoConnect;

/// <summary>Ý nghĩa của một dòng console CS2 đối với việc retry connect.</summary>
public enum ConsoleLineKind
{
    /// <summary>Không liên quan.</summary>
    Other,

    /// <summary>Đang tải map / tải nội dung — nới thêm thời gian chờ.</summary>
    Progress,

    /// <summary>Server báo đầy.</summary>
    ServerFull,

    /// <summary>Lỗi kết nối khác (timeout, bị từ chối, sai mật khẩu…).</summary>
    Failure,

    /// <summary>Đã vào được server.</summary>
    Success,
}

/// <summary>
/// Đọc ý nghĩa của từng dòng console CS2. Toàn bộ mẫu khớp theo kiểu "chứa chuỗi con",
/// không phân biệt hoa thường — server mỗi nơi trả lời một kiểu nên khớp lỏng là cố ý.
/// </summary>
public static class ConsoleLineClassifier
{
    /// <summary>Server báo hết chỗ.</summary>
    private static readonly string[] FullPatterns =
    [
        "server is full",
        "serverfull",       // NETWORK_DISCONNECT_SERVERFULL / RejectServerFull
        "server_full",
        "server full",
    ];

    /// <summary>Đã vào được server.</summary>
    private static readonly string[] SuccessPatterns =
    [
        "signonstate_full",
        "signonstate full",
        "clientfullconnect",
        "client fully connected",
        "fully connected",
        "> csgo_game_ui_state_ingame",
    ];

    /// <summary>Lỗi kết nối khác — cũng retry.</summary>
    private static readonly string[] FailPatterns =
    [
        "connection failed",
        "failed after",             // "Connection failed after N retries."
        "connection timed out",
        "timed out",
        "connection refused",
        "unable to connect",
        "bad password",
        "banned",
        "rejected",
        "reject",                   // RejectConnection: ...
        "network_disconnect",       // NETWORK_DISCONNECT_* (mọi lý do rớt)
        "networkdisconnect",
        "disconnected from server",
    ];

    /// <summary>Đang kết nối / tải map — chưa kết luận gì, chỉ nới deadline.</summary>
    private static readonly string[] ProgressPatterns =
    [
        "connecting to",
        "connected to",
        "downloading",
        "loading",
        "spawngroup",
        "host_activate",
        "host activate",
        "precache",
        "signonstate",
        "sending client info",
        "csgo_game_ui_state_loadingscreen",
    ];

    public static ConsoleLineKind Classify(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return ConsoleLineKind.Other;
        }

        // Thứ tự quan trọng: "server is full" cũng khớp mẫu fail chung chung,
        // còn "signonstate_full" phải thắng "signonstate" của nhóm progress.
        if (ContainsAny(line, FullPatterns))
        {
            return ConsoleLineKind.ServerFull;
        }

        if (ContainsAny(line, SuccessPatterns))
        {
            return ConsoleLineKind.Success;
        }

        if (ContainsAny(line, FailPatterns))
        {
            return ConsoleLineKind.Failure;
        }

        return ContainsAny(line, ProgressPatterns) ? ConsoleLineKind.Progress : ConsoleLineKind.Other;
    }

    /// <summary>
    /// Các dấu hiệu chỉ xuất hiện khi thật sự đang vào một server: tải map, precache,
    /// bắt tay signon… Console CS2 ở menu cũng liên tục in ra dòng khớp
    /// <see cref="ProgressPatterns"/> ("loading", "connected to" của Steam), nên chỉ
    /// nhóm hẹp này mới đủ tin cậy để gia hạn thời gian chờ.
    /// </summary>
    private static readonly string[] StrongProgressPatterns =
    [
        "downloading",
        "spawngroup",
        "host_activate",
        "host activate",
        "precache",
        "signonstate",
        "sending client info",
        "csgo_game_ui_state_loadingscreen",
    ];

    /// <summary>
    /// Dòng này có đáng để gia hạn thời gian chờ của lượt thử không? Chỉ đúng khi nó
    /// nhắc tới đúng server đang nhắm, hoặc là dấu hiệu tải map không thể nhầm với
    /// tiếng ồn ở menu.
    /// </summary>
    public static bool IsConnectionProgress(string line, string host) =>
        line.Contains(host, StringComparison.OrdinalIgnoreCase) || ContainsAny(line, StrongProgressPatterns);

    /// <summary>
    /// Output của <c>status</c> có chứa IP server (và không phải dòng "Connecting to…")
    /// nghĩa là ta đang ở trong server — cách nhận biết không phụ thuộc câu chữ của game.
    /// </summary>
    public static bool LooksLikeInsideServer(IEnumerable<string> statusLines, string host)
    {
        foreach (var line in statusLines)
        {
            if (!line.Contains(host, StringComparison.Ordinal))
            {
                continue;
            }

            // Loại các dòng nhắc tới server nhưng là tin xấu: "Connecting to …",
            // "RejectConnection: … SERVERFULL", "Disconnect: …" (đều chứa "connect"),
            // và mọi dòng phân loại ra lỗi/đầy chỗ.
            if (line.Contains("connect", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (Classify(line) is ConsoleLineKind.ServerFull or ConsoleLineKind.Failure)
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private static bool ContainsAny(string line, string[] patterns)
    {
        foreach (var pattern in patterns)
        {
            if (line.Contains(pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
