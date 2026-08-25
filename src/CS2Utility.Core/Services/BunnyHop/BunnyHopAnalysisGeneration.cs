namespace CS2Utility.Core.Services.BunnyHop;

/// <summary>
/// Generation process-wide cho estimator dùng chung giữa profile monitor và leaf.
/// Không tái sử dụng số sau switch, kể cả khi một Analyze cũ hoàn tất rất muộn.
/// </summary>
internal static class BunnyHopAnalysisGeneration
{
    private static long _value;

    internal static long Next() => Interlocked.Increment(ref _value);
}
