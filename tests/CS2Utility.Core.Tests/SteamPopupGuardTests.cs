using System.Diagnostics;
using CS2Utility.Core.Services.AutoConnect;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class SteamPopupMatcherTests
{
    private const string Server = "103.90.1.5:27015";
    private const string Host = "103.90.1.5";

    private static IntPtr H(int value) => new(value);

    [Theory]
    [InlineData("Game Info")]
    [InlineData("game info")]
    [InlineData("  Failure  ")]
    [InlineData("Steam - Error")]
    public void IsPopupTitle_KnownDialogTitles_AreMatched(string title) =>
        Assert.True(SteamPopupMatcher.IsPopupTitle(title, Server, Host));

    [Theory]
    [InlineData("Connecting to 103.90.1.5:27015")]
    [InlineData("103.90.1.5")]
    public void IsPopupTitle_TitleNamingTargetServer_IsMatched(string title) =>
        // Khớp theo địa chỉ server là cách duy nhất hoạt động với mọi ngôn ngữ giao diện Steam.
        Assert.True(SteamPopupMatcher.IsPopupTitle(title, Server, Host));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Steam")]
    [InlineData("Friends List")]
    [InlineData("Counter-Strike 2")]
    public void IsPopupTitle_UnrelatedWindows_AreNotMatched(string title) =>
        // Cửa sổ Steam người dùng tự mở không được đụng tới.
        Assert.False(SteamPopupMatcher.IsPopupTitle(title, Server, Host));

    [Fact]
    public void SelectTargets_PullsInOwnedModalChain()
    {
        // Modal lỗi là cửa sổ con của Game Info; nó lại có thể có con nữa. Bỏ sót một tầng
        // là còn đúng cái cửa sổ đó nằm lại trên màn hình.
        List<SteamWindow> windows =
        [
            new(H(1), "Game Info", IntPtr.Zero),
            new(H(2), string.Empty, H(1)),
            new(H(3), string.Empty, H(2)),
            new(H(9), "Friends List", IntPtr.Zero),
        ];

        var targets = SteamPopupMatcher.SelectTargets(windows, Server, Host, new HashSet<IntPtr>());

        Assert.Equal([H(1), H(2), H(3)], targets.OrderBy(h => (long)h));
    }

    [Fact]
    public void SelectTargets_UnrelatedWindows_AreLeftAlone()
    {
        List<SteamWindow> windows =
        [
            new(H(9), "Friends List", IntPtr.Zero),
            new(H(10), "Steam", IntPtr.Zero),
        ];

        Assert.Empty(SteamPopupMatcher.SelectTargets(windows, Server, Host, new HashSet<IntPtr>()));
    }

    [Fact]
    public void SelectTargets_ChildOfAlreadyHeldWindow_IsPickedUp()
    {
        // Cửa sổ chủ đã bị giữ từ vòng trước (nên không còn khớp tiêu đề nữa) — modal mới
        // mọc ra từ nó vẫn phải bị bắt.
        List<SteamWindow> windows = [new(H(2), string.Empty, H(1))];

        var targets = SteamPopupMatcher.SelectTargets(windows, Server, Host, new HashSet<IntPtr> { H(1) });

        Assert.Equal([H(2)], targets);
    }

    [Fact]
    public void SelectTargets_OwnerCycle_DoesNotHang()
    {
        // Dữ liệu cửa sổ lấy từ Win32 có thể lệch nhịp giữa hai lần đọc — vòng lặp lần theo
        // chuỗi owner không được phép quay vô tận.
        List<SteamWindow> windows =
        [
            new(H(1), "Game Info", H(2)),
            new(H(2), string.Empty, H(1)),
        ];

        var targets = SteamPopupMatcher.SelectTargets(windows, Server, Host, new HashSet<IntPtr>());

        Assert.Equal([H(1), H(2)], targets.OrderBy(h => (long)h));
    }
}

/// <summary>
/// Vòng đời của bộ chắn: nó chạy một luồng riêng có vòng lặp thông điệp Win32, nên thứ
/// nguy hiểm nhất là tắt không thoát được — treo luôn cả tool khi người dùng bấm Dừng.
/// </summary>
public sealed class SteamPopupGuardLifetimeTests
{
    private const string Server = "103.90.1.5:27015";
    private const string Host = "103.90.1.5";

    [Fact]
    public async Task Start_InstallsHookAndShutsDownPromptly()
    {
        var logs = new List<string>();
        var guard = SteamPopupGuard.Start(Server, Host, logs.Add, CancellationToken.None);

        await guard.Ready.WaitAsync(TimeSpan.FromSeconds(10));

        var clock = Stopwatch.StartNew();
        await guard.DisposeAsync();
        clock.Stop();

        Assert.True(
            clock.Elapsed < TimeSpan.FromSeconds(5),
            $"Tắt bộ chắn mất {clock.Elapsed.TotalSeconds:0.#}s — vòng lặp thông điệp không thoát.");
    }

    [Fact]
    public async Task Cancel_StopsGuardWithoutDispose()
    {
        // Huỷ từ token bên ngoài (người dùng bấm Dừng) cũng phải đánh thức được GetMessage.
        using var cts = new CancellationTokenSource();
        var guard = SteamPopupGuard.Start(Server, Host, _ => { }, cts.Token);
        await guard.Ready.WaitAsync(TimeSpan.FromSeconds(10));

        await cts.CancelAsync();

        var clock = Stopwatch.StartNew();
        await guard.DisposeAsync();
        clock.Stop();

        Assert.True(
            clock.Elapsed < TimeSpan.FromSeconds(5),
            $"Huỷ xong vẫn mất {clock.Elapsed.TotalSeconds:0.#}s mới tắt được.");
    }

    [Fact]
    public async Task Arm_BeforeAnyPopup_IsHarmless()
    {
        // Arm() chạy trên luồng khác luồng của bộ chắn; gọi khi chưa có popup nào phải
        // hoàn toàn vô hại và không được ném.
        var guard = SteamPopupGuard.Start(Server, Host, _ => { }, CancellationToken.None);
        await guard.Ready.WaitAsync(TimeSpan.FromSeconds(10));

        guard.Arm();
        guard.Arm();

        await Task.Delay(300);
        await guard.DisposeAsync();
    }
}
