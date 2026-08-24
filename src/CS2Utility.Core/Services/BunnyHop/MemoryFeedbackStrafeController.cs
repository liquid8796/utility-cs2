using System.Diagnostics;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services.BunnyHop;

/// <summary>
/// Lớp hiệu chỉnh nhỏ đặt trên planner quỹ đạo cũ. Planner cũ vẫn quyết định nhịp
/// A/D và là fallback nguyên trạng; telemetry chỉ tăng/giảm mouse step theo sai số
/// giữa view yaw và hướng velocity thật. Không có thao tác ghi memory.
/// </summary>
internal sealed class MemoryFeedbackStrafeController
{
    private const double MinimumHorizontalSpeed = 80d;
    private const double MaximumHorizontalSpeed = 5_000d;
    private const double MaximumHeadingErrorDegrees = 60d;
    private const double ProportionalGain = 0.35d;

    private readonly double _mouseDegreesPerCount;
    private readonly int _maximumDeliveredMouseStep;
    private readonly TimeSpan _maximumSampleAge;

    private long _lastSampleTimestamp;
    private int _consecutiveValidSamples;

    internal MemoryFeedbackStrafeController(
        double sensitivity,
        TimeSpan stepInterval,
        int maximumMouseStep,
        double maximumYawDegreesPerSecond,
        TimeSpan maximumSampleAge)
    {
        if (!double.IsFinite(sensitivity) || sensitivity is < 0.5d or > 4d)
        {
            throw new ArgumentOutOfRangeException(nameof(sensitivity));
        }

        if (stepInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(stepInterval));
        }

        if (maximumMouseStep is < 1 or > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumMouseStep));
        }

        if (!double.IsFinite(maximumYawDegreesPerSecond) || maximumYawDegreesPerSecond <= 0d)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumYawDegreesPerSecond));
        }

        if (maximumSampleAge <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumSampleAge));
        }

        _mouseDegreesPerCount = sensitivity * MomentumStrafePlanner.DefaultMouseYawDegreesPerCount;
        var rateLimitedStep = checked((int)Math.Floor(
            maximumYawDegreesPerSecond * stepInterval.TotalSeconds / _mouseDegreesPerCount));
        if (rateLimitedStep < 1)
        {
            throw new ArgumentException(
                "Yaw-rate cap quá thấp để phát một raw mouse count.",
                nameof(maximumYawDegreesPerSecond));
        }

        _maximumDeliveredMouseStep = Math.Min(maximumMouseStep, rateLimitedStep);
        _maximumSampleAge = maximumSampleAge;
    }

    /// <summary>
    /// Chỉ arm sau hai snapshot khác timestamp liên tiếp để một giá trị vừa warm-up
    /// hoặc vừa đổi pawn không thể lập tức điều khiển chuột.
    /// </summary>
    internal bool Observe(
        bool hasTelemetry,
        double velocityX,
        double velocityY,
        double viewYawDegrees,
        long sampleTimestamp,
        long nowTimestamp)
    {
        if (!IsPlausibleSample(
                hasTelemetry,
                velocityX,
                velocityY,
                viewYawDegrees,
                sampleTimestamp,
                nowTimestamp))
        {
            Reset();
            return false;
        }

        if (sampleTimestamp != _lastSampleTimestamp)
        {
            _consecutiveValidSamples = sampleTimestamp > _lastSampleTimestamp
                ? Math.Min(2, _consecutiveValidSamples + 1)
                : 1;
            _lastSampleTimestamp = sampleTimestamp;
        }

        return _consecutiveValidSamples >= 2;
    }

    internal MomentumStrafeStep Correct(
        MomentumStrafeStep planned,
        double velocityX,
        double velocityY,
        double viewYawDegrees)
    {
        if (planned.Movement is not (MovementKeys.Left or MovementKeys.Right))
        {
            return planned;
        }

        var velocityHeadingDegrees = Math.Atan2(velocityY, velocityX) * (180d / Math.PI);
        var headingErrorDegrees = NormalizeDegrees(velocityHeadingDegrees - viewYawDegrees);
        // Source applies horizontal raw input as yaw -= m_yaw * mouse_x,
        // therefore the world-yaw error must be converted with the opposite sign.
        var correctionCounts = checked((int)Math.Round(
            -headingErrorDegrees * ProportionalGain / _mouseDegreesPerCount,
            MidpointRounding.AwayFromZero));
        var candidate = checked((long)planned.MouseDeltaX + correctionCounts);

        // Không đảo chiều mouse so với A/D. Nếu camera đang đi trước velocity,
        // feedback chỉ giảm bước của planner tới 0; nó không tạo một cặp input lệch.
        var correctedDelta = planned.Movement == MovementKeys.Left
            ? (int)Math.Clamp(candidate, -_maximumDeliveredMouseStep, 0L)
            : (int)Math.Clamp(candidate, 0L, _maximumDeliveredMouseStep);

        return planned with { MouseDeltaX = correctedDelta };
    }

    internal void Reset()
    {
        _lastSampleTimestamp = 0;
        _consecutiveValidSamples = 0;
    }

    private bool IsPlausibleSample(
        bool hasTelemetry,
        double velocityX,
        double velocityY,
        double viewYawDegrees,
        long sampleTimestamp,
        long nowTimestamp)
    {
        if (!hasTelemetry ||
            !double.IsFinite(velocityX) ||
            !double.IsFinite(velocityY) ||
            !double.IsFinite(viewYawDegrees) ||
            sampleTimestamp <= 0 ||
            nowTimestamp < sampleTimestamp)
        {
            return false;
        }

        var age = Stopwatch.GetElapsedTime(sampleTimestamp, nowTimestamp);
        if (age < TimeSpan.Zero || age > _maximumSampleAge)
        {
            return false;
        }

        var speed = Math.Sqrt((velocityX * velocityX) + (velocityY * velocityY));
        if (!double.IsFinite(speed) || speed is < MinimumHorizontalSpeed or > MaximumHorizontalSpeed)
        {
            return false;
        }

        var velocityHeadingDegrees = Math.Atan2(velocityY, velocityX) * (180d / Math.PI);
        var headingErrorDegrees = NormalizeDegrees(velocityHeadingDegrees - viewYawDegrees);
        return Math.Abs(headingErrorDegrees) <= MaximumHeadingErrorDegrees;
    }

    private static double NormalizeDegrees(double value)
    {
        var normalized = value % 360d;
        if (normalized > 180d)
        {
            normalized -= 360d;
        }
        else if (normalized < -180d)
        {
            normalized += 360d;
        }

        return normalized;
    }
}
