using System.Text.RegularExpressions;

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
public static partial class ConsoleLineClassifier
{
    /// <summary>Server báo hết chỗ.</summary>
    private static readonly string[] FullPatterns =
    [
        "server is full",
        "serverfull",       // NETWORK_DISCONNECT_SERVERFULL / RejectServerFull
        "server_full",
        "server full",
    ];

    /// <summary>
    /// Trạng thái signon đầy đủ. Tách khỏi <see cref="SuccessPatterns"/> vì nó có HƯỚNG:
    /// xem <see cref="ReachedSignonFull"/>.
    /// </summary>
    private static readonly string[] SignonFullPatterns =
    [
        "signonstate_full",
        "signonstate full",
    ];

    /// <summary>Đã vào được server.</summary>
    private static readonly string[] SuccessPatterns =
    [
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

    /// <summary>
    /// Dấu vết của phiên NỘI BỘ: listen server chạy map nền ở menu, việc engine tự tháo
    /// phiên cũ mỗi khi nhận lệnh <c>connect</c>, và lúc game quay về menu sau khi bị từ chối.
    /// </summary>
    private static readonly string[] LocalSessionPatterns =
    [
        "loopback",         // socket / NetChan của listen server nội bộ
        "loopdeactivate",   // NETWORK_DISCONNECT_LOOPDEACTIVATE — do chính lệnh connect gây ra
        "unload",           // PostSpawnGroupUnload… — THÁO map cũ, đừng lẫn với tải map mới
        "activate: idle",   // "Host activate: Idle (levelload)" — quay về menu, hết chuyện
    ];

    /// <summary>
    /// Nhãn phân loại mà console CS2 gắn cho các dòng của listen server nội bộ. Khi mình
    /// là client đi kết nối ra ngoài, không sự kiện nào của server từ xa được in dưới
    /// những nhãn này — chúng luôn nói về máy mình.
    /// </summary>
    private static readonly string[] LocalSessionPrefixes =
    [
        "[Server]",
        "[Host]",
    ];

    /// <summary>Mũi tên chuyển trạng thái của console CS2: <c>A -&gt; B</c>.</summary>
    private const string StateArrow = "->";

    /// <summary>
    /// Góc nhìn của listen server nội bộ về một client trong slot của nó:
    /// <c>Client 0 'WhosYourDaddy' signon state …</c>. Dòng signon của CHÍNH mình khi
    /// làm client mang nhãn <c>CL:</c> chứ không có dạng này.
    /// </summary>
    [GeneratedRegex(@"\bClient\s+\d+\s+'[^']*'\s+signon\s+state\b", RegexOptions.IgnoreCase)]
    private static partial Regex ServerSideSignonRegex();

    /// <summary>
    /// Dòng này chỉ nói về phiên nội bộ chứ không phải về server đang nhắm? Mỗi lệnh
    /// <c>connect</c> đều khiến CS2 tháo phiên đang chạy trước đã, và tràng dòng tháo phiên
    /// đó khớp cả mẫu thành công (<c>SIGNONSTATE_FULL</c>) lẫn mẫu thất bại
    /// (<c>NETWORK_DISCONNECT_*</c>) — trong khi client còn chưa gửi gói nào tới server.
    /// </summary>
    private static bool IsLocalSessionNoise(string line)
    {
        if (ContainsAny(line, LocalSessionPatterns))
        {
            return true;
        }

        var text = line.AsSpan().TrimStart();
        foreach (var prefix in LocalSessionPrefixes)
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        // Regex đắt hơn nên để cuối: Classify chạy trên MỌI dòng console.
        return ServerSideSignonRegex().IsMatch(line);
    }

    /// <summary>
    /// Dòng này báo VÀO trạng thái signon đầy đủ, chứ không phải RỜI khỏi nó? CS2 in
    /// <c>SIGNONSTATE_FULL -&gt; SIGNONSTATE_NONE</c> lúc rời phiên — khớp chuỗi con thô sẽ
    /// đọc nhầm đúng khoảnh khắc rời server thành khoảnh khắc vào server.
    /// </summary>
    private static bool ReachedSignonFull(string line)
    {
        var arrow = line.LastIndexOf(StateArrow, StringComparison.Ordinal);
        var destination = arrow >= 0 ? line[(arrow + StateArrow.Length)..] : line;
        return ContainsAny(destination, SignonFullPatterns);
    }

    public static ConsoleLineKind Classify(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return ConsoleLineKind.Other;
        }

        // Thứ tự quan trọng:
        //  1. "server đầy" là kết luận rõ ràng nhất — không để bộ lọc nào nuốt mất nó.
        //  2. Tiếng ồn của phiên nội bộ phải bị loại TRƯỚC các mẫu còn lại, vì nó khớp cả
        //     mẫu thành công lẫn mẫu thất bại.
        //  3. "signonstate_full" phải thắng "signonstate" của nhóm progress.
        if (ContainsAny(line, FullPatterns))
        {
            return ConsoleLineKind.ServerFull;
        }

        if (IsLocalSessionNoise(line))
        {
            return ConsoleLineKind.Other;
        }

        if (ReachedSignonFull(line) || ContainsAny(line, SuccessPatterns))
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
        "signonstate_",     // SIGNONSTATE_PRESPAWN… — riêng nhãn "[SignonState]" thì không
        "sending client info",
        "csgo_game_ui_state_loadingscreen",
    ];

    /// <summary>
    /// Dòng này có đáng để gia hạn thời gian chờ của lượt thử không? Chỉ đúng khi nó
    /// nhắc tới đúng server đang nhắm, hoặc là dấu hiệu tải map không thể nhầm với
    /// tiếng ồn ở menu — và không phải chuyện riêng của phiên nội bộ.
    /// </summary>
    public static bool IsConnectionProgress(string line, string host) =>
        !IsLocalSessionNoise(line) &&
        (line.Contains(host, StringComparison.OrdinalIgnoreCase) || ContainsAny(line, StrongProgressPatterns));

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

            // Khớp thẳng mẫu tin xấu chứ không qua Classify: một dòng đã nhắc đích danh
            // server đang nhắm thì không phải tiếng ồn của phiên nội bộ, nên bộ lọc trong
            // Classify không được phép làm nhẹ tay ở đây.
            if (IsBadNews(line))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    /// <summary>Dòng báo server đầy hoặc báo lỗi kết nối, không cần biết ngữ cảnh.</summary>
    private static bool IsBadNews(string line) =>
        ContainsAny(line, FullPatterns) || ContainsAny(line, FailPatterns);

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
