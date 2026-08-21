using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services.BunnyHop;

/// <summary>
/// Prototype screen-only: chụp client area của cửa sổ CS2 foreground bằng GDI,
/// thu nhỏ ngay xuống ảnh luma và chỉ giữ vài khung hình trong RAM. DirectX/exclusive
/// fullscreen có thể trả khung đen; trường hợp đó luôn fail-safe về Unknown.
/// </summary>
public sealed class WindowsVisualLandingEstimator : IVisualLandingEstimator
{
    private const int CaptureWidth = 160;
    private const int CaptureHeight = 90;
    private const int MinimumClientWidth = 640;
    private const int MinimumClientHeight = 360;
    private const int WindowTitleCapacity = 256;

    private readonly object _gate = new();
    private readonly VisualLandingHeuristic _heuristic = new();

    private IntPtr _cachedWindow;
    private uint _cachedProcessId;
    private bool _cachedIsCs2;
    private int _resetRequested;

    public VisualLandingObservation Analyze()
    {
        var timestamp = Stopwatch.GetTimestamp();
        if (!OperatingSystem.IsWindows())
        {
            return VisualLandingObservation.Unknown(timestamp, isSupported: false, isValid: false, "platform-unsupported");
        }

        // Không xếp hàng thêm ThreadPool work nếu một GDI capture cũ bị treo.
        // Engine sẽ tiếp tục nhịp nền và thử lại ở mẫu sau.
        if (!Monitor.TryEnter(_gate))
        {
            return VisualLandingObservation.Unknown(timestamp, isSupported: true, isValid: false, "analysis-busy");
        }

        try
        {
            try
            {
                ApplyPendingReset();
                var window = GetForegroundWindow();
                if (window == IntPtr.Zero || !IsCs2Window(window))
                {
                    _heuristic.Reset();
                    return VisualLandingObservation.Unknown(timestamp, isSupported: true, isValid: false, "cs2-not-foreground");
                }

                if (!TryCaptureLuma(window, out var luma, out var diagnosticCode))
                {
                    _heuristic.Reset();
                    return VisualLandingObservation.Unknown(timestamp, isSupported: true, isValid: false, diagnosticCode);
                }

                if (Interlocked.Exchange(ref _resetRequested, 0) != 0)
                {
                    _heuristic.Reset();
                    return VisualLandingObservation.Unknown(timestamp, isSupported: true, isValid: false, "reset-during-capture");
                }

                return _heuristic.Analyze(luma, CaptureWidth, CaptureHeight, timestamp);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Bộ ước lượng là tính năng phụ: capture/GDI/process lookup hỏng không được
                // phép làm dừng engine đang giữ trách nhiệm nhả input an toàn.
                _heuristic.Reset();
                return VisualLandingObservation.Unknown(timestamp, isSupported: true, isValid: false, "capture-exception");
            }
        }
        finally
        {
            Monitor.Exit(_gate);
        }
    }

    public void Reset()
    {
        // Reset nằm trên đường mất focus/shutdown nên không được chờ một GDI capture
        // đang chậm. Generation trong engine sẽ bỏ kết quả cũ; lần Analyze kế tiếp
        // áp dụng cờ này trước khi dùng history.
        if (!Monitor.TryEnter(_gate))
        {
            Volatile.Write(ref _resetRequested, 1);
            return;
        }

        try
        {
            Interlocked.Exchange(ref _resetRequested, 0);
            _heuristic.Reset();
        }
        finally
        {
            Monitor.Exit(_gate);
        }
    }

