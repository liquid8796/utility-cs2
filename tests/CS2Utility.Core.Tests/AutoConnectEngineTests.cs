using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;
using CS2Utility.Core.Services.AutoConnect;
using Xunit;

namespace CS2Utility.Core.Tests;

/// <summary>
/// Chạy engine thật qua một VConsole server giả trên loopback — kiểm tra trọn vòng
/// đời: bắt tay console → gửi connect → nhận "server đầy" → thử lại → vào được.
/// </summary>
public sealed class AutoConnectEngineTests
{
    // TEST-NET-3 (RFC 5737): không bao giờ trỏ tới máy thật.
    private const string TestHost = "203.0.113.7";

    /// <summary>Locator rỗng: máy test không có CS2, engine phải xoay xở được.</summary>
    private sealed class NoCs2Locator : ICs2Locator
    {
        public Cs2Installation? Locate() => null;
    }

    private static AutoConnectOptions OptionsFor(int port) => new()
    {
        Server = new ServerAddress(TestHost, 27015),
        Mode = AutoConnectMode.VConsole,
        VConsolePort = port,
        RetryDelay = TimeSpan.FromMilliseconds(50),
        AttemptTimeout = TimeSpan.FromSeconds(20),
        ProbeInterval = TimeSpan.FromSeconds(30),
        BeepOnJoin = false,
        SessionLogPath = null,
    };

    private static (IProgress<AutoConnectUpdate> Progress, List<AutoConnectUpdate> Updates) Recorder()
    {
        var updates = new List<AutoConnectUpdate>();
        var gate = new Lock();
        var progress = new SynchronousProgress(update =>
        {
            lock (gate)
            {
                updates.Add(update);
            }
        });

        return (progress, updates);
    }

    /// <summary>Progress không cần SynchronizationContext — test chạy trên thread pool.</summary>
    private sealed class SynchronousProgress(Action<AutoConnectUpdate> handler) : IProgress<AutoConnectUpdate>
    {
        public void Report(AutoConnectUpdate value) => handler(value);
    }

    [Fact]
    public async Task RunAsync_ServerFullThenFree_RetriesAndJoins()
    {
        await using var server = new FakeVConsoleServer((command, connectCount) => command switch
        {
            // Lần đầu server báo đầy, lần sau cho vào.
            _ when command.StartsWith("connect ", StringComparison.Ordinal) && connectCount == 1 =>
                ["Connecting to " + TestHost + ":27015...", "Disconnect: NETWORK_DISCONNECT_SERVERFULL"],
            _ when command.StartsWith("connect ", StringComparison.Ordinal) =>
                ["Connecting to " + TestHost + ":27015...", "SignonState_Full"],
            "status" => ["hostname: fake", "players : 0 humans"],
            _ when command.StartsWith("echo ", StringComparison.Ordinal) => [command[5..]],
            _ => [],
        });

        var (progress, updates) = Recorder();
        var engine = new AutoConnectEngine(new NoCs2Locator());

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var outcome = await engine.RunAsync(OptionsFor(server.Port), progress, cts.Token);

        Assert.Equal(AutoConnectOutcome.Joined, outcome);
        Assert.Equal(2, server.ConnectCount);
        Assert.Contains(updates, u => u.Phase == AutoConnectPhase.Waiting);
        Assert.Contains(updates, u => u.Phase == AutoConnectPhase.Joined);
        Assert.Contains(updates, u => u.Entry?.Text.Contains("ĐẦY", StringComparison.Ordinal) == true);
        Assert.Contains(updates, u => u.Transport == "vconsole");
    }

    [Fact]
    public async Task RunAsync_AlreadyInsideServer_JoinsWithoutSendingConnect()
    {
        await using var server = new FakeVConsoleServer((command, _) => command switch
        {
            // Output của `status` có IP server ⇒ đã ở trong server.
            "status" => ["hostname: fake", "udp/ip  : " + TestHost + ":27015"],
            _ when command.StartsWith("echo ", StringComparison.Ordinal) => [command[5..]],
            _ => [],
        });

        var (progress, _) = Recorder();
        var engine = new AutoConnectEngine(new NoCs2Locator());

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var outcome = await engine.RunAsync(OptionsFor(server.Port), progress, cts.Token);

        Assert.Equal(AutoConnectOutcome.Joined, outcome);
        Assert.Equal(0, server.ConnectCount);
    }

