using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services.AutoConnect;

/// <summary>Kênh console tới game đã đứt giữa chừng.</summary>
internal sealed class ConsoleDisconnectedException() : Exception("Kênh console tới CS2 đã đóng.");

/// <summary>
/// Một lượt chạy auto connect. Giữ toàn bộ trạng thái thay đổi được của phiên
/// (kênh đang dùng, số lần thử, hàng đợi console) nên engine bên ngoài không có state.
/// </summary>
internal sealed class AutoConnectSession : IAsyncDisposable
{
    // Sentinel bao quanh output của `status` để tách chính xác phần cần đọc
    // khỏi backlog console cũ.
    private const string SentinelBegin = "__CS2U_STATUS_BEGIN__";
    private const string SentinelEnd = "__CS2U_STATUS_END__";
    private const string SentinelSync = "__CS2U_SYNC__";

    /// <summary>Mốc đánh dấu "từ đây trở đi là output của lượt thử hiện tại".</summary>
    private const string SentinelAttempt = "__CS2U_ATTEMPT__";

    private static readonly TimeSpan LineWait = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan SyncTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan FailGrace = TimeSpan.FromSeconds(3);

    /// <summary>Chờ mốc sentinel bao lâu trước khi coi như nó đã thất lạc.</summary>
    private static readonly TimeSpan SentinelWait = TimeSpan.FromSeconds(2);

    /// <summary>Cửa sổ nín thở sau dòng báo "đã vào", chờ xem server có phản bác không.</summary>
    private static readonly TimeSpan JoinConfirmWindow = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ProgressExtension = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan AttemptHardCap = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FirstProbeDelay = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan OutputCheckDelay = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan AutoModeConnectTimeout = TimeSpan.FromSeconds(8);

    /// <summary>CS2 đã chạy được ngần này mà cổng console vẫn đóng thì coi như không có cổng.</summary>
    private static readonly TimeSpan ConsolePortGrace = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan ReconnectInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ConsoleLogWaitInterval = TimeSpan.FromSeconds(3);

    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    private readonly AutoConnectOptions _options;
    private readonly ICs2Locator _locator;
    private readonly IProgress<AutoConnectUpdate> _progress;
    private readonly Func<bool> _isCs2Running;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private readonly Channel<ConsoleSignal> _console = Channel.CreateUnbounded<ConsoleSignal>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

    private SocketConsoleTransport? _transport;
    private ConsoleLogTail? _tail;
    private SteamPopupGuard? _popupGuard;
    private StreamWriter? _logFile;

    private readonly ConsolePortWaiter _portWaiter = new(ConsolePortGrace);

    private AutoConnectMode _mode;
    private AutoConnectPhase _phase = AutoConnectPhase.Preparing;
    private int _attempt;
    private bool _sawGameOutput;

    /// <summary>Console có vọng lệnh về không — quyết định có dùng được mốc sentinel hay phải chờ theo thời gian.</summary>
    private bool _consoleEchoes;

    public AutoConnectSession(
        AutoConnectOptions options,
        ICs2Locator locator,
        IProgress<AutoConnectUpdate> progress,
        Func<bool> isCs2Running)
    {
        _options = options;
        _locator = locator;
        _progress = progress;
        _isCs2Running = isCs2Running;
        _mode = options.Mode;
    }

    private string Server => _options.Server.ToString();

    private string TransportName => _mode == AutoConnectMode.Steam
        ? "steam"
        : _transport?.Name ?? string.Empty;

