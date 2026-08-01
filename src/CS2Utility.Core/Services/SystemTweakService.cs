using System.Diagnostics;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services;

public sealed class SystemTweakService : ISystemTweakService
{
    // GUID power plan chuẩn của Windows.
    private const string UltimatePerformanceGuid = "e9a42b02-d5df-448d-aa00-03f14749eb61";
    private const string HighPerformanceGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    public OperationResult ActivateHighPerformancePowerPlan()
    {
        if (TrySetActivePowerScheme(UltimatePerformanceGuid))
        {
            return OperationResult.Ok("Đã kích hoạt power plan Ultimate Performance.");
        }

        if (TrySetActivePowerScheme(HighPerformanceGuid))
        {
            return OperationResult.Ok("Đã kích hoạt power plan High Performance.");
        }

        return OperationResult.Fail(
            "Không đổi được power plan. Máy có thể đang bị chính sách quản lý — thử chạy tool bằng quyền Administrator.");
    }

    public void OpenWindowsSettings(string settingsUri) =>
        Process.Start(new ProcessStartInfo(settingsUri) { UseShellExecute = true });

    public void OpenFolder(string path)
    {
        if (Directory.Exists(path))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
    }

    private static bool TrySetActivePowerScheme(string schemeGuid)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("powercfg", $"/setactive {schemeGuid}")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
            });

            if (process is null)
            {
                return false;
            }

            process.WaitForExit(5000);
            return process.HasExited && process.ExitCode == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