    [Fact]
    public async Task RunAsync_MaxAttempts_StopsAfterLimit()
    {
        await using var server = new FakeVConsoleServer((command, _) => command switch
        {
            _ when command.StartsWith("connect ", StringComparison.Ordinal) => ["Server is full."],
            "status" => ["hostname: fake"],
            _ when command.StartsWith("echo ", StringComparison.Ordinal) => [command[5..]],
            _ => [],
        });

        var (progress, _) = Recorder();
        var engine = new AutoConnectEngine(new NoCs2Locator());
        var options = OptionsFor(server.Port) with { MaxAttempts = 3 };

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var outcome = await engine.RunAsync(options, progress, cts.Token);

        Assert.Equal(AutoConnectOutcome.MaxAttemptsReached, outcome);
        Assert.Equal(3, server.ConnectCount);
    }

    [Fact]
    public async Task RunAsync_Cancelled_ReturnsStopped()
    {
        await using var server = new FakeVConsoleServer((command, _) => command switch
        {
            _ when command.StartsWith("connect ", StringComparison.Ordinal) => ["Server is full."],
            "status" => ["hostname: fake"],
            _ when command.StartsWith("echo ", StringComparison.Ordinal) => [command[5..]],
            _ => [],
        });

        var (progress, updates) = Recorder();
        var engine = new AutoConnectEngine(new NoCs2Locator());
        var options = OptionsFor(server.Port) with { RetryDelay = TimeSpan.FromSeconds(5) };

        using var cts = new CancellationTokenSource();
        var run = engine.RunAsync(options, progress, cts.Token);

        // Chờ tới khi đã thực sự gửi connect rồi mới huỷ.
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (server.ConnectCount == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(25);
        }

        await cts.CancelAsync();
        var outcome = await run;

        Assert.Equal(AutoConnectOutcome.Stopped, outcome);
        Assert.Contains(updates, u => u.Phase == AutoConnectPhase.Stopped);
    }

    [Fact]
    public async Task RunAsync_PasswordProtected_SendsPasswordBeforeConnect()
    {
        await using var server = new FakeVConsoleServer((command, _) => command switch
        {
            _ when command.StartsWith("connect ", StringComparison.Ordinal) => ["SignonState_Full"],
            "status" => ["hostname: fake"],
            _ when command.StartsWith("echo ", StringComparison.Ordinal) => [command[5..]],
            _ => [],
        });

        var (progress, _) = Recorder();
        var engine = new AutoConnectEngine(new NoCs2Locator());
        // Dấu nháy kép phải bị loại bỏ, nếu không lệnh console sẽ vỡ.
        var options = OptionsFor(server.Port) with { Password = "se\"cret" };

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var outcome = await engine.RunAsync(options, progress, cts.Token);

        Assert.Equal(AutoConnectOutcome.Joined, outcome);

        var commands = server.Received.ToArray();
        var passwordIndex = Array.FindIndex(commands, c => c.StartsWith("password ", StringComparison.Ordinal));
        var connectIndex = Array.FindIndex(commands, c => c.StartsWith("connect ", StringComparison.Ordinal));

        Assert.True(passwordIndex >= 0, "Phải gửi lệnh password khi server có mật khẩu.");
        Assert.True(passwordIndex < connectIndex, "password phải được gửi trước connect.");
        Assert.Equal("password \"secret\"", commands[passwordIndex]);
    }

    [Fact]
    public async Task RunAsync_ConsoleUnreachable_KeepsRetryingUntilCancelled()
    {
        var (progress, updates) = Recorder();
        var engine = new AutoConnectEngine(new NoCs2Locator());

        // Cổng 1 chắc chắn không có VConsole nào lắng nghe.
        var options = OptionsFor(1);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var outcome = await engine.RunAsync(options, progress, cts.Token);

        Assert.Equal(AutoConnectOutcome.Stopped, outcome);
        Assert.Contains(updates, u => u.Entry?.Level == AutoConnectLogLevel.Warning);
    }
}
