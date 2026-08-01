namespace CS2Utility.Core.Models;

/// <summary>
/// Các đường dẫn quan trọng của bản cài CS2 được phát hiện trên máy.
/// </summary>
public sealed record Cs2Installation
{
    /// <summary>Thư mục gốc của Steam (ví dụ: C:\Program Files (x86)\Steam).</summary>
    public required string SteamRoot { get; init; }

    /// <summary>Thư mục gốc của game (…\steamapps\common\Counter-Strike Global Offensive).</summary>
    public required string GameRoot { get; init; }

    /// <summary>Thư mục cfg nơi chứa autoexec.cfg (…\game\csgo\cfg).</summary>
    public required string CfgFolder { get; init; }

    /// <summary>
    /// Danh sách file cs2_video.txt của từng tài khoản Steam trên máy
    /// (…\userdata\&lt;accountid&gt;\730\local\cfg\cs2_video.txt).
    /// </summary>
    public required IReadOnlyList<string> VideoConfigFiles { get; init; }

    public string AutoexecPath => Path.Combine(CfgFolder, "autoexec.cfg");

    /// <summary>File console.log do launch option <c>-condebug</c> sinh ra (…\game\csgo\console.log).</summary>
    public string ConsoleLogPath => Path.Combine(GameRoot, "game", "csgo", "console.log");
}
