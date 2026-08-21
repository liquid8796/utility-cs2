namespace CS2Utility.Core.Models;

/// <summary>
/// Chuyển động chuột tương đối đã được cộng dồn kể từ lần đọc trước.
/// </summary>
public readonly record struct MouseDelta(
    long X,
    long Y,
    long SampleCount,
    long LastTimestamp)
{
    public bool HasMovement => SampleCount > 0 && (X != 0 || Y != 0);
}
