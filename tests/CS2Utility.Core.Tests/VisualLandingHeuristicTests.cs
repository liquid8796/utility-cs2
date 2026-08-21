using System.Diagnostics;
using CS2Utility.Core.Models;
using CS2Utility.Core.Services.BunnyHop;
using Xunit;

namespace CS2Utility.Core.Tests;

public sealed class VisualLandingHeuristicTests
{
    private const int Width = 160;
    private const int Height = 90;

    [Fact]
    public void Analyze_TwoFallingFramesThenSettle_ReportsBoundedContactLikely()
    {
        var heuristic = new VisualLandingHeuristic();
        var timestamp = Stopwatch.GetTimestamp();
        var frame = CreateTexturedFrame(seed: 17);

        AssertUnknown(heuristic.Analyze(frame, Width, Height, timestamp));

        frame = Shift(frame, dx: 0, dy: -2);
        AssertUnknown(heuristic.Analyze(frame, Width, Height, timestamp += FrameTicks(30)));

        frame = Shift(frame, dx: 0, dy: -2);
        AssertUnknown(heuristic.Analyze(frame, Width, Height, timestamp += FrameTicks(30)));

        var observation = heuristic.Analyze((byte[])frame.Clone(), Width, Height, timestamp += FrameTicks(30));

        Assert.Equal(VisualLandingState.ContactLikely, observation.State);
        Assert.True(observation.IsContactLikely);
        Assert.True(observation.IsSupported);
        Assert.True(observation.IsValid);
        Assert.InRange(observation.Confidence, 0.85, 1);
        Assert.Equal("contact-transition", observation.DiagnosticCode);
    }

    [Fact]
    public void Analyze_HorizontalPanThenSettle_DoesNotReportContact()
    {
        var heuristic = new VisualLandingHeuristic();
        var timestamp = Stopwatch.GetTimestamp();
        var frame = CreateTexturedFrame(seed: 23);

        AssertUnknown(heuristic.Analyze(frame, Width, Height, timestamp));

        frame = Shift(frame, dx: 2, dy: 0);
        AssertUnknown(heuristic.Analyze(frame, Width, Height, timestamp += FrameTicks(30)));

        frame = Shift(frame, dx: 2, dy: 0);
        AssertUnknown(heuristic.Analyze(frame, Width, Height, timestamp += FrameTicks(30)));

        var observation = heuristic.Analyze((byte[])frame.Clone(), Width, Height, timestamp += FrameTicks(30));

        AssertUnknown(observation);
        Assert.True(observation.IsValid);
    }