    private bool IsCs2Window(IntPtr window)
    {
        _ = GetWindowThreadProcessId(window, out var processId);
        // Chỉ cache kết quả dương. Title có thể tạm rỗng khi CS2 vừa tạo cửa sổ;
        // cache false vô hạn sẽ khiến visual estimator không bao giờ tự phục hồi.
        if (window == _cachedWindow && processId == _cachedProcessId && _cachedIsCs2)
        {
            return true;
        }

        _cachedWindow = window;
        _cachedProcessId = processId;
        _cachedIsCs2 = false;

        if (processId == 0)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById(checked((int)processId));
            if (!process.ProcessName.Equals("cs2", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }

        var title = new StringBuilder(WindowTitleCapacity);
        _cachedIsCs2 = GetWindowText(window, title, title.Capacity) > 0 &&
                       title.ToString().Contains("Counter-Strike 2", StringComparison.OrdinalIgnoreCase);
        return _cachedIsCs2;
    }

    private void ApplyPendingReset()
    {
        if (Interlocked.Exchange(ref _resetRequested, 0) != 0)
        {
            _heuristic.Reset();
        }
    }

    private static bool TryCaptureLuma(IntPtr window, out byte[] luma, out string diagnosticCode)
    {
        luma = [];
        diagnosticCode = "capture-failed";

        if (!GetClientRect(window, out var clientRect))
        {
            diagnosticCode = "client-rect-unavailable";
            return false;
        }

        var sourceWidth = clientRect.Right - clientRect.Left;
        var sourceHeight = clientRect.Bottom - clientRect.Top;
        if (sourceWidth < MinimumClientWidth || sourceHeight < MinimumClientHeight)
        {
            diagnosticCode = "client-area-too-small";
            return false;
        }

        var sourceDc = GetDC(window);
        if (sourceDc == IntPtr.Zero)
        {
            diagnosticCode = "window-dc-unavailable";
            return false;
        }

        IntPtr memoryDc = IntPtr.Zero;
        IntPtr bitmap = IntPtr.Zero;
        IntPtr previousObject = IntPtr.Zero;

        try
        {
            memoryDc = CreateCompatibleDC(sourceDc);
            if (memoryDc == IntPtr.Zero)
            {
                diagnosticCode = "memory-dc-unavailable";
                return false;
            }

            var bitmapInfo = new BitmapInfo
            {
                Header = new BitmapInfoHeader
                {
                    Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                    Width = CaptureWidth,
                    // Âm để DIB có thứ tự top-down, khỏi phải lật ảnh sau capture.
                    Height = -CaptureHeight,
                    Planes = 1,
                    BitCount = 32,
                    Compression = BitmapCompressionRgb,
                },
            };

            bitmap = CreateDIBSection(sourceDc, ref bitmapInfo, DibRgbColors, out var bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero || bits == IntPtr.Zero)
            {
                diagnosticCode = "dib-unavailable";
                return false;
            }

            previousObject = SelectObject(memoryDc, bitmap);
            if (previousObject == IntPtr.Zero || previousObject == InvalidGdiHandle)
            {
                diagnosticCode = "dib-select-failed";
                return false;
            }

            _ = SetStretchBltMode(memoryDc, StretchModeHalftone);
            if (!StretchBlt(
                    memoryDc,
                    0,
                    0,
                    CaptureWidth,
                    CaptureHeight,
                    sourceDc,
                    0,
                    0,
                    sourceWidth,
                    sourceHeight,
                    RasterSourceCopy | RasterCaptureBlt))
            {
                diagnosticCode = "stretch-blit-failed";
                return false;
            }

            var bgra = new byte[CaptureWidth * CaptureHeight * 4];
            Marshal.Copy(bits, bgra, 0, bgra.Length);

            luma = new byte[CaptureWidth * CaptureHeight];
            for (var sourceIndex = 0; sourceIndex < bgra.Length; sourceIndex += 4)
            {
                var targetIndex = sourceIndex / 4;
                var blue = bgra[sourceIndex];
                var green = bgra[sourceIndex + 1];
                var red = bgra[sourceIndex + 2];

                // Xấp xỉ BT.601 bằng số nguyên; alpha bị bỏ qua.
                luma[targetIndex] = (byte)((29 * blue + 150 * green + 77 * red + 128) >> 8);
            }

            diagnosticCode = "ok";
            return true;
        }
        finally
        {
            if (previousObject != IntPtr.Zero && previousObject != InvalidGdiHandle && memoryDc != IntPtr.Zero)
            {
                _ = SelectObject(memoryDc, previousObject);
            }

            if (bitmap != IntPtr.Zero)
            {
                _ = DeleteObject(bitmap);
            }

            if (memoryDc != IntPtr.Zero)
            {
                _ = DeleteDC(memoryDc);
            }

            _ = ReleaseDC(window, sourceDc);
        }
    }

    private const uint DibRgbColors = 0;
    private const uint BitmapCompressionRgb = 0;
    private const int StretchModeHalftone = 4;
    private const uint RasterSourceCopy = 0x00CC0020;
    private const uint RasterCaptureBlt = 0x40000000;
    private static readonly IntPtr InvalidGdiHandle = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ColorsUsed;
        public uint ColorsImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Colors;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextW")]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int maximumCount);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr window, out NativeRect rectangle);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(
        IntPtr deviceContext,
        ref BitmapInfo bitmapInfo,
        uint usage,
        out IntPtr bits,
        IntPtr section,
        uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr deviceContext, IntPtr gdiObject);

    [DllImport("gdi32.dll")]
    private static extern int SetStretchBltMode(IntPtr deviceContext, int mode);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StretchBlt(
        IntPtr destination,
        int xDestination,
        int yDestination,
        int destinationWidth,
        int destinationHeight,
        IntPtr source,
        int xSource,
        int ySource,
        int sourceWidth,
        int sourceHeight,
        uint rasterOperation);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr gdiObject);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr deviceContext);
}

