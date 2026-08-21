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

    /// <summary>
    /// Engine với "CS2 có đang chạy không" do test quyết định. Mặc định là KHÔNG chạy: máy
    /// chạy test có thể đang mở CS2 thật, mà nếu engine tin điều đó nó sẽ bỏ cổng console
    /// rồi lui về chế độ Steam — tức bắn steam://connect thật ra ngoài giữa lúc chạy test.
    /// </summary>
    private static AutoConnectEngine NewEngine(bool cs2Running = false) =>
        new(new NoCs2Locator(), () => cs2Running);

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
        var engine = NewEngine();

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
        var engine = NewEngine();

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
        var engine = NewEngine();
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
        var engine = NewEngine();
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
        var engine = NewEngine();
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
    public async Task RunAsync_Retry_SendsDisconnectBeforeSecondConnect()
    {
        await using var server = new FakeVConsoleServer((command, connectCount) => command switch
        {
            _ when command.StartsWith("connect ", StringComparison.Ordinal) && connectCount == 1 =>
                ["Disconnect: NETWORK_DISCONNECT_SERVERFULL"],
            _ when command.StartsWith("connect ", StringComparison.Ordinal) => ["SignonState_Full"],
            "status" => ["hostname: fake"],
            _ when command.StartsWith("echo ", StringComparison.Ordinal) => [command[5..]],
            _ => [],
        });

        var (progress, _) = Recorder();
        var engine = NewEngine();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var outcome = await engine.RunAsync(OptionsFor(server.Port), progress, cts.Token);

        Assert.Equal(AutoConnectOutcome.Joined, outcome);

        // Trước mỗi lần connect LẠI phải có disconnect — client kẹt ở phiên trước
        // sẽ nuốt lệnh connect mới và server không bao giờ thấy retry.
        var commands = server.Received.ToArray();
        var firstConnect = Array.FindIndex(commands, c => c.StartsWith("connect ", StringComparison.Ordinal));
        var disconnect = Array.FindIndex(commands, firstConnect + 1, c => c == "disconnect");
        var secondConnect = Array.FindIndex(commands, firstConnect + 1, c => c.StartsWith("connect ", StringComparison.Ordinal));

        Assert.True(disconnect >= 0, "Phải gửi disconnect trước khi connect lại.");
        Assert.True(disconnect < secondConnect, "disconnect phải đứng trước lần connect thứ hai.");
        // Lần connect ĐẦU thì không — nếu người chơi đang ở server khác, tool không được tự ý ngắt.
        Assert.DoesNotContain(commands[..firstConnect], c => c == "disconnect");
    }

    [Fact]
    public async Task RunAsync_ConnectionDropsAfterReject_RetryStillReachesServer()
    {
        // Giả lập đúng ca gây kẹt ngoài đời: CS2 chớp socket VConsole ngay sau khi
        // báo server đầy. Engine phải nối lại và lần connect #2 phải TỚI được server
        // — trước đây transport rơi + tín hiệu đứt kênh bị xả mất khiến mọi lần thử
        // sau chỉ quay vòng vô ích, server chỉ thấy đúng một lần connect.
        await using var server = new FakeVConsoleServer((command, connectCount) => command switch
        {
            _ when command.StartsWith("connect ", StringComparison.Ordinal) && connectCount == 1 =>
                ["Disconnect: NETWORK_DISCONNECT_SERVERFULL", FakeVConsoleServer.CloseConnection],
            _ when command.StartsWith("connect ", StringComparison.Ordinal) => ["SignonState_Full"],
            "status" => ["hostname: fake"],
            _ when command.StartsWith("echo ", StringComparison.Ordinal) => [command[5..]],
            _ => [],
        });

        var (progress, _) = Recorder();
        var engine = NewEngine();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var outcome = await engine.RunAsync(OptionsFor(server.Port), progress, cts.Token);

        Assert.Equal(AutoConnectOutcome.Joined, outcome);
        Assert.Equal(2, server.ConnectCount);
    }

    [Fact]
    public async Task RunAsync_StayConnected_ProbeMissDetectsSilentDrop()
    {
        // Vào server thành công, sau đó bị kick bằng câu chữ không khớp mẫu nào —
        // trước đây chế độ "ở lại" sẽ giữ chờ vô hạn. Giờ probe status định kỳ
        // phải phát hiện server biến mất và quay lại vòng retry.
        await using var server = new FakeVConsoleServer((command, connectCount) => command switch
        {
            _ when command.StartsWith("connect ", StringComparison.Ordinal) && connectCount == 1 =>
                ["SignonState_Full"],
            _ when command.StartsWith("connect ", StringComparison.Ordinal) => ["Server is full."],
            // status không bao giờ chứa IP server → mọi probe trong lúc "giữ" đều trượt.
            "status" => ["hostname: fake", "not connected"],
            _ when command.StartsWith("echo ", StringComparison.Ordinal) => [command[5..]],
            _ => [],
        });

        var (progress, updates) = Recorder();
        var engine = NewEngine();
        var options = OptionsFor(server.Port) with
        {
            StayConnected = true,
            ProbeInterval = TimeSpan.FromMilliseconds(250),
            RetryDelay = TimeSpan.FromMilliseconds(100),
            MaxAttempts = 2,
        };

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var outcome = await engine.RunAsync(options, progress, cts.Token);

        // Attempt #1 vào được → giữ → probe trượt 2 lần → vào lại (attempt #2, server đầy)
        // → chạm giới hạn 2 lần thử → dừng.
        Assert.Equal(AutoConnectOutcome.MaxAttemptsReached, outcome);
        Assert.Equal(2, server.ConnectCount);
        Assert.Contains(updates, u => u.Phase == AutoConnectPhase.Holding);
        Assert.Contains(updates, u => u.Entry?.Text.Contains("không còn thấy server", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task RunAsync_FailureRejectArrivesImmediately_RetriesWithoutWaitingOutTimeout()
    {
        // Server từ chối bằng câu chữ chỉ khớp mẫu Failure (không phải "server full"),
        // trả lời gần như tức thì. Trước đây cửa sổ "bỏ qua lỗi 3 giây đầu" nuốt mất
        // dòng này nên lượt thử phải chờ hết AttemptTimeout — 1 lần connect thay vì
        // nhiều lần. Mốc sentinel phải khiến lỗi được xử lý ngay.
        await using var server = new FakeVConsoleServer((command, connectCount) => command switch
        {
            _ when command.StartsWith("connect ", StringComparison.Ordinal) && connectCount < 3 =>
                ["Connection failed after 4 retries."],
            _ when command.StartsWith("connect ", StringComparison.Ordinal) => ["SignonState_Full"],
            "status" => ["hostname: fake"],
            _ when command.StartsWith("echo ", StringComparison.Ordinal) => [command[5..]],
            _ => [],
        });

        var (progress, _) = Recorder();
        var engine = NewEngine();
        var options = OptionsFor(server.Port) with { AttemptTimeout = TimeSpan.FromSeconds(60) };

        // Nếu grace vẫn nuốt lỗi, ba lượt sẽ tốn 180s và test này timeout.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var outcome = await engine.RunAsync(options, progress, cts.Token);

        Assert.Equal(AutoConnectOutcome.Joined, outcome);
        Assert.Equal(3, server.ConnectCount);
    }

    [Fact]
    public async Task RunAsync_IdleMenuChatter_DoesNotExtendAttemptDeadline()
    {
        // Server im lặng hoàn toàn sau connect, nhưng console vẫn nhả dòng khớp mẫu
        // progress chung ("loading", "connected to") như CS2 ở menu. Những dòng đó
        // KHÔNG được phép gia hạn deadline, nếu không lượt thử kéo tới trần 5 phút.
        await using var server = new FakeVConsoleServer((command, _) => command switch
        {
            _ when command.StartsWith("connect ", StringComparison.Ordinal) =>
                ["Loading addons: none", "[SteamNetworkingSockets] Connected to Steam servers"],
            "status" => ["hostname: fake"],
            _ when command.StartsWith("echo ", StringComparison.Ordinal) => [command[5..]],
            _ => [],
        });

        var (progress, updates) = Recorder();
        var engine = NewEngine();
        var options = OptionsFor(server.Port) with
        {
            AttemptTimeout = TimeSpan.FromSeconds(3),
            RetryDelay = TimeSpan.FromMilliseconds(50),
            MaxAttempts = 2,
        };

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var outcome = await engine.RunAsync(options, progress, cts.Token);

        Assert.Equal(AutoConnectOutcome.MaxAttemptsReached, outcome);
        Assert.Equal(2, server.ConnectCount);
        // Không được báo gia hạn: tiếng ồn ở menu không phải tiến trình kết nối.
        Assert.DoesNotContain(updates, u => u.Entry?.Text.Contains("gia hạn", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task RunAsync_RealMapLoad_StillExtendsAttemptDeadline()
    {
        // Ngược lại với ca trên: dấu hiệu tải map thật (precache/signonstate) phải
        // giữ được quyền gia hạn, nếu không một lần join hợp lệ sẽ bị cắt ngang.
        await using var server = new FakeVConsoleServer((command, _) => command switch
        {
            _ when command.StartsWith("connect ", StringComparison.Ordinal) =>
                ["Precache: models/player.vmdl", "SignonState_Full"],
            "status" => ["hostname: fake"],
            _ when command.StartsWith("echo ", StringComparison.Ordinal) => [command[5..]],
            _ => [],
        });

        var (progress, _) = Recorder();
        var engine = NewEngine();
        var options = OptionsFor(server.Port) with { AttemptTimeout = TimeSpan.FromSeconds(3) };

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var outcome = await engine.RunAsync(options, progress, cts.Token);

        Assert.Equal(AutoConnectOutcome.Joined, outcome);
        Assert.Equal(1, server.ConnectCount);
    }

    [Fact]
    public async Task RunAsync_UiStateIngameThenServerFull_DoesNotReportJoined()
    {
        // Ca thật người dùng gặp: CS2 nhảy sang trạng thái UI in-game (in ra dòng khớp
        // mẫu "đã vào") rồi ngay sau đó server đá ra bằng hộp thoại "Server is full."
        // Tin dòng đầu là tool ăn mừng rồi tắt trong khi người chơi vẫn ở ngoài.
        var joinedForReal = false;

        await using var server = new FakeVConsoleServer((command, connectCount) =>
        {
            if (command.StartsWith("connect ", StringComparison.Ordinal))
            {
                if (connectCount >= 3)
                {
                    joinedForReal = true;
                    return ["ChangeGameUIState: CSGO_GAME_UI_STATE_LOADINGSCREEN -> CSGO_GAME_UI_STATE_INGAME"];
                }

                // Chuyển UI sang in-game TRƯỚC, rồi mới bị từ chối.
                return
                [
                    "ChangeGameUIState: CSGO_GAME_UI_STATE_LOADINGSCREEN -> CSGO_GAME_UI_STATE_INGAME",
                    "Disconnected: Server is full.",
                ];
            }

            if (command == "status")
            {
                return joinedForReal
                    ? ["hostname: fake", $"udp/ip  : {TestHost}:27015", "players : 20 humans"]
                    : ["hostname: fake", "Not connected to a server."];
            }

            return command.StartsWith("echo ", StringComparison.Ordinal) ? [command[5..]] : [];
        });

        var (progress, updates) = Recorder();
        var engine = NewEngine();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var outcome = await engine.RunAsync(OptionsFor(server.Port), progress, cts.Token);

        Assert.Equal(AutoConnectOutcome.Joined, outcome);
        // Phải thử tới lần thứ 3 (lần đầu tiên thật sự vào được), không dừng ở lần 1.
        Assert.Equal(3, server.ConnectCount);
        Assert.Contains(updates, u => u.Entry?.Text.Contains("server từ chối", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task RunAsync_UiStateIngameConfirmedByStatus_ReportsJoinedImmediately()
    {
        // Mặt còn lại: khi đã vào thật, status xác nhận có server ⇒ không được chậm trễ
        // hay bỏ sót — chỉ đúng một lần connect.
        var inside = false;

        await using var server = new FakeVConsoleServer((command, _) =>
        {
            if (command.StartsWith("connect ", StringComparison.Ordinal))
            {
                inside = true;
                return ["ChangeGameUIState: CSGO_GAME_UI_STATE_LOADINGSCREEN -> CSGO_GAME_UI_STATE_INGAME"];
            }

            if (command == "status")
            {
                // Trước lần connect đầu tiên phải báo chưa vào, nếu không engine sẽ
                // kết luận "đã ở sẵn trong server" và chẳng gửi connect lần nào.
                return inside
                    ? ["hostname: fake", $"udp/ip  : {TestHost}:27015", "players : 20 humans"]
                    : ["hostname: fake", "Not connected to a server."];
            }

            return command.StartsWith("echo ", StringComparison.Ordinal) ? [command[5..]] : [];
        });

        var (progress, _) = Recorder();
        var engine = NewEngine();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var outcome = await engine.RunAsync(OptionsFor(server.Port), progress, cts.Token);

        Assert.Equal(AutoConnectOutcome.Joined, outcome);
        Assert.Equal(1, server.ConnectCount);
    }

    [Fact]
    public async Task RunAsync_RealTeardownBurstThenServerFull_DoesNotReportJoined()
    {
        // Ca thật lấy từ console.log của người dùng: lệnh `connect` khiến CS2 tháo phiên
        // đang chạy trước đã. Tràng dòng tháo phiên chứa cả SIGNONSTATE_FULL (báo nhầm
        // "đã vào") lẫn NETWORK_DISCONNECT_* (báo nhầm "thất bại"), trong khi câu trả lời
        // thật — SERVERFULL — mãi ~1 giây sau mới tới.
        string[] teardown =
        [
            "[Client] Disconnecting from server: NETWORK_DISCONNECT_LOOPDEACTIVATE",
            "[SteamNetSockets] [#1794395251 pipe 'server'] closed by app, linger requested but not needed (2055) NETWORK_DISCONNECT_LOOPDEACTIVATE",
            "[Server] SV:  Server shutting down: NETWORK_DISCONNECT_LOOPDEACTIVATE (55)",
            "[Server] Disconnect client 'WhosYourDaddy' from server: NETWORK_DISCONNECT_SHUTDOWN (Server shutdown)",
            "[SignonState] Client 0 'WhosYourDaddy' signon state SIGNONSTATE_FULL -> SIGNONSTATE_NONE",
            "[Client] Sending connect to " + TestHost + ":27015",
            "[Client] Received S2C_CHALLENGE [0 auth 3] from " + TestHost + ":27015",
        ];

        var inside = false;

        await using var server = new FakeVConsoleServer((command, connectCount) =>
        {
            if (command.StartsWith("connect ", StringComparison.Ordinal))
            {
                if (connectCount < 3)
                {
                    return
                    [
                        .. teardown,
                        $"[Client] Disconnected from server: NETWORK_DISCONNECT_REJECT_SERVERFULL (Failed to connect to {TestHost}:27015. (2135) NETWORK_DISCONNECT_REJECT_SERVERFULL)",
                    ];
                }

                inside = true;
                return [.. teardown, "[SignonState] CL:  signon state SIGNONSTATE_PRESPAWN -> SIGNONSTATE_FULL"];
            }

            if (command == "status")
            {
                return inside
                    ? ["hostname: fake", $"udp/ip  : {TestHost}:27015", "players : 20 humans"]
                    : ["hostname: fake", "Not connected to a server."];
            }

            return command.StartsWith("echo ", StringComparison.Ordinal) ? [command[5..]] : [];
        });

        var (progress, updates) = Recorder();
        var engine = NewEngine();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var outcome = await engine.RunAsync(OptionsFor(server.Port), progress, cts.Token);

        Assert.Equal(AutoConnectOutcome.Joined, outcome);
        // Phải thử tới lần thứ 3 — lần đầu tiên server thật sự cho vào.
        Assert.Equal(3, server.ConnectCount);
        // Và phải báo đúng lý do chờ, chứ không phải nuốt nó thành "kết nối thất bại".
        Assert.Contains(updates, u => u.Entry?.Text.Contains("ĐẦY", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task RunAsync_ConsoleUnreachableAndCs2NotRunning_KeepsRetryingUntilCancelled()
    {
        // CS2 chưa bật thì cổng đóng là đương nhiên — người dùng đang mở game, phải chờ.
        var (progress, updates) = Recorder();
        var engine = NewEngine(cs2Running: false);

        // Cổng 1 chắc chắn không có VConsole nào lắng nghe.
        var options = OptionsFor(1);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var outcome = await engine.RunAsync(options, progress, cts.Token);

        Assert.Equal(AutoConnectOutcome.Stopped, outcome);
        Assert.Contains(updates, u => u.Entry?.Level == AutoConnectLogLevel.Warning);
        Assert.DoesNotContain(
            updates,
            u => u.Entry?.Text.Contains("không mở cổng console", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task RunAsync_Cs2RunningButNoConsolePort_StopsWaitingInsteadOfLoopingForever()
    {
        // Ca thật người dùng gặp: đã thêm -vconsole, CS2 đang chạy, nhưng bản CS2 bán lẻ
        // trên Windows không mở cổng TCP nào. Trước đây engine thử lại mỗi 3 giây VÔ TẬN
        // kèm lời khuyên "hãy thêm -vconsole" — thứ người dùng đã làm rồi. Giờ nó phải
        // kết luận là không có cổng và chuyển phương án.
        var (progress, updates) = Recorder();
        var engine = NewEngine(cs2Running: true);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));

        // Dừng ngay khi engine đưa ra kết luận: nếu để chạy tiếp nó sẽ lui về chế độ Steam
        // và bắn steam://connect thật. Progress được báo đồng bộ nên huỷ ở đây là kịp.
        var diagnosed = false;
        var watcher = new SynchronousProgress(update =>
        {
            progress.Report(update);
            if (update.Entry?.Text.Contains("không mở cổng console", StringComparison.Ordinal) == true)
            {
                diagnosed = true;
                cts.Cancel();
            }
        });

        var outcome = await engine.RunAsync(OptionsFor(1), watcher, cts.Token);

        Assert.True(diagnosed, "Engine phải nói rõ là CS2 đang chạy mà không có cổng console.");
        Assert.Equal(AutoConnectOutcome.Stopped, outcome);

        // Và phải nói đúng sự thật, chứ không đổ cho người dùng quên -vconsole.
        Assert.Contains(
            updates,
            u => u.Entry?.Text.Contains("kể cả khi Launch Options đã có -vconsole", StringComparison.Ordinal) == true);
    }
}
