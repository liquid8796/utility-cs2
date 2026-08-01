using CS2Utility.Core.Services;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class VideoConfigServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _videoPath;
    // Giả lập "game không chạy" để test không phụ thuộc trạng thái máy
    private readonly VideoConfigService _service = new(isCs2Running: () => false);

    private const string SampleVideoConfig =
        """
        "video.cfg"
        {
        	"setting.defaultres"		"1920"
        	"setting.defaultresheight"		"1080"
        	"setting.shaderquality"		"1"
        	"setting.videocfg_shadow_quality"		"2"
        	"setting.videocfg_texture_detail"		"2"
        }
        """;

    public VideoConfigServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "cs2utility-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _videoPath = Path.Combine(_tempDir, "cs2_video.txt");
        File.WriteAllText(_videoPath, SampleVideoConfig);
    }

    public void Dispose() => Directory.Delete(_tempDir, recursive: true);

    [Fact]
    public void Apply_UpdatesExistingKeys_PreservesLayout()
    {
        var result = _service.Apply([_videoPath], new Dictionary<string, string>
        {
            ["setting.videocfg_shadow_quality"] = "0",
            ["setting.shaderquality"] = "0",
        });

        Assert.True(result.Success);
        var content = File.ReadAllText(_videoPath);
        Assert.Contains("\"setting.videocfg_shadow_quality\"\t\t\"0\"", content);
        Assert.Contains("\"setting.shaderquality\"\t\t\"0\"", content);
        // Khoá không đụng tới giữ nguyên
        Assert.Contains("\"setting.defaultres\"\t\t\"1920\"", content);
    }

    [Fact]
    public void Apply_ReportsMissingKeys_WithoutWritingThem()
    {
        var result = _service.Apply([_videoPath], new Dictionary<string, string>
        {
            ["setting.videocfg_texture_detail"] = "0",
            ["setting.khoa_khong_ton_tai"] = "9",
        });

        Assert.True(result.Success);
        Assert.Contains("setting.khoa_khong_ton_tai", result.Message);
        Assert.DoesNotContain("khoa_khong_ton_tai", File.ReadAllText(_videoPath));
    }

    [Fact]
    public void Apply_RefusesWhenGameIsRunning()
    {
        var service = new VideoConfigService(isCs2Running: () => true);
        var original = File.ReadAllText(_videoPath);

        var result = service.Apply([_videoPath], new Dictionary<string, string> { ["setting.shaderquality"] = "0" });

        Assert.False(result.Success);
        Assert.Equal(original, File.ReadAllText(_videoPath));
    }

    [Fact]
    public void Apply_NoFiles_Fails()
    {
        var result = _service.Apply([], new Dictionary<string, string> { ["setting.shaderquality"] = "0" });

        Assert.False(result.Success);
    }

    [Fact]
    public void Apply_CreatesBackup()
    {
        _service.Apply([_videoPath], new Dictionary<string, string> { ["setting.shaderquality"] = "0" });

        Assert.Single(Directory.GetFiles(_tempDir, "*.bak"));
    }
}
