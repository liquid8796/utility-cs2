using System.Text.RegularExpressions;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;
using Microsoft.Win32;

namespace CS2Utility.Core.Services;

/// <summary>
/// Tìm CS2 bằng cách đọc đường dẫn Steam từ registry rồi quét toàn bộ
/// thư viện game trong libraryfolders.vdf (hỗ trợ cài game ở ổ đĩa khác).
/// </summary>
public sealed partial class SteamCs2Locator : ICs2Locator
{
    private const string GameFolderName = "Counter-Strike Global Offensive";

    public Cs2Installation? Locate()
    {
        var steamRoot = FindSteamRoot();
        if (steamRoot is null)
        {
            return null;
        }

        var gameRoot = FindGameRoot(steamRoot);
        if (gameRoot is null)
        {
            return null;
        }

        var cfgFolder = Path.Combine(gameRoot, "game", "csgo", "cfg");
        if (!Directory.Exists(cfgFolder))
        {
            return null;
        }

        return new Cs2Installation
        {
            SteamRoot = steamRoot,
            GameRoot = gameRoot,
            CfgFolder = cfgFolder,
            VideoConfigFiles = FindVideoConfigFiles(steamRoot),
        };
    }

    private static string? FindSteamRoot()
    {
        // HKCU trước (per-user, đáng tin nhất), HKLM làm fallback.
        var candidates = new[]
        {
            ReadRegistryString(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
            ReadRegistryString(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
            ReadRegistryString(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"),
        };

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            var fullPath = Path.GetFullPath(candidate.Replace('/', '\\'));
            if (Directory.Exists(fullPath))
            {
                return fullPath;
            }
        }

        return null;
    }

    private static string? ReadRegistryString(RegistryKey hive, string subKey, string valueName)
    {
        try
        {
            using var key = hive.OpenSubKey(subKey);
            return key?.GetValue(valueName) as string;
        }
        catch (Exception)
        {
            // Không có quyền đọc registry — bỏ qua, thử nguồn khác.
            return null;
        }
    }

    private static string? FindGameRoot(string steamRoot)
    {
        foreach (var libraryRoot in EnumerateLibraryRoots(steamRoot))
        {
            var candidate = Path.Combine(libraryRoot, "steamapps", "common", GameFolderName);
            if (Directory.Exists(Path.Combine(candidate, "game", "csgo")))
            {
                return candidate;
            }
        }

        return null;
    }

    private static IEnumerable<string> EnumerateLibraryRoots(string steamRoot)
    {
        yield return steamRoot;

        var vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdfPath))
        {
            yield break;
        }

        string vdfContent;
        try
        {
            vdfContent = File.ReadAllText(vdfPath);
        }
        catch (IOException)
        {
            yield break;
        }

        foreach (Match match in LibraryPathRegex().Matches(vdfContent))
        {
            var path = match.Groups[1].Value.Replace(@"\\", @"\");
            if (Directory.Exists(path))
            {
                yield return path;
            }
        }
    }

    private static IReadOnlyList<string> FindVideoConfigFiles(string steamRoot)
    {
        var result = new List<string>();
        var userdataFolder = Path.Combine(steamRoot, "userdata");
        if (!Directory.Exists(userdataFolder))
        {
            return result;
        }

        foreach (var userFolder in Directory.EnumerateDirectories(userdataFolder))
        {
            var videoConfig = Path.Combine(userFolder, "730", "local", "cfg", "cs2_video.txt");
            if (File.Exists(videoConfig))
            {
                result.Add(videoConfig);
            }
        }

        return result;
    }

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"")]
    private static partial Regex LibraryPathRegex();
}
