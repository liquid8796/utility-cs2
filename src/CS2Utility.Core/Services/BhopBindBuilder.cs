using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services;

/// <summary>
/// Sinh các dòng bind nhảy bằng lệnh <c>bind</c> chính thức của CS2 — đúng cách
/// donk / s1mple thiết lập trong giải đấu: cuộn con lăn để "bắt" đúng khung hình
/// chạm đất.
/// </summary>
public static class BhopBindBuilder
{
    public static IReadOnlyList<string> Build(BhopConfig config)
    {
        var lines = new List<string>
        {
            "// Bind nhay kieu pro player (scroll de bat dung khung hinh cham dat)",
        };

        if (config.BindMouseWheelDown)
        {
            lines.Add("bind \"mwheeldown\" \"+jump\"");
        }

        if (config.BindMouseWheelUp)
        {
            lines.Add("bind \"mwheelup\" \"+jump\"");
        }

        if (config.KeepSpaceJump)
        {
            lines.Add("bind \"space\" \"+jump\"");
        }

        if (!string.IsNullOrWhiteSpace(config.ExtraJumpKey))
        {
            lines.Add($"bind \"{config.ExtraJumpKey.Trim().ToLowerInvariant()}\" \"+jump\"");
        }

        return lines;
    }
}
