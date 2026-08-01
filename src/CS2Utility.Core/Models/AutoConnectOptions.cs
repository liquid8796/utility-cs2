namespace CS2Utility.Core.Models;

/// <summary>Tham số cho một phiên tự động retry connect.</summary>
public sealed record AutoConnectOptions
{
    /// <summary>Server đích.</summary>
    public required ServerAddress Server { get; init; }

    /// <summary>Mật khẩu server, rỗng nếu không có.</summary>
    public string Password { get; init; } = string.Empty;

    public AutoConnectMode Mode { get; init; } = AutoConnectMode.Auto;

    /// <summary>Nghỉ bao lâu giữa hai lần gửi connect.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Chờ tối đa bao lâu cho một lần thử trước khi gửi lại connect.</summary>
    public TimeSpan AttemptTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Bao lâu gửi <c>status</c> một lần để kiểm tra đã vào được chưa.</summary>
    public TimeSpan ProbeInterval { get; init; } = TimeSpan.FromSeconds(12);

    /// <summary>Giới hạn số lần thử; 0 = không giới hạn.</summary>
    public int MaxAttempts { get; init; }

    /// <summary>Vào được rồi vẫn chạy tiếp; bị rớt thì tự retry lại.</summary>
    public bool StayConnected { get; init; }

    /// <summary>Kêu bíp khi vào được server.</summary>
    public bool BeepOnJoin { get; init; } = true;

    /// <summary>Chế độ steam: đẩy popup "Game Info" của Steam ra ngoài màn hình.</summary>
    public bool GuardSteamPopups { get; init; } = true;

    /// <summary>Đưa cả output console của CS2 vào nhật ký hiển thị.</summary>
    public bool IncludeGameOutput { get; init; }

    public int VConsolePort { get; init; } = 29000;

    public int NetconPort { get; init; } = 2121;

    /// <summary>Ghi đè đường dẫn console.log; null = tự dò.</summary>
    public string? ConsoleLogPath { get; init; }

    /// <summary>File log của phiên chạy; null = không ghi ra file.</summary>
    public string? SessionLogPath { get; init; }
}