/// <summary>
/// Heuristic thuần, package-free. Nó chỉ tìm một mẫu hẹp: ít nhất hai khung hình
/// có dịch chuyển dọc xuống-air rõ, theo sau bởi một khung hình đứng/reverse ổn định.
/// Mọi trường hợp mơ hồ đều trả Unknown để nhịp nền vẫn là nguồn quyết định chính.
/// </summary>
internal sealed class VisualLandingHeuristic
{
    private const int MaximumShift = 4;
    private const int SampleStride = 2;
    private const double MinimumVariance = 120;
    private const double MinimumGradient = 4;
    private const double SceneCutError = 36;
    private const double MaximumFallingMatchError = 14;
    private const double MaximumContactMatchError = 18;
    private const double MinimumTranslationUniqueness = 0.15;
    private const int RequiredFallingFrames = 2;
    private static readonly TimeSpan MaximumFrameGap = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan ContactRefractory = TimeSpan.FromMilliseconds(90);

    private byte[]? _previous;
    private int _width;
    private int _height;
    private long _previousTimestamp;
    private long _lastContactTimestamp;
    private int _fallingFrames;
    private int _previousVerticalShift;
    private double _fallingMatchQuality;

    internal VisualLandingObservation Analyze(byte[] luma, int width, int height, long timestamp)
    {
        ArgumentNullException.ThrowIfNull(luma);
        if (width < 32 || height < 24 || luma.Length != checked(width * height))
        {
            throw new ArgumentException("Khung luma không khớp kích thước.", nameof(luma));
        }

        var stats = ComputeStats(luma, width, height);
        if (stats.Mean is < 6 or > 249 || stats.Variance < MinimumVariance || stats.Gradient < MinimumGradient)
        {
            Reset();
            return VisualLandingObservation.Unknown(timestamp, isSupported: true, isValid: false, "low-texture-frame");
        }

        if (_previous is null)
        {
            SetPrevious(luma, width, height, timestamp);
            return VisualLandingObservation.Unknown(timestamp, isSupported: true, isValid: true, "warming-up");
        }

        if (width != _width || height != _height)
        {
            ResetDynamicState();
            SetPrevious(luma, width, height, timestamp);
            return VisualLandingObservation.Unknown(timestamp, isSupported: true, isValid: false, "frame-size-changed");
        }

        if (timestamp <= _previousTimestamp || Stopwatch.GetElapsedTime(_previousTimestamp, timestamp) > MaximumFrameGap)
        {
            ResetDynamicState();
            SetPrevious(luma, width, height, timestamp);
            return VisualLandingObservation.Unknown(timestamp, isSupported: true, isValid: false, "stale-frame");
        }

        var motion = EstimateTranslation(_previous, luma, width, height);
        if (!motion.IsValid || motion.Error > SceneCutError)
        {
            ResetDynamicState();
            SetPrevious(luma, width, height, timestamp);
            return VisualLandingObservation.Unknown(timestamp, isSupported: true, isValid: false, "scene-cut");
        }

        var hadFallingRun = _fallingFrames >= RequiredFallingFrames && _previousVerticalShift <= -1;
        var settledOrReversed = motion.Dy is >= 0 and <= 1;
        var horizontalMotionIsBounded = Math.Abs(motion.Dx) <= 2;
        var motionUniqueness = Math.Clamp((motion.SecondBestError - motion.Error) / 10, 0, 1);
        var outOfRefractory = _lastContactTimestamp == 0 ||
                              Stopwatch.GetElapsedTime(_lastContactTimestamp, timestamp) >= ContactRefractory;

        VisualLandingObservation observation;
        if (hadFallingRun &&
            settledOrReversed &&
            horizontalMotionIsBounded &&
            motion.Error <= MaximumContactMatchError &&
            motionUniqueness >= MinimumTranslationUniqueness &&
            outOfRefractory)
        {
            var matchQuality = Math.Clamp(1 - (motion.Error / MaximumContactMatchError), 0, 1);
            var confidence = Math.Clamp(
                0.78 + (0.10 * _fallingMatchQuality) + (0.08 * matchQuality) + (0.04 * motionUniqueness),
                0,
                0.99);

            _lastContactTimestamp = timestamp;
            ResetDynamicState();
            observation = new VisualLandingObservation(
                VisualLandingState.ContactLikely,
                confidence,
                timestamp,
                isSupported: true,
                isValid: true,
                "contact-transition");
        }
        else
        {
            var isFallingEvidence = motion.Dy <= -1 &&
                                    Math.Abs(motion.Dy) * 2 >= Math.Abs(motion.Dx) &&
                                    motion.Error <= MaximumFallingMatchError &&
                                    motionUniqueness >= MinimumTranslationUniqueness;
            if (isFallingEvidence)
            {
                var matchQuality = Math.Clamp(1 - (motion.Error / MaximumFallingMatchError), 0, 1);
                _fallingMatchQuality = _fallingFrames == 0
                    ? matchQuality
                    : Math.Min(_fallingMatchQuality, matchQuality);
                _fallingFrames = Math.Min(_fallingFrames + 1, 8);
                _previousVerticalShift = motion.Dy;
            }
            else
            {
                ResetDynamicState();
            }

            observation = VisualLandingObservation.Unknown(
                timestamp,
                isSupported: true,
                isValid: true,
                isFallingEvidence ? "tracking-fall" : "tracking-unknown");
        }

        SetPrevious(luma, width, height, timestamp);
        return observation;
    }

