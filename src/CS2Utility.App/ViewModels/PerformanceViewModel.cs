using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;
using CS2Utility.Services;

namespace CS2Utility.ViewModels;

/// <summary>
/// Tab tối ưu hiệu năng: preset đồ hoạ cho cs2_video.txt, autoexec.cfg,
/// launch options và các tinh chỉnh Windows.
/// </summary>
public partial class PerformanceViewModel : ObservableObject
{
    private const string PerfSectionId = "PERF";
    private const string Cs2NotFoundMessage =
        "Không tìm thấy CS2 trên máy. Sang tab Giới thiệu bấm 'Quét lại' sau khi cài game.";

    private readonly IVideoConfigService _videoConfig;
    private readonly IAutoexecService _autoexec;
    private readonly ISystemTweakService _systemTweaks;
    private readonly IClipboardService _clipboard;

    [ObservableProperty]
    private PerformancePreset _selectedPreset;

    [ObservableProperty]
    private bool _capFps = true;

    [ObservableProperty]
    private int _selectedFpsCap = 240;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LaunchOptionsText))]
    private bool _lowerResolution;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LaunchOptionsText))]
    private string _selectedResolution;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _lastOperationSucceeded = true;

    public PerformanceViewModel(
        Cs2Context context,
        IPresetProvider presetProvider,
        IVideoConfigService videoConfig,
        IAutoexecService autoexec,
        ISystemTweakService systemTweaks,
        IClipboardService clipboard)
    {
        Context = context;
        _videoConfig = videoConfig;
        _autoexec = autoexec;
        _systemTweaks = systemTweaks;
        _clipboard = clipboard;

        Presets = presetProvider.GetPresets();
        _selectedPreset = Presets[0];
        _selectedResolution = ResolutionOptions[0];
    }

    public Cs2Context Context { get; }

    public IReadOnlyList<PerformancePreset> Presets { get; }

    public IReadOnlyList<int> FpsCapOptions { get; } = [120, 144, 165, 200, 240, 300, 400];

    public IReadOnlyList<string> ResolutionOptions { get; } = ["1280 x 960", "1152 x 864", "1024 x 768"];

    public string LaunchOptionsText
    {
        get
        {
            var parts = new List<string> { "-high", "-fullscreen" };
            if (LowerResolution)
            {
                var (width, height) = ParseResolution(SelectedResolution);
                parts.Add($"-w {width}");
                parts.Add($"-h {height}");
            }

            return string.Join(' ', parts);
        }
    }

    [RelayCommand]
    private void ApplyVideoSettings()
    {
        if (Context.Installation is not { } install)
        {
            SetStatus(false, Cs2NotFoundMessage);
            return;
        }

        var settings = new Dictionary<string, string>(SelectedPreset.VideoSettings);
        if (LowerResolution)
        {
            var (width, height) = ParseResolution(SelectedResolution);
            settings["setting.defaultres"] = width.ToString();
            settings["setting.defaultresheight"] = height.ToString();
        }

        var result = _videoConfig.Apply(install.VideoConfigFiles, settings);
        SetStatus(result.Success, result.Message);
    }

    [RelayCommand]
    private void WriteAutoexec()
    {
        if (Context.Installation is not { } install)
        {
            SetStatus(false, Cs2NotFoundMessage);
            return;
        }

        var lines = new List<string>
        {
            $"fps_max {(CapFps ? SelectedFpsCap : 0)}",
            "fps_max_ui 120",
        };
        lines.AddRange(SelectedPreset.AutoexecLines);

        var result = _autoexec.WriteSection(install.AutoexecPath, PerfSectionId, lines);
        SetStatus(result.Success, result.Message);
    }

    [RelayCommand]
    private void CopyLaunchOptions()
    {
        var copied = _clipboard.TrySetText(LaunchOptionsText);
        SetStatus(copied, copied
            ? "Đã copy. Dán vào Steam → chuột phải CS2 → Properties → Launch Options."
            : "Không copy được vào clipboard, thử lại.");
    }

    [RelayCommand]
    private void ActivatePowerPlan()
    {
        var result = _systemTweaks.ActivateHighPerformancePowerPlan();
        SetStatus(result.Success, result.Message);
    }

    [RelayCommand]
    private void OpenGameModeSettings() => _systemTweaks.OpenWindowsSettings("ms-settings:gaming-gamemode");

    [RelayCommand]
    private void OpenGraphicsSettings() => _systemTweaks.OpenWindowsSettings("ms-settings:display-advancedgraphics");

    [RelayCommand]
    private void OpenCfgFolder()
    {
        if (Context.Installation is { } install)
        {
            _systemTweaks.OpenFolder(install.CfgFolder);
        }
    }

    private void SetStatus(bool succeeded, string message)
    {
        LastOperationSucceeded = succeeded;
        StatusMessage = message;
    }

    private static (int Width, int Height) ParseResolution(string value)
    {
        var parts = value.Split('x', StringSplitOptions.TrimEntries);
        return (int.Parse(parts[0]), int.Parse(parts[1]));
    }
}