    public async Task<AutoConnectOutcome> RunAsync(CancellationToken cancellationToken)
    {
        OpenLogFile();
        Log(AutoConnectLogLevel.Info, $"Mục tiêu: {Server} — chế độ {ModeText(_options.Mode)}");

        try
        {
            var outcome = await ExecuteAsync(cancellationToken).ConfigureAwait(false);
            SetPhase(outcome == AutoConnectOutcome.Joined ? AutoConnectPhase.Joined : AutoConnectPhase.Failed);
            return outcome;
        }
        catch (OperationCanceledException)
        {
            SetPhase(AutoConnectPhase.Stopped);
            Log(AutoConnectLogLevel.Muted, "Đã dừng theo yêu cầu.");
            return AutoConnectOutcome.Stopped;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DropTransportAsync().ConfigureAwait(false);

        if (_tail is { } tail)
        {
            await tail.DisposeAsync().ConfigureAwait(false);
            _tail = null;
        }

        if (_popupGuard is { } guard)
        {
            await guard.DisposeAsync().ConfigureAwait(false);
            _popupGuard = null;
        }

        if (_logFile is { } log)
        {
            await log.DisposeAsync().ConfigureAwait(false);
            _logFile = null;
        }
    }

    // ------------------------------------------------------------------ luồng chính
    private async Task<AutoConnectOutcome> ExecuteAsync(CancellationToken cancellationToken)
    {
        if (_mode == AutoConnectMode.Steam)
        {
            await SetupSteamModeAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(_options.ConsoleLogPath))
            {
                StartTail(_options.ConsoleLogPath, cancellationToken);
            }

            var timeout = _mode == AutoConnectMode.Auto ? AutoModeConnectTimeout : (TimeSpan?)null;
            if (!await EnsureConnectedAsync(timeout, cancellationToken).ConfigureAwait(false))
            {
                await FallBackToSteamAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                try
                {
                    if (await CheckAlreadyConnectedAsync(cancellationToken).ConfigureAwait(false))
                    {
                        Log(AutoConnectLogLevel.Success, "Bạn đang ở trong server này rồi!");
                        if (!_options.StayConnected)
                        {
                            return AutoConnectOutcome.Joined;
                        }
                    }
                }
                catch (ConsoleDisconnectedException)
                {
                    await DropTransportAsync().ConfigureAwait(false);
                    if (!await EnsureConnectedAsync(null, cancellationToken).ConfigureAwait(false))
                    {
                        await FallBackToSteamAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_options.MaxAttempts > 0 && _attempt >= _options.MaxAttempts)
            {
                Log(AutoConnectLogLevel.Error, $"Đã thử đủ {_attempt} lần (giới hạn đã đặt). Dừng lại.");
                return AutoConnectOutcome.MaxAttemptsReached;
            }

            // Một lần send lỗi giữa chừng làm rơi transport, và tín hiệu đứt kênh có thể
            // đã bị DropTransportAsync xả mất — nếu không nối lại ở đây, mọi lần thử sau
            // chỉ quay vòng vô ích mà không có lệnh nào tới được game.
            if (_mode != AutoConnectMode.Steam &&
                !await EnsureConnectedAsync(null, cancellationToken).ConfigureAwait(false))
            {
                // Cổng console không bao giờ mở — bỏ qua kết quả ở đây là quay vòng vô tận
                // mà không lệnh nào tới được game (đúng cái bẫy người dùng gặp phải).
                await FallBackToSteamAsync(cancellationToken).ConfigureAwait(false);
            }

            bool joined;
            try
            {
                joined = await RunAttemptAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (ConsoleDisconnectedException)
            {
                await DropTransportAsync().ConfigureAwait(false);
                if (_mode == AutoConnectMode.Steam)
                {
                    continue;
                }

                Log(AutoConnectLogLevel.Warning, "Mất kết nối console (CS2 đóng hoặc khởi động lại?). Đang kết nối lại...");
                if (!await EnsureConnectedAsync(null, cancellationToken).ConfigureAwait(false))
                {
                    await FallBackToSteamAsync(cancellationToken).ConfigureAwait(false);
                }

                continue;
            }

            if (joined)
            {
                await CelebrateAsync(cancellationToken).ConfigureAwait(false);
                if (!_options.StayConnected)
                {
                    return AutoConnectOutcome.Joined;
                }

                try
                {
                    await MonitorAfterJoinAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (ConsoleDisconnectedException)
                {
                    await DropTransportAsync().ConfigureAwait(false);
                    await EnsureConnectedAsync(null, cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                SetPhase(AutoConnectPhase.Waiting);
                Log(AutoConnectLogLevel.Muted, $"Thử lại sau {_options.RetryDelay.TotalSeconds:0.#}s...");
                await Task.Delay(_options.RetryDelay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Gửi connect rồi theo dõi kết quả. True = đã vào được server.</summary>
    private async Task<bool> RunAttemptAsync(CancellationToken cancellationToken)
    {
        _attempt++;
        SetPhase(AutoConnectPhase.Attempting);
        Log(AutoConnectLogLevel.Info, $"Lần thử #{_attempt}: connect {Server}");

        if (!await SendConnectAsync(cancellationToken).ConfigureAwait(false))
        {
            if (_mode != AutoConnectMode.Steam)
            {
                Log(AutoConnectLogLevel.Warning, "Không gửi được lệnh tới console (mất kênh) — sẽ nối lại rồi thử tiếp.");
            }

            return false;
        }

        var start = _clock.Elapsed;
        var deadline = start + _options.AttemptTimeout;
        var hardCap = start + AttemptHardCap;             // trần tuyệt đối, kể cả khi đang tải map
        var nextProbe = start + FirstProbeDelay;
        var outputCheck = start + OutputCheckDelay;
        var outputChecked = false;

        // Console vọng lệnh → dùng mốc sentinel để tách sạch output lượt này khỏi tàn dư
        // lượt trước. Không vọng (netcon câm, chế độ steam đọc console.log) → lùi về cách
        // cũ: bỏ qua lỗi trong vài giây đầu.
        var useSentinel = _consoleEchoes && _mode != AutoConnectMode.Steam;
        var attemptStarted = !useSentinel;
        var graceEnd = start + FailGrace;

        var inProbe = false;
        var extensionLogged = false;
        var sawOwnConnect = false;
        var probeLines = new List<string>();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var now = _clock.Elapsed;

            if (now >= deadline || now >= hardCap)
            {
                Log(AutoConnectLogLevel.Warning, "Chờ quá lâu không thấy phản hồi — gửi lại connect.");
                return false;
            }

            if (!attemptStarted && now >= start + SentinelWait)
            {
                // Mốc thất lạc (console nuốt echo, gói rơi) — lùi về cách chờ theo thời
                // gian thay vì bỏ phí trọn thời gian chờ của lượt này.
                attemptStarted = true;
                useSentinel = false;
            }

            if (_mode != AutoConnectMode.Steam && _transport is null)
            {
                // Một lệnh gửi giữa lượt (probe/password) đã làm rơi kênh — kết thúc sớm
                // để vòng ngoài nối lại, thay vì đứng chờ output không bao giờ tới.
                Log(AutoConnectLogLevel.Warning, "Mất kênh console giữa lượt thử — nối lại rồi thử tiếp.");
                return false;
            }

            if (_mode != AutoConnectMode.Steam)
            {
                if (now >= nextProbe)
                {
                    await SendProbeAsync(cancellationToken).ConfigureAwait(false);
                    nextProbe = now + _options.ProbeInterval;
                }

                if (!outputChecked && now >= outputCheck)
                {
                    outputChecked = true;
                    if (!_sawGameOutput)
                    {
                        MaybeStartTailFallback(cancellationToken);
                    }
                }
            }

            var line = await NextLineAsync(LineWait, countsAsGameOutput: true, cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                continue;
            }

            if (!attemptStarted)
            {
                // Vẫn đang xả tàn dư của lượt trước; chỉ mốc sentinel mới mở màn lượt này.
                attemptStarted = line.Contains(SentinelAttempt, StringComparison.Ordinal);
                continue;
            }

            if (line.Contains(SentinelBegin, StringComparison.Ordinal))
            {
                inProbe = true;
                probeLines.Clear();
                continue;
            }

            if (line.Contains(SentinelEnd, StringComparison.Ordinal))
            {
                inProbe = false;
                if (ConsoleLineClassifier.LooksLikeInsideServer(probeLines, _options.Server.Host))
                {
                    return true;
                }

                continue;
            }

            if (inProbe)
            {
                probeLines.Add(line);
            }

            switch (ConsoleLineClassifier.Classify(line))
            {
                case ConsoleLineKind.ServerFull:
                    Log(AutoConnectLogLevel.Warning, $"Server đang ĐẦY: {line.Trim()}");
                    return false;

                case ConsoleLineKind.Success:
                    // Không ăn mừng ngay: CS2 chuyển sang trạng thái UI in-game (và in
                    // dòng khớp mẫu "đã vào") NGAY CẢ KHI ngay sau đó server đá ra với
                    // "Server is full". Nín thở một nhịp xem có bị phản bác không —
                    // bị phản bác thì coi như lượt này hỏng, thử lại luôn.
                    return await ConfirmJoinedAsync(cancellationToken).ConfigureAwait(false);

                // Có sentinel thì mọi lỗi thấy được đều thuộc lượt này ⇒ xử lý ngay.
                // Không có sentinel mới phải dùng cửa sổ thời gian để né tàn dư.
                case ConsoleLineKind.Failure when useSentinel || _clock.Elapsed > graceEnd:
                    Log(AutoConnectLogLevel.Warning, $"Kết nối thất bại: {line.Trim()}");
                    return false;

                case ConsoleLineKind.Progress:
                    // Console CS2 ở menu vẫn đều đặn in ra dòng khớp mẫu progress chung
                    // ("loading", "connected to" của Steam). Nếu gia hạn theo mọi dòng đó
                    // thì lượt thử bị kéo dài tới trần 5 phút dù server đã im từ lâu.
                    // Chỉ gia hạn khi thấy dấu hiệu gắn với đúng server đang nhắm, hoặc
                    // dấu hiệu tải map không thể nhầm với tiếng ồn ở menu.
                    if (!sawOwnConnect && !ConsoleLineClassifier.IsConnectionProgress(line, _options.Server.Host))
                    {
                        break;
                    }

                    sawOwnConnect = true;
                    var extended = _clock.Elapsed + ProgressExtension;
                    if (extended > deadline)
                    {
                        deadline = extended;
                        if (!extensionLogged && deadline > start + _options.AttemptTimeout)
                        {
                            // Chỉ báo một lần mỗi lượt, và chỉ khi đã vượt thời gian chờ gốc —
                            // để log tự giải thích vì sao lượt thử này kéo dài hơn cấu hình.
                            extensionLogged = true;
                            Log(AutoConnectLogLevel.Muted, "Thấy tín hiệu đang kết nối / tải map — gia hạn thời gian chờ.");
                        }
                    }

                    break;
            }
        }
    }

    /// <summary>
    /// Số lần liên tiếp <c>status</c> không còn thấy server thì coi là đã rớt —
    /// hai lần để một output trục trặc đơn lẻ không gây báo rớt oan.
    /// </summary>
    private const int HoldingProbeMissLimit = 2;

    /// <summary>
    /// Chế độ "ở lại": bị rớt thì quay lại vòng retry. Ngoài việc bắt dòng lỗi,
    /// còn tự probe <c>status</c> định kỳ — server kick bằng câu chữ lạ (không khớp
    /// mẫu nào) sẽ vẫn bị phát hiện thay vì giữ chờ vô hạn.
    /// </summary>
    private async Task MonitorAfterJoinAsync(CancellationToken cancellationToken)
    {
        SetPhase(AutoConnectPhase.Holding);
        Log(AutoConnectLogLevel.Info, "Đang giữ kết nối — nếu bị rớt sẽ tự động vào lại.");

        var nextProbe = _clock.Elapsed + _options.ProbeInterval;
        var inProbe = false;
        var probeMisses = 0;
        var probeLines = new List<string>();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_mode != AutoConnectMode.Steam)
            {
                if (_transport is null)
                {
                    Log(AutoConnectLogLevel.Warning, "Mất kênh console khi đang giữ kết nối — nối lại rồi vào lại server.");
                    return;
                }

                if (_clock.Elapsed >= nextProbe)
                {
                    await SendProbeAsync(cancellationToken).ConfigureAwait(false);
                    nextProbe = _clock.Elapsed + _options.ProbeInterval;
                }
            }

            var line = await NextLineAsync(TimeSpan.FromSeconds(1), countsAsGameOutput: true, cancellationToken)
                .ConfigureAwait(false);
            if (line is null)
            {
                continue;
            }

            if (line.Contains(SentinelBegin, StringComparison.Ordinal))
            {
                inProbe = true;
                probeLines.Clear();
                continue;
            }

            if (line.Contains(SentinelEnd, StringComparison.Ordinal))
            {
                inProbe = false;
                if (ConsoleLineClassifier.LooksLikeInsideServer(probeLines, _options.Server.Host))
                {
                    probeMisses = 0;
                }
                else if (++probeMisses >= HoldingProbeMissLimit)
                {
                    Log(AutoConnectLogLevel.Warning, "status không còn thấy server — có vẻ đã bị rớt, vào lại...");
                    return;
                }

                continue;
            }

            if (inProbe)
            {
                probeLines.Add(line);
            }

            var kind = ConsoleLineClassifier.Classify(line);
            if (kind is ConsoleLineKind.ServerFull or ConsoleLineKind.Failure)
            {
                Log(AutoConnectLogLevel.Warning, $"Bị rớt khỏi server: {line.Trim()}");
                return;
            }
        }
    }

    // ------------------------------------------------------------------ kênh tới game
    private async Task<bool> EnsureConnectedAsync(TimeSpan? timeout, CancellationToken cancellationToken)
    {
        if (_transport is not null)
        {
            return true;
        }

        var kinds = _mode switch
        {
            AutoConnectMode.Auto => new[] { AutoConnectMode.VConsole, AutoConnectMode.Netcon },
            AutoConnectMode.VConsole => [AutoConnectMode.VConsole],
            AutoConnectMode.Netcon => [AutoConnectMode.Netcon],
            _ => [],
        };

        if (kinds.Length == 0)
        {
            return false;
        }

        SetPhase(AutoConnectPhase.Preparing);
        var start = _clock.Elapsed;
        var announced = false;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            foreach (var kind in kinds)
            {
                if (await TryConnectAsync(kind, cancellationToken).ConfigureAwait(false))
                {
                    _portWaiter.Reset();
                    return true;
                }
            }

            if (timeout is { } limit && _clock.Elapsed - start >= limit)
            {
                return false;
            }

            if (_portWaiter.ShouldGiveUp(_isCs2Running(), _clock.Elapsed))
            {
                Log(
                    AutoConnectLogLevel.Warning,
                    $"CS2 đang chạy nhưng không mở cổng console nào (đã thử vconsole {_options.VConsolePort} " +
                    $"và netcon {_options.NetconPort}). Bản CS2 bán lẻ trên Windows KHÔNG mở các cổng này, " +
                    "kể cả khi Launch Options đã có -vconsole — nên chờ thêm cũng vô ích.");
                return false;
            }

            if (!announced)
            {
                announced = true;
                Log(
                    AutoConnectLogLevel.Warning,
                    $"Chưa nối được console của CS2 (cổng {_options.VConsolePort}). " +
                    "Nếu game chưa bật thì mở game lên, tool sẽ tự nối. Đang thử lại mỗi 3 giây...");
            }

            await Task.Delay(ReconnectInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<bool> TryConnectAsync(AutoConnectMode kind, CancellationToken cancellationToken)
    {
        var port = kind == AutoConnectMode.VConsole ? _options.VConsolePort : _options.NetconPort;
        SocketConsoleTransport transport = kind == AutoConnectMode.VConsole
            ? new VConsoleTransport(_console.Writer)
            : new NetconTransport(_console.Writer);

        if (!await transport.TryConnectAsync(port, cancellationToken).ConfigureAwait(false))
        {
            await transport.DisposeAsync().ConfigureAwait(false);
            return false;
        }

        _transport = transport;
        _consoleEchoes = false;

        bool synced;
        try
        {
            synced = await SyncConsoleAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ConsoleDisconnectedException)
        {
            await DropTransportAsync().ConfigureAwait(false);
            return false;
        }

        _consoleEchoes = synced;
        Log(
            AutoConnectLogLevel.Success,
            $"Đã nối console qua {transport.Name} (cổng {port})" + (synced ? "." : " — console không vọng lại."));

        if (!synced && kind == AutoConnectMode.Netcon)
        {
            // netcon có thể không mirror output — bật đọc console.log ngay.
            MaybeStartTailFallback(cancellationToken);
        }

        return true;
    }

    /// <summary>Gửi echo mốc và bỏ hết backlog console cũ cho tới khi thấy mốc đó.</summary>
    private async Task<bool> SyncConsoleAsync(CancellationToken cancellationToken)
    {
        await SendAsync($"echo {SentinelSync}", cancellationToken).ConfigureAwait(false);

        var deadline = _clock.Elapsed + SyncTimeout;
        while (_clock.Elapsed < deadline)
        {
            var line = await NextLineAsync(TimeSpan.FromMilliseconds(300), countsAsGameOutput: false, cancellationToken)
                .ConfigureAwait(false);
            if (line is not null && line.Contains(SentinelSync, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private async Task DropTransportAsync()
    {
        if (_transport is { } transport)
        {
            _transport = null;
            await transport.DisposeAsync().ConfigureAwait(false);
        }

        // Xả tín hiệu đứt kết nối còn tồn đọng để lần chạy sau không bị ném nhầm.
        while (_console.Reader.TryRead(out var signal))
        {
            if (!signal.IsDisconnected && signal.Line is { } line)
            {
                LogGameLine(line);
            }
        }
    }

    private async Task<bool> SendAsync(string command, CancellationToken cancellationToken)
    {
        if (_transport is not { } transport)
        {
            return false;
        }

        if (await transport.SendAsync(command, cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        await DropTransportAsync().ConfigureAwait(false);
        return false;
    }

    private async Task<bool> SendConnectAsync(CancellationToken cancellationToken)
    {
        if (_mode == AutoConnectMode.Steam)
        {
            return SteamConnect();
        }

        if (_attempt > 1)
        {
            // Lần thử lại: client có thể còn kẹt ở phiên trước (hộp thoại lỗi, trạng thái
            // đang-kết-nối dở dang) khiến lệnh connect mới bị nuốt — server sẽ không bao
            // giờ thấy retry. disconnect đưa client về idle; vô hại khi đang đứng ở menu.
            await SendAsync("disconnect", cancellationToken).ConfigureAwait(false);
        }

        if (_options.Password.Length > 0)
        {
            await SendAsync($"password \"{SanitizeForConsole(_options.Password)}\"", cancellationToken)
                .ConfigureAwait(false);
        }

        // Mốc phân cách: mọi thứ console in ra TRƯỚC dòng này đều là tàn dư của lượt
        // trước (kể cả thông báo rớt do chính lệnh disconnect ở trên sinh ra). Nhờ vậy
        // lỗi từ chối của lượt hiện tại được xử lý ngay lập tức, không phải chờ hết
        // một cửa sổ thời gian đoán mò.
        await SendAsync($"echo {SentinelAttempt}", cancellationToken).ConfigureAwait(false);

        return await SendAsync($"connect {Server}", cancellationToken).ConfigureAwait(false);
    }

    private async Task SendProbeAsync(CancellationToken cancellationToken)
    {
        await SendAsync($"echo {SentinelBegin}", cancellationToken).ConfigureAwait(false);
        await SendAsync("status", cancellationToken).ConfigureAwait(false);
        await SendAsync($"echo {SentinelEnd}", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Nín thở một nhịp sau dòng báo "đã vào" trước khi ăn mừng.
    ///
    /// Nguyên tắc: <b>tin dòng báo thành công, trừ khi server phản bác</b>. CS2 chuyển
    /// sang trạng thái UI in-game rồi mới bị đá ra với "Server is full", nên dòng báo
    /// thành công một mình không đủ; nhưng bắt buộc <c>status</c> phải xác nhận thì lại
    /// quá đà — một join thật mà status in khác định dạng sẽ bị chối vĩnh viễn.
    /// </summary>
    /// <returns>false chỉ khi server thật sự từ chối trong cửa sổ chờ.</returns>
    private async Task<bool> ConfirmJoinedAsync(CancellationToken cancellationToken)
    {
        // Có kênh vọng lệnh thì hỏi status song song: nó xác nhận sớm là khỏi chờ hết cửa
        // sổ. Không có (chế độ Steam đọc console.log, netcon câm) thì vẫn phải nín thở
        // NGHE — dòng từ chối của server tới SAU dòng báo "đã vào", bỏ qua cửa sổ này là
        // ăn mừng trong khi người chơi vẫn đứng ngoài.
        var canProbe = _consoleEchoes && _mode != AutoConnectMode.Steam;
        if (canProbe)
        {
            await SendProbeAsync(cancellationToken).ConfigureAwait(false);
        }

        var deadline = _clock.Elapsed + JoinConfirmWindow;
        var inProbe = false;
        var probeLines = new List<string>();

        while (_clock.Elapsed < deadline)
        {
            var line = await NextLineAsync(LineWait, countsAsGameOutput: true, cancellationToken)
                .ConfigureAwait(false);
            if (line is null)
            {
                continue;
            }

            // Server chốt hạ trong lúc đang xác nhận ⇒ lời cuối cùng thuộc về nó.
            if (ConsoleLineClassifier.Classify(line) is ConsoleLineKind.ServerFull or ConsoleLineKind.Failure)
            {
                Log(AutoConnectLogLevel.Warning, $"Tưởng đã vào nhưng server từ chối: {line.Trim()}");
                return false;
            }

            if (!canProbe)
            {
                // Không gửi được `status` thì không có mốc sentinel nào để chờ — chỉ nghe
                // ngóng cho hết cửa sổ.
                continue;
            }

            if (line.Contains(SentinelBegin, StringComparison.Ordinal))
            {
                inProbe = true;
                probeLines.Clear();
                continue;
            }

            if (line.Contains(SentinelEnd, StringComparison.Ordinal))
            {
                inProbe = false;
                if (ConsoleLineClassifier.LooksLikeInsideServer(probeLines, _options.Server.Host))
                {
                    return true;
                }

                // status chưa thấy server: có thể chỉ là định dạng khác, chưa phải bằng
                // chứng phủ nhận — chờ nốt cửa sổ xem có dòng từ chối nào không.
                continue;
            }

            if (inProbe)
            {
                probeLines.Add(line);
            }
        }

        return true;
    }

    /// <summary>Kiểm tra trước lần connect đầu tiên xem có sẵn trong server chưa.</summary>
    private async Task<bool> CheckAlreadyConnectedAsync(CancellationToken cancellationToken)
    {
        await SendProbeAsync(cancellationToken).ConfigureAwait(false);

        var deadline = _clock.Elapsed + ProbeTimeout;
        var inProbe = false;
        var probeLines = new List<string>();

        while (_clock.Elapsed < deadline)
        {
            var line = await NextLineAsync(LineWait, countsAsGameOutput: true, cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                continue;
            }

            if (line.Contains(SentinelBegin, StringComparison.Ordinal))
            {
                inProbe = true;
                probeLines.Clear();
            }
            else if (line.Contains(SentinelEnd, StringComparison.Ordinal))
            {
                return ConsoleLineClassifier.LooksLikeInsideServer(probeLines, _options.Server.Host);
            }
            else if (inProbe)
            {
                probeLines.Add(line);
            }
        }

        return false;
    }

    /// <summary>Lấy một dòng console; null nếu hết thời gian chờ.</summary>
    private async Task<string?> NextLineAsync(
        TimeSpan timeout,
        bool countsAsGameOutput,
        CancellationToken cancellationToken)
    {
        ConsoleSignal signal;
        using (var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            wait.CancelAfter(timeout);
            try
            {
                signal = await _console.Reader.ReadAsync(wait.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return null;
            }
        }

        if (signal.IsDisconnected)
        {
            throw new ConsoleDisconnectedException();
        }

        if (countsAsGameOutput)
        {
            _sawGameOutput = true;
        }

        LogGameLine(signal.Line!);
        return signal.Line;
    }

    // ------------------------------------------------------------------ chế độ steam
    /// <summary>
    /// Không nối được kênh console trực tiếp — lui về steam://connect. Gọi lại khi đã ở
    /// chế độ Steam là vô hại, nên mọi nhánh lỗi đều có thể gọi mà không cần tự kiểm tra.
    /// </summary>
    private async Task FallBackToSteamAsync(CancellationToken cancellationToken)
    {
        if (_mode == AutoConnectMode.Steam)
        {
            return;
        }

        Log(
            AutoConnectLogLevel.Warning,
            $"Không nối được kênh console trực tiếp (vconsole {_options.VConsolePort}, " +
            $"netcon {_options.NetconPort}). Chuyển sang chế độ Steam.");

        await SetupSteamModeAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task SetupSteamModeAsync(CancellationToken cancellationToken)
    {
        _mode = AutoConnectMode.Steam;
        StartPopupGuard(cancellationToken);

        if (_popupGuard is { } guard)
        {
            // Chặn popup dựa trên WinEvent hook — phải chờ hook sống hẳn rồi mới được bắn
            // steam://connect đầu tiên, không thì đúng popup đầu tiên lọt lưới.
            await guard.Ready.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        Log(
            AutoConnectLogLevel.Warning,
            "Chế độ Steam dùng steam://connect nên Steam sẽ mở hộp thoại 'Game Info' mỗi lần thử. " +
            (_popupGuard is not null
                ? "Bộ chắn popup đang bật và sẽ chặn hộ bạn."
                : "Bộ chắn popup đang TẮT nên hộp thoại sẽ hiện lên.") +
            " Muốn hoàn toàn không popup: thêm -vconsole vào Launch Options rồi khởi động lại CS2.");

        var path = _options.ConsoleLogPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            path = ConsoleLogLocator.BestGuess(_locator);
        }

        if (path is null)
        {
            Log(AutoConnectLogLevel.Error, "Không tìm thấy thư mục CS2 để đọc console.log. Hãy quét lại ở tab Giới thiệu.");
            return;
        }

        if (!File.Exists(path))
        {
            Log(
                AutoConnectLogLevel.Warning,
                "Chưa thấy console.log. Thêm -condebug vào Launch Options của CS2 (giữ nguyên các tuỳ chọn cũ) " +
                "rồi KHỞI ĐỘNG LẠI game — tool sẽ tự tiếp tục ngay khi file xuất hiện.");

            while (!File.Exists(path))
            {
                await Task.Delay(ConsoleLogWaitInterval, cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(_options.ConsoleLogPath) &&
                    ConsoleLogLocator.FindExisting(_locator) is { } discovered)
                {
                    path = discovered;
                    break;
                }
            }
        }

        StartTail(path, cancellationToken);
    }

    private bool SteamConnect()
    {
        var url = $"steam://connect/{Server}";
        if (_options.Password.Length > 0)
        {
            url += "/" + Uri.EscapeDataString(_options.Password);
        }

        _popupGuard?.Arm();   // phải arm TRƯỚC khi Steam kịp vẽ gì

        try
        {
            using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Log(AutoConnectLogLevel.Error, $"Không mở được {url}: {ex.Message}");
            return false;
        }
    }

    private void StartPopupGuard(CancellationToken cancellationToken)
    {
        if (_popupGuard is not null || !_options.GuardSteamPopups)
        {
            return;
        }

        _popupGuard = SteamPopupGuard.Start(
            Server,
            _options.Server.Host,
            message => Log(AutoConnectLogLevel.Info, message),
            cancellationToken);
    }

    // ------------------------------------------------------------------ console.log
    private void StartTail(string path, CancellationToken cancellationToken)
    {
        if (_tail is not null)
        {
            return;
        }

        try
        {
            _tail = ConsoleLogTail.Start(path, _console.Writer, cancellationToken);
            Log(AutoConnectLogLevel.Info, $"Đang đọc console output từ file: {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log(AutoConnectLogLevel.Error, $"Không đọc được console.log: {ex.Message}");
        }
    }

    /// <summary>Kênh đã nối nhưng không trả về gì — quay sang đọc console.log.</summary>
    private void MaybeStartTailFallback(CancellationToken cancellationToken)
    {
        if (_tail is not null || ConsoleLogLocator.FindExisting(_locator) is not { } path)
        {
            return;
        }

        Log(AutoConnectLogLevel.Warning, "Console không trả về gì qua socket — đọc thêm console.log.");
        StartTail(path, cancellationToken);
    }

    // ------------------------------------------------------------------ tiện ích
    private async Task CelebrateAsync(CancellationToken cancellationToken)
    {
        SetPhase(AutoConnectPhase.Joined);

        var elapsed = _clock.Elapsed;
        Log(
            AutoConnectLogLevel.Success,
            $"ĐÃ VÀO SERVER {Server} sau {_attempt} lần thử " +
            $"({(int)elapsed.TotalMinutes}m{elapsed.Seconds:00}s). GLHF!");

        if (!_options.BeepOnJoin)
        {
            return;
        }

        try
        {
            await Task.Run(
                () =>
                {
                    foreach (var frequency in (int[])[660, 880, 1100])
                    {
                        Console.Beep(frequency, 180);
                    }
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or IOException)
        {
            // Máy không có loa PC — bỏ qua, thông báo trên UI là đủ.
        }
    }

    private void SetPhase(AutoConnectPhase phase)
    {
        _phase = phase;
        _progress.Report(new AutoConnectUpdate
        {
            Phase = phase,
            Attempt = _attempt,
            Transport = TransportName,
        });
    }

    private void Log(AutoConnectLogLevel level, string message)
    {
        var entry = new AutoConnectLogEntry(DateTimeOffset.Now, level, message);
        WriteToFile($"[{entry.TimeText}] TOOL | {message}");

        _progress.Report(new AutoConnectUpdate
        {
            Phase = _phase,
            Attempt = _attempt,
            Transport = TransportName,
            Entry = entry,
        });
    }

    private void LogGameLine(string line)
    {
        WriteToFile($"[{DateTimeOffset.Now:HH:mm:ss}] CS2  | {line}");

        if (!_options.IncludeGameOutput)
        {
            return;
        }

        _progress.Report(new AutoConnectUpdate
        {
            Phase = _phase,
            Attempt = _attempt,
            Transport = TransportName,
            Entry = new AutoConnectLogEntry(DateTimeOffset.Now, AutoConnectLogLevel.Game, line),
        });
    }

    private void OpenLogFile()
    {
        if (string.IsNullOrWhiteSpace(_options.SessionLogPath))
        {
            return;
        }

        try
        {
            var folder = Path.GetDirectoryName(_options.SessionLogPath);
            if (folder is not null)
            {
                Directory.CreateDirectory(folder);
            }

            // BOM để Notepad và các editor cũ đọc đúng tiếng Việt; StreamWriter chỉ ghi
            // preamble khi file đang rỗng nên append nhiều lần vẫn an toàn.
            _logFile = new StreamWriter(_options.SessionLogPath, append: true, Utf8WithBom)
            {
                AutoFlush = true,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Không ghi được log ra file thì vẫn chạy bình thường.
            _logFile = null;
        }
    }

    private void WriteToFile(string line)
    {
        try
        {
            _logFile?.WriteLine(line);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            _logFile = null;
        }
    }

    /// <summary>Bỏ ký tự làm vỡ chuỗi trong console Source (dấu nháy kép, xuống dòng).</summary>
    private static string SanitizeForConsole(string value) =>
        value.Replace("\"", string.Empty, StringComparison.Ordinal)
             .Replace("\r", string.Empty, StringComparison.Ordinal)
             .Replace("\n", string.Empty, StringComparison.Ordinal);

    private static string ModeText(AutoConnectMode mode) => mode switch
    {
        AutoConnectMode.VConsole => "VConsole",
        AutoConnectMode.Netcon => "netcon",
        AutoConnectMode.Steam => "Steam",
        _ => "tự động",
    };
}