    internal void Reset()
    {
        _previous = null;
        _width = 0;
        _height = 0;
        _previousTimestamp = 0;
        _lastContactTimestamp = 0;
        ResetDynamicState();
    }

    private void ResetDynamicState()
    {
        _fallingFrames = 0;
        _previousVerticalShift = 0;
        _fallingMatchQuality = 0;
    }

    private void SetPrevious(byte[] luma, int width, int height, long timestamp)
    {
        // Caller trao một buffer mới cho mỗi lần capture; heuristic giữ buffer đó trong
        // RAM đến frame kế tiếp và không bao giờ ghi hoặc persist nó.
        _previous = luma;
        _width = width;
        _height = height;
        _previousTimestamp = timestamp;
    }

    private static FrameStats ComputeStats(byte[] frame, int width, int height)
    {
        var left = width / 8;
        var right = width * 3 / 4;
        var top = height / 4;
        var bottom = height * 4 / 5;

        long sum = 0;
        long squareSum = 0;
        long gradientSum = 0;
        var count = 0;
        var gradientCount = 0;

        for (var y = top; y < bottom; y += SampleStride)
        {
            var row = y * width;
            var previousRow = Math.Max(top, y - SampleStride) * width;
            for (var x = left; x < right; x += SampleStride)
            {
                var value = frame[row + x];
                sum += value;
                squareSum += value * value;
                count++;

                if (x >= left + SampleStride)
                {
                    gradientSum += Math.Abs(value - frame[row + x - SampleStride]);
                    gradientCount++;
                }

                if (y >= top + SampleStride)
                {
                    gradientSum += Math.Abs(value - frame[previousRow + x]);
                    gradientCount++;
                }
            }
        }

        var mean = (double)sum / count;
        var variance = ((double)squareSum / count) - (mean * mean);
        var gradient = gradientCount == 0 ? 0 : (double)gradientSum / gradientCount;
        return new FrameStats(mean, variance, gradient);
    }

    private static MotionEstimate EstimateTranslation(byte[] previous, byte[] current, int width, int height)
    {
        var left = Math.Max(MaximumShift + 1, width / 8);
        var right = Math.Min(width - MaximumShift - 1, width * 3 / 4);
        var top = Math.Max(MaximumShift + 1, height / 4);
        var bottom = Math.Min(height - MaximumShift - 1, height * 4 / 5);

        if (right <= left || bottom <= top)
        {
            return MotionEstimate.Invalid;
        }

        var bestError = double.PositiveInfinity;
        var secondBestError = double.PositiveInfinity;
        var bestDx = 0;
        var bestDy = 0;

        for (var dy = -MaximumShift; dy <= MaximumShift; dy++)
        {
            for (var dx = -MaximumShift; dx <= MaximumShift; dx++)
            {
                long absoluteDifference = 0;
                var sampleCount = 0;

                for (var y = top; y < bottom; y += SampleStride)
                {
                    var previousRow = y * width;
                    var currentRow = (y + dy) * width;
                    for (var x = left; x < right; x += SampleStride)
                    {
                        absoluteDifference += Math.Abs(previous[previousRow + x] - current[currentRow + x + dx]);
                        sampleCount++;
                    }
                }

                if (sampleCount == 0)
                {
                    continue;
                }

                var error = (double)absoluteDifference / sampleCount;
                if (error < bestError)
                {
                    secondBestError = bestError;
                    bestError = error;
                    bestDx = dx;
                    bestDy = dy;
                }
                else if (error < secondBestError)
                {
                    secondBestError = error;
                }
            }
        }

        return double.IsFinite(bestError)
            ? new MotionEstimate(true, bestDx, bestDy, bestError, secondBestError)
            : MotionEstimate.Invalid;
    }

    private readonly record struct FrameStats(double Mean, double Variance, double Gradient);

    private readonly record struct MotionEstimate(
        bool IsValid,
        int Dx,
        int Dy,
        double Error,
        double SecondBestError)
    {
        public static MotionEstimate Invalid { get; } = new(false, 0, 0, double.PositiveInfinity, double.PositiveInfinity);
    }
}
