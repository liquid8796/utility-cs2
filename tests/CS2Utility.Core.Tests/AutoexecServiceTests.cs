using CS2Utility.Core.Services;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class AutoexecServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _cfgPath;
    private readonly AutoexecService _service = new();

    public AutoexecServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "cs2utility-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _cfgPath = Path.Combine(_tempDir, "autoexec.cfg");
    }

    public void Dispose() => Directory.Delete(_tempDir, recursive: true);

    [Fact]
    public void WriteSection_CreatesFileWithMarkers()
    {
        var result = _service.WriteSection(_cfgPath, "PERF", ["fps_max 240"]);

        Assert.True(result.Success);
        var content = File.ReadAllText(_cfgPath);
        Assert.Contains("CS2Utility:PERF >>>", content);
        Assert.Contains("fps_max 240", content);
        Assert.Contains("<<< CS2Utility:PERF <<<", content);
    }

    [Fact]
    public void WriteSection_ReplacesExistingSection_PreservesUserContent()
    {
        File.WriteAllText(_cfgPath, "// config cua toi\nsensitivity 1.2\n");

        _service.WriteSection(_cfgPath, "PERF", ["fps_max 240"]);
        _service.WriteSection(_cfgPath, "PERF", ["fps_max 400"]);

        var content = File.ReadAllText(_cfgPath);
        Assert.Contains("sensitivity 1.2", content);
        Assert.Contains("fps_max 400", content);
        Assert.DoesNotContain("fps_max 240", content);
        // Marker chỉ xuất hiện một lần — không nhân đôi section
        Assert.Single(SplitOccurrences(content, AutoexecService.SectionBegin("PERF")));
    }

    [Fact]
    public void WriteSection_TwoDifferentSections_Coexist()
    {
        _service.WriteSection(_cfgPath, "PERF", ["fps_max 240"]);
        _service.WriteSection(_cfgPath, "BHOP", ["bind \"mwheeldown\" \"+jump\""]);

        var content = File.ReadAllText(_cfgPath);
        Assert.Contains("CS2Utility:PERF", content);
        Assert.Contains("CS2Utility:BHOP", content);
        Assert.Contains("fps_max 240", content);
        Assert.Contains("mwheeldown", content);
    }

    [Fact]
    public void RemoveSection_RemovesOnlyTargetSection()
    {
        File.WriteAllText(_cfgPath, "sensitivity 1.2\n");
        _service.WriteSection(_cfgPath, "PERF", ["fps_max 240"]);
        _service.WriteSection(_cfgPath, "BHOP", ["bind \"mwheeldown\" \"+jump\""]);

        var result = _service.RemoveSection(_cfgPath, "BHOP");

        Assert.True(result.Success);
        var content = File.ReadAllText(_cfgPath);
        Assert.Contains("sensitivity 1.2", content);
        Assert.Contains("fps_max 240", content);
        Assert.DoesNotContain("mwheeldown", content);
    }

    [Fact]
    public void RemoveSection_MissingFile_ReportsNothingToDo()
    {
        var result = _service.RemoveSection(_cfgPath, "BHOP");

        Assert.True(result.Success);
        Assert.False(File.Exists(_cfgPath));
    }

    [Fact]
    public void WriteSection_CreatesBackup_WhenFileExists()
    {
        File.WriteAllText(_cfgPath, "sensitivity 1.2\n");

        _service.WriteSection(_cfgPath, "PERF", ["fps_max 240"]);

        Assert.Single(Directory.GetFiles(_tempDir, "*.bak"));
    }

    private static IEnumerable<int> SplitOccurrences(string text, string token)
    {
        var index = 0;
        while ((index = text.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
        {
            yield return index;
            index += token.Length;
        }
    }
}