    [Fact]
    public void Analyze_AmbiguousRepeatingTranslation_DoesNotReportContact()
    {
        var heuristic = new VisualLandingHeuristic();
        var timestamp = Stopwatch.GetTimestamp();
        var frame = CreateRepeatingFrame();

        AssertUnknown(heuristic.Analyze(frame, Width, Height, timestamp));
        frame = Shift(frame, dx: 0, dy: -2);
        AssertUnknown(heuristic.Analyze(frame, Width, Height, timestamp += FrameTicks(30)));
        frame = Shift(frame, dx: 0, dy: -2);
        AssertUnknown(heuristic.Analyze(frame, Width, Height, timestamp += FrameTicks(30)));

        var observation = heuristic.Analyze((byte[])frame.Clone(), Width, Height, timestamp += FrameTicks(30));

        AssertUnknown(observation);
        Assert.NotEqual("contact-transition", observation.DiagnosticCode);
    }

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)128)]
    [InlineData((byte)255)]
    public void Analyze_BlackOrLowTextureFrame_ResetsAndReturnsInvalid(byte value)
    {
        var heuristic = new VisualLandingHeuristic();
        var frame = Enumerable.Repeat(value, Width * Height).ToArray();

        var observation = heuristic.Analyze(frame, Width, Height, Stopwatch.GetTimestamp());

        AssertUnknown(observation);
        Assert.True(observation.IsSupported);
        Assert.False(observation.IsValid);
        Assert.Equal("low-texture-frame", observation.DiagnosticCode);
    }

    [Fact]
    public void Analyze_UnrelatedFrame_RejectsSceneCutAndWarmsUpAgain()
    {
        var heuristic = new VisualLandingHeuristic();
        var timestamp = Stopwatch.GetTimestamp();

        AssertUnknown(heuristic.Analyze(CreateTexturedFrame(seed: 31), Width, Height, timestamp));

        var cut = heuristic.Analyze(
            CreateTexturedFrame(seed: 99),
            Width,
            Height,
            timestamp += FrameTicks(30));

        AssertUnknown(cut);
        Assert.False(cut.IsValid);
        Assert.Equal("scene-cut", cut.DiagnosticCode);

        var afterCut = heuristic.Analyze(
            CreateTexturedFrame(seed: 99),
            Width,
            Height,
            timestamp + FrameTicks(30));

        AssertUnknown(afterCut);
        Assert.True(afterCut.IsValid);
        Assert.Equal("tracking-unknown", afterCut.DiagnosticCode);
    }

    [Fact]
    public void Analyze_StaleFrame_RejectsMotionHistory()
    {
        var heuristic = new VisualLandingHeuristic();
        var timestamp = Stopwatch.GetTimestamp();
        var frame = CreateTexturedFrame(seed: 41);

        AssertUnknown(heuristic.Analyze(frame, Width, Height, timestamp));

        var stale = heuristic.Analyze(
            Shift(frame, dx: 0, dy: -2),
            Width,
            Height,
            timestamp + FrameTicks(150));

        AssertUnknown(stale);
        Assert.False(stale.IsValid);
        Assert.Equal("stale-frame", stale.DiagnosticCode);
    }

    [Fact]
    public void Reset_DiscardsAnIncompleteFallingRun()
    {
        var heuristic = new VisualLandingHeuristic();
        var timestamp = Stopwatch.GetTimestamp();
        var frame = CreateTexturedFrame(seed: 53);

        AssertUnknown(heuristic.Analyze(frame, Width, Height, timestamp));
        frame = Shift(frame, dx: 0, dy: -2);
        AssertUnknown(heuristic.Analyze(frame, Width, Height, timestamp += FrameTicks(30)));
        frame = Shift(frame, dx: 0, dy: -2);
        AssertUnknown(heuristic.Analyze(frame, Width, Height, timestamp += FrameTicks(30)));

        heuristic.Reset();

        var afterReset = heuristic.Analyze((byte[])frame.Clone(), Width, Height, timestamp + FrameTicks(30));
        AssertUnknown(afterReset);
        Assert.Equal("warming-up", afterReset.DiagnosticCode);
    }

    [Fact]
    public void Observation_RejectsOutOfRangeConfidenceAndInvalidContact()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new VisualLandingObservation(
                VisualLandingState.Unknown,
                confidence: 1.01,
                timestamp: 1,
                isSupported: true,
                isValid: true));

        Assert.Throws<ArgumentException>(
            () => new VisualLandingObservation(
                VisualLandingState.ContactLikely,
                confidence: 0.9,
                timestamp: 1,
                isSupported: true,
                isValid: false));
    }

    private static void AssertUnknown(VisualLandingObservation observation)
    {
        Assert.Equal(VisualLandingState.Unknown, observation.State);
        Assert.False(observation.IsContactLikely);
        Assert.Equal(0, observation.Confidence);
    }

    private static long FrameTicks(int milliseconds) =>
        checked((long)Math.Ceiling(Stopwatch.Frequency * milliseconds / 1000d));

    private static byte[] CreateTexturedFrame(int seed)
    {
        var random = new Random(seed);
        var frame = new byte[Width * Height];
        random.NextBytes(frame);
        return frame;
    }

    private static byte[] CreateRepeatingFrame()
    {
        var frame = new byte[Width * Height];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var band = y % 4 < 2 ? 35 : 215;
                frame[(y * Width) + x] = (byte)Math.Clamp(band + (x % 7), 0, 255);
            }
        }

        return frame;
    }

    /// <summary>
    /// Dịch nội dung theo (dx,dy); viền được kéo dài để ROI trung tâm vẫn có cặp pixel
    /// chính xác cho block matcher và không tạo scene cut giả.
    /// </summary>
    private static byte[] Shift(byte[] source, int dx, int dy)
    {
        var shifted = new byte[source.Length];
        for (var y = 0; y < Height; y++)
        {
            var sourceY = Math.Clamp(y - dy, 0, Height - 1);
            for (var x = 0; x < Width; x++)
            {
                var sourceX = Math.Clamp(x - dx, 0, Width - 1);
                shifted[(y * Width) + x] = source[(sourceY * Width) + sourceX];
            }
        }

        return shifted;
    }
}
