namespace CS2Utility.Core.Abstractions;

/// <summary>
/// Chờ một nhịp input tương đối tính từ thời điểm gọi. Mỗi lần chờ là one-shot:
/// scheduler không tích lũy deadline cũ và không replay các nhịp đã lỡ.
/// </summary>
internal interface IInputTickScheduler : IDisposable
{
    /// <summary>
    /// <see langword="true"/> khi scheduler đang dùng waitable timer độ phân giải
    /// cao; <see langword="false"/> khi Windows chỉ cung cấp timer thường.
    /// </summary>
    bool IsHighResolution { get; }

    /// <summary>
    /// Chờ ít nhất <paramref name="delay"/> kể từ lúc request được worker nhận.
    /// Chỉ hỗ trợ một request đang chờ tại một thời điểm.
    /// </summary>
    ValueTask WaitForNextTickAsync(TimeSpan delay, CancellationToken cancellationToken);
}
