using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Services.BunnyHop;
using CS2Utility.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CS2Utility.Tests;

/// <summary>
/// Sơ đồ DI. Chỉ phân giải những dịch vụ không cần cửa sổ — ViewModel và MainWindow cần
/// thread STA nên để dành cho lúc chạy thật.
/// </summary>
public sealed class ServiceRegistrationTests
{
    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        App.ConfigureServices(services);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void AppSettings_IsSharedAcrossEveryConsumer()
    {
        // Đây mới là chỗ chốt: nếu AppSettings không phải singleton thì mỗi ViewModel ôm một
        // bản chụp riêng, và bản nào Save() sau cùng sẽ xoá thay đổi của bản kia.
        using var provider = BuildProvider();

        var first = provider.GetRequiredService<AppSettings>();
        var second = provider.GetRequiredService<AppSettings>();

        Assert.Same(first, second);
    }

    [Fact]
    public void TrayIcon_IsSingletonAndOwnedByTheContainer()
    {
        // Container phải là chủ sở hữu: Dispose lúc thoát app chính là thứ gỡ icon khỏi khay,
        // không thì icon còn nằm lại tới khi người dùng vô tình rê chuột qua.
        using var provider = BuildProvider();

        var first = provider.GetRequiredService<TrayIcon>();
        var second = provider.GetRequiredService<TrayIcon>();

        Assert.Same(first, second);
        Assert.IsAssignableFrom<IDisposable>(first);
    }

    [Fact]
    public void BunnyHopKeyboardSenders_ShareOneOwnedInstance()
    {
        using var provider = BuildProvider();

        var jump = provider.GetRequiredService<IJumpInputSender>();
        var movement = provider.GetRequiredService<IMovementInputSender>();
        var straightCombo = provider.GetRequiredService<IStraightComboInputSender>();

        Assert.Same(jump, movement);
        Assert.Same(jump, straightCombo);
        Assert.IsType<WindowsJumpInputSender>(jump);
    }

    [Fact]
    public void RawMouseSource_IsSingletonAndDisposable()
    {
        using var provider = BuildProvider();

        var first = provider.GetRequiredService<IMouseDeltaSource>();
        var second = provider.GetRequiredService<IMouseDeltaSource>();

        Assert.Same(first, second);
        Assert.IsAssignableFrom<IDisposable>(first);
        Assert.False(first.IsHealthy);
    }

    [Fact]
    public void LandingEstimator_IsReadOnlyMemorySingletonAndDisposable()
    {
        using var provider = BuildProvider();

        var first = provider.GetRequiredService<IVisualLandingEstimator>();
        var second = provider.GetRequiredService<IVisualLandingEstimator>();

        Assert.Same(first, second);
        Assert.IsType<WindowsGameMemoryLandingEstimator>(first);
        Assert.IsAssignableFrom<IDisposable>(first);
    }

    [Fact]
    public void MapObstacleEstimator_IsReadOnlySingletonAndDisposable()
    {
        using var provider = BuildProvider();

        var first = provider.GetRequiredService<IMapObstacleEstimator>();
        var second = provider.GetRequiredService<IMapObstacleEstimator>();

        Assert.Same(first, second);
        Assert.IsType<WindowsMapObstacleEstimator>(first);
        Assert.IsAssignableFrom<IDisposable>(first);
    }

    [Fact]
    public void BunnyHopOverlay_IsSingletonAndOwnedByTheContainer()
    {
        using var provider = BuildProvider();

        var first = provider.GetRequiredService<IBunnyHopOverlayService>();
        var second = provider.GetRequiredService<IBunnyHopOverlayService>();

        Assert.Same(first, second);
        Assert.IsType<WindowsBunnyHopOverlayService>(first);
        Assert.IsAssignableFrom<IDisposable>(first);
    }
}
