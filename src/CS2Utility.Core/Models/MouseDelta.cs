namespace CS2Utility.Core.Models;

/// <summary>
/// Chuyển động chuột tương đối đã được cộng dồn kể từ lần đọc trước.
/// </summary>
public readonly record struct MouseDelta(
    long X,
    long Y,
    long SampleCount,
    long LastTimestamp,
    long LatestSignedX = 0)
{
    /// <summary>
    /// RawInput decoder only adds packets that contain a non-zero axis. The net
    /// delta can nevertheless be zero when the user reverses direction between
    /// two engine drains, so SampleCount is the authoritative activity signal.
    /// </summary>
    public bool HasMovement => SampleCount > 0;

    /// <summary>
    /// Signed sum of the most recent consecutive horizontal run. This preserves
    /// reversal intent when older opposite packets cancel the aggregate X value.
    /// Older/custom sources that do not populate it retain the aggregate fallback.
    /// </summary>
    public long HorizontalIntentX => LatestSignedX != 0 ? LatestSignedX : X;
}
