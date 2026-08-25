using System.IO;
using System.Windows;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Services;
using CS2Utility.Core.Services.AutoConnect;
using CS2Utility.Core.Services.BunnyHop;
using CS2Utility.Services;
using CS2Utility.ViewModels;
using CS2Utility.Views;
using Microsoft.Extensions.DependencyInjection;

namespace CS2Utility;

public partial class App : Application
{
    private ServiceProvider? _services;
    private SingleInstanceGuard? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Chốt chặn TRƯỚC mọi thứ khác: bản thứ hai phải thoát trước khi kịp dựng DI hay
        // đụng vào settings.json, không thì hai bản cùng ghi đè cấu hình của nhau.
        _singleInstance = SingleInstanceGuard.TryAcquire();
        if (_singleInstance is null)
        {
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            var errorLogPath = TryWriteUnhandledError(args.Exception);
            MessageBox.Show(
                "Đã xảy ra lỗi không mong muốn:\n\n" + args.Exception.Message +
                (errorLogPath is null
                    ? string.Empty
                    : $"\n\nChi tiết đã lưu tại:\n{errorLogPath}"),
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

        // Người dùng mở app lần nữa: sự kiện tới từ thread nền nên phải quay về thread UI.
        _singleInstance.ActivationRequested += (_, _) => Dispatcher.InvokeAsync(window.BringToFront);
    }

    private static string? TryWriteUnhandledError(Exception exception)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogFolder);
            File.AppendAllText(
                AppPaths.UnhandledErrorLogFile,
                $"[{DateTimeOffset.Now:O}] UI dispatcher exception{Environment.NewLine}" +
                exception + Environment.NewLine + Environment.NewLine);
            return AppPaths.UnhandledErrorLogFile;
        }
        catch (Exception logException) when (logException is not OutOfMemoryException)
        {
            return null;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    /// <remarks>internal để test kiểm chứng được sơ đồ đăng ký dịch vụ.</remarks>
    internal static void ConfigureServices(IServiceCollection services)
    {
        // Core services
        services.AddSingleton<ICs2Locator, SteamCs2Locator>();
        services.AddSingleton<IAutoexecService, AutoexecService>();
        services.AddSingleton<IVideoConfigService, VideoConfigService>();
        services.AddSingleton<IPresetProvider, PresetProvider>();
        services.AddSingleton<ISystemTweakService, SystemTweakService>();
        services.AddSingleton<IAutoConnectEngine, AutoConnectEngine>();
        services.AddSingleton<IBunnyHopInputState, WindowsBunnyHopInputState>();
        services.AddSingleton<WindowsJumpInputSender>();
        services.AddSingleton<IJumpInputSender>(provider => provider.GetRequiredService<WindowsJumpInputSender>());
        services.AddSingleton<IMovementInputSender>(provider => provider.GetRequiredService<WindowsJumpInputSender>());
        services.AddSingleton<IStraightComboInputSender>(provider => provider.GetRequiredService<WindowsJumpInputSender>());
        services.AddSingleton<IMouseDeltaSource, WindowsRawMouseDeltaSource>();
        services.AddSingleton<IVisualLandingEstimator, WindowsGameMemoryLandingEstimator>();
        services.AddSingleton<IMapObstacleEstimator, WindowsMapObstacleEstimator>();
        services.AddSingleton<IBunnyHopEngine, BunnyHopEngine>();
        services.AddSingleton<IBunnyHopProfileEngine, BunnyHopProfileEngine>();

        // App services
        services.AddSingleton<IClipboardService, ClipboardService>();
        services.AddSingleton<IAppSettingsStore, JsonAppSettingsStore>();
        services.AddSingleton<IBunnyHopOverlayService, WindowsBunnyHopOverlayService>();

        // Một AppSettings dùng chung cho cả app. Nếu mỗi ViewModel tự Load() một bản
        // riêng thì bản nào Save() sau cùng sẽ ghi đè thay đổi của bản kia.
        services.AddSingleton(provider => provider.GetRequiredService<IAppSettingsStore>().Load());
        services.AddSingleton<TrayIcon>();

        // ViewModels + shell
        services.AddSingleton<Cs2Context>();
        services.AddSingleton<PerformanceViewModel>();
        services.AddSingleton<BunnyHopViewModel>();
        services.AddSingleton<AutoConnectViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<AboutViewModel>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();
    }
}
