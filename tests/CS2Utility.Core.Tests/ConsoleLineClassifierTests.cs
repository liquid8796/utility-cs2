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
}
