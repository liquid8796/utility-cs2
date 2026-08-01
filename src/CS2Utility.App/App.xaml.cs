using System.Windows;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Services;
using CS2Utility.Core.Services.AutoConnect;
using CS2Utility.Services;
using CS2Utility.ViewModels;
using CS2Utility.Views;
using Microsoft.Extensions.DependencyInjection;

namespace CS2Utility;

public partial class App : Application
{
    private ServiceProvider? _services;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(
                "Đã xảy ra lỗi không mong muốn:\n\n" + args.Exception.Message,
                "CS2 Utility",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };

        var services = new ServiceCollection();
        ConfigureServices(services);
        _services = services.BuildServiceProvider();

        var window = _services.GetRequiredService<MainWindow>();
        window.DataContext = _services.GetRequiredService<MainViewModel>();
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services?.Dispose();
        base.OnExit(e);
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // Core services
        services.AddSingleton<ICs2Locator, SteamCs2Locator>();
        services.AddSingleton<IAutoexecService, AutoexecService>();
        services.AddSingleton<IVideoConfigService, VideoConfigService>();
        services.AddSingleton<IPresetProvider, PresetProvider>();
        services.AddSingleton<ISystemTweakService, SystemTweakService>();
        services.AddSingleton<IBhopTrainingProvider, BhopTrainingProvider>();
        services.AddSingleton<IAutoConnectEngine, AutoConnectEngine>();

        // App services
        services.AddSingleton<IClipboardService, ClipboardService>();
        services.AddSingleton<IAppSettingsStore, JsonAppSettingsStore>();

        // ViewModels + shell
        services.AddSingleton<Cs2Context>();
        services.AddSingleton<PerformanceViewModel>();
        services.AddSingleton<BhopViewModel>();
        services.AddSingleton<AutoConnectViewModel>();
        services.AddSingleton<AboutViewModel>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();
    }
}
