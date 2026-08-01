using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CS2Utility.Core.Abstractions;

namespace CS2Utility.ViewModels;

public partial class AboutViewModel : ObservableObject
{
    private readonly ISystemTweakService _systemTweaks;

    public AboutViewModel(Cs2Context context, ISystemTweakService systemTweaks)
    {
        Context = context;
        _systemTweaks = systemTweaks;
        Version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
    }

    public Cs2Context Context { get; }

    public string Version { get; }

    [RelayCommand]
    private void OpenCfgFolder()
    {
        if (Context.Installation is { } install)
        {
            _systemTweaks.OpenFolder(install.CfgFolder);
        }
    }
}
