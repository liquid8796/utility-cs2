using CS2Utility.Core.Services.AutoConnect;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class ConsoleLineClassifierTests
{
    [Theory]
    [InlineData("Server is full.")]
    [InlineData("Disconnect: NETWORK_DISCONNECT_SERVERFULL")]
    [InlineData("RejectServerFull")]
    public void Classify_ServerFull(string line) =>
        Assert.Equal(ConsoleLineKind.ServerFull, ConsoleLineClassifier.Classify(line));

    [Theory]
    [InlineData("SignonState_Full")]
    [InlineData("ChangeGameUIState: CSGO_GAME_UI_STATE_MAINMENU -> CSGO_GAME_UI_STATE_INGAME")]
    [InlineData("Client fully connected")]
    public void Classify_Success(string line) =>
        Assert.Equal(ConsoleLineKind.Success, ConsoleLineClassifier.Classify(line));

    [Theory]
    [InlineData("Connection failed after 4 retries.")]
    [InlineData("Bad password")]
    [InlineData("Disconnected from server")]
    public void Classify_Failure(string line) =>
        Assert.Equal(ConsoleLineKind.Failure, ConsoleLineClassifier.Classify(line));

    [Theory]
    [InlineData("Connecting to 103.90.1.5:27015...")]
    [InlineData("Precache: models/weapons/v_rif_ak47.vmdl")]
    [InlineData("SpawnGroup: loading")]
    public void Classify_Progress(string line) =>
        Assert.Equal(ConsoleLineKind.Progress, ConsoleLineClassifier.Classify(line));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Some unrelated console spam")]
    public void Classify_Other(string line) =>
        Assert.Equal(ConsoleLineKind.Other, ConsoleLineClassifier.Classify(line));

    [Fact]
    public void Classify_ServerFull_WinsOverGenericFailure()
    {
        // Dòng này khớp cả mẫu "reject" lẫn "serverfull" — phải ưu tiên báo server đầy
        // để người dùng thấy đúng lý do đang chờ.
        Assert.Equal(
            ConsoleLineKind.ServerFull,
            ConsoleLineClassifier.Classify("RejectConnection: NETWORK_DISCONNECT_SERVERFULL"));
    }

    [Fact]
    public void Classify_SignonStateFull_WinsOverProgress()
    {
        // "signonstate" nằm trong nhóm progress, "signonstate_full" là dấu hiệu đã vào.
        Assert.Equal(ConsoleLineKind.Success, ConsoleLineClassifier.Classify("SIGNONSTATE_FULL"));
    }

    [Theory]
    // Trích nguyên văn console.log của CS2: mỗi lệnh `connect` khiến engine tháo phiên
    // đang chạy (map nền ở menu chạy trên listen server loopback) TRƯỚC khi client gửi
    // gói nào tới server. Tràng dòng đó nói về máy mình, không phải về server đang nhắm.
    [InlineData("[Client] Disconnecting from server: NETWORK_DISCONNECT_LOOPDEACTIVATE")]
    [InlineData("[SteamNetSockets] [#4015477126 pipe 'WhosYourDaddy'] closed by peer (2055): NETWORK_DISCONNECT_LOOPDEACTIVATE")]
    [InlineData("[Server] SV:  Server shutting down: NETWORK_DISCONNECT_LOOPDEACTIVATE (55)")]
    [InlineData("[Server] Disconnect client 'WhosYourDaddy' from server: NETWORK_DISCONNECT_SHUTDOWN (Server shutdown)")]
    [InlineData("[NetSteamConn] Closing Steam Net Connection on socket 'server' to loopback:0, handle #4015477126 (1001 NETWORK_DISCONNECT_SHUTDOWN)")]
    // Sau khi bị từ chối, CS2 quay về menu và dựng lại listen server nội bộ — những dòng
    // dưới đây trông y hệt một lần vào server thành công.
    [InlineData("[Client] CL:  Connected to 'loopback:1'")]
    [InlineData("[Server] SV:  1 player server started")]
    [InlineData("[Networking] Connected loopback client=6f127189@loopback:1 <-> server=6f563848@loopback:0")]
    public void Classify_LocalSessionNoise_IsIgnored(string line) =>
        Assert.Equal(ConsoleLineKind.Other, ConsoleLineClassifier.Classify(line));

    [Fact]
    public void Classify_SignonFullToNone_IsNotSuccess()
    {
        // Chính là dòng gây báo nhầm "đã vào server" khi server đầy: đây là lúc RỜI phiên
        // cũ (FULL -> NONE), in ra trước cả khi client gửi gói connect đầu tiên.
        const string line = "[SignonState] Client 0 'WhosYourDaddy' signon state SIGNONSTATE_FULL -> SIGNONSTATE_NONE";

        Assert.NotEqual(ConsoleLineKind.Success, ConsoleLineClassifier.Classify(line));
    }

    [Fact]
    public void Classify_SignonFullOnLocalListenServer_IsNotSuccess() =>
        // Mặt còn lại của cùng một cái bẫy: listen server nội bộ (map nền ở menu) cũng
        // đưa client của chính mình lên FULL — không liên quan gì tới server đang nhắm.
        Assert.Equal(
            ConsoleLineKind.Other,
            ConsoleLineClassifier.Classify(
                "[SignonState] Client 0 'WhosYourDaddy' signon state SIGNONSTATE_NEW -> SIGNONSTATE_FULL"));

    [Fact]
    public void Classify_ClientReachingSignonFull_IsSuccess() =>
        // Còn đây mới là mình vào được thật: dòng của phía client (CL:), đích đến là FULL.
        Assert.Equal(
            ConsoleLineKind.Success,
            ConsoleLineClassifier.Classify(
                "[SignonState] CL:  signon state SIGNONSTATE_PRESPAWN -> SIGNONSTATE_FULL"));

    [Fact]
    public void Classify_RejectServerFull_SurvivesLocalSessionFilter() =>
        // Câu trả lời thật của server tới sau tràng dòng tháo phiên — không được lọc nhầm.
        Assert.Equal(
            ConsoleLineKind.ServerFull,
            ConsoleLineClassifier.Classify(
                "[Client] Disconnected from server: NETWORK_DISCONNECT_REJECT_SERVERFULL " +
                "(Failed to connect to 74.91.124.21:27015. (2135) NETWORK_DISCONNECT_REJECT_SERVERFULL)"));

    [Theory]
    [InlineData("[SignonState] CL:  CNetworkGameClient::OnSwitchLoopModeFinished( remoteconnect : success )")]
    [InlineData("[SignonState] CL:  CNetworkGameClient::OnSwitchLoopModeFinished( game : success )")]
    public void IsConnectionProgress_SignonStateLabelAlone_IsNotTrusted(string line) =>
        // Nhãn "[SignonState]" bám vào cả tiếng ồn chuyển loop ở menu; chỉ token
        // SIGNONSTATE_<trạng thái> mới là dấu hiệu tải map thật.
        Assert.False(ConsoleLineClassifier.IsConnectionProgress(line, "103.90.1.5"));

    [Theory]
    [InlineData("CPlayerVoiceListener::PostSpawnGroupUnload()")]
    [InlineData("[HostStateManager] Host activate: Idle (levelload)")]
    public void IsConnectionProgress_TeardownLookingLikeMapLoad_IsNotTrusted(string line) =>
        // Tháo map cũ và quay về menu cũng khớp "spawngroup" / "host activate" như lúc tải
        // map thật. Tin chúng là mỗi lượt thử được gia hạn 30s dù server đã im từ lâu.
        Assert.False(ConsoleLineClassifier.IsConnectionProgress(line, "103.90.1.5"));

    [Fact]
    public void IsConnectionProgress_RealMapLoad_IsStillTrusted() =>
        Assert.True(ConsoleLineClassifier.IsConnectionProgress("SpawnGroup: loading resources", "103.90.1.5"));

    [Fact]
    public void IsConnectionProgress_LocalSessionLineNamingHost_IsNotTrusted() =>
        Assert.False(ConsoleLineClassifier.IsConnectionProgress(
            "[NetSteamConn] Removing Steam Net Connection for loopback:1, handle #1794395251", "103.90.1.5"));

    [Theory]
    [InlineData("Precache: models/weapons/v_rif_ak47.vmdl")]
    [InlineData("SignonState_PreSpawn")]
    [InlineData("Downloading map de_dust2")]
    [InlineData("SpawnGroup: loading resources")]
    public void IsConnectionProgress_StrongLoadSignals_AreTrusted(string line) =>
        Assert.True(ConsoleLineClassifier.IsConnectionProgress(line, "103.90.1.5"));

    [Theory]
    [InlineData("Loading addons: none")]
    [InlineData("[SteamNetworkingSockets] Connected to Steam servers")]
    [InlineData("Connecting to 10.0.0.9:27015...")]
    public void IsConnectionProgress_IdleMenuChatter_IsNotTrusted(string line) =>
        // CS2 nhả những dòng này đều đặn ở menu — tin chúng thì lượt thử bị kéo dài vô ích.
        Assert.False(ConsoleLineClassifier.IsConnectionProgress(line, "103.90.1.5"));

    [Fact]
    public void IsConnectionProgress_LineNamingTargetServer_IsTrusted() =>
        Assert.True(ConsoleLineClassifier.IsConnectionProgress("Connecting to 103.90.1.5:27015...", "103.90.1.5"));

    [Fact]
    public void LooksLikeInsideServer_StatusOutputWithIp_IsHit()
    {
        string[] statusLines =
        [
            "hostname: Community Server",
            "udp/ip  : 103.90.1.5:27015",
            "players : 24 humans",
        ];

        Assert.True(ConsoleLineClassifier.LooksLikeInsideServer(statusLines, "103.90.1.5"));
    }

    [Fact]
    public void LooksLikeInsideServer_ConnectingLine_IsNotHit()
    {
        // "Connecting to <ip>" xuất hiện trước khi vào được — không được tính là thành công.
        string[] statusLines = ["Connecting to 103.90.1.5:27015..."];

        Assert.False(ConsoleLineClassifier.LooksLikeInsideServer(statusLines, "103.90.1.5"));
    }

    [Fact]
    public void LooksLikeInsideServer_OtherServerIp_IsNotHit()
    {
        string[] statusLines = ["udp/ip  : 10.0.0.1:27015"];

        Assert.False(ConsoleLineClassifier.LooksLikeInsideServer(statusLines, "103.90.1.5"));
    }

    [Theory]
    [InlineData("RejectConnection: 103.90.1.5:27015 NETWORK_DISCONNECT_SERVERFULL")]
    [InlineData("Disconnect: 103.90.1.5:27015 Server is full.")]
    [InlineData("103.90.1.5:27015 server is full")]
    [InlineData("Kicked from 103.90.1.5:27015 — connection timed out")]
    [InlineData("[Server] Kicked from 103.90.1.5:27015 — banned")]
    [InlineData("[Server] 103.90.1.5:27015 timed out")]
    public void LooksLikeInsideServer_BadNewsMentioningServer_IsNotHit(string line) =>
        // Dòng có IP server nhưng là tin xấu — tin nhầm là báo "đã vào" trong khi bị đá ra.
        Assert.False(ConsoleLineClassifier.LooksLikeInsideServer([line], "103.90.1.5"));
}
