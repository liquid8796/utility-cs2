using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services.AutoConnect;

/// <summary>
/// Tự động retry <c>connect</c> tới server CS2. Chỉ dùng các cơ chế chính chủ của
/// Valve: console VConsole2 (-vconsole), cổng -netconport và giao thức steam://connect
/// + console.log (-condebug). Không hook game, không inject, không đọc/ghi bộ nhớ game.
/// </summary>
public sealed class AutoConnectEngine : IAutoConnectEngine
{
    private readonly ICs2Locator _locator;
    private readonly Func<bool> _isCs2Running;

    public AutoConnectEngine(ICs2Locator locator)
        : this(locator, Cs2Process.IsRunning)
    {
    }

    /// <param name="isCs2Running">
    /// Cho phép test điều khiển "CS2 có đang chạy không". Nếu đọc thẳng tiến trình thật thì
    /// kết quả test phụ thuộc vào máy đang chạy game hay không — và một test tưởng là chỉ
    /// quay vòng chờ sẽ lỡ tay lui về chế độ Steam rồi bắn steam://connect thật.
    /// </param>
    internal AutoConnectEngine(ICs2Locator locator, Func<bool> isCs2Running)
    {
        _locator = locator;
        _isCs2Running = isCs2Running;
    }

    public async Task<AutoConnectOutcome> RunAsync(
        AutoConnectOptions options,
        IProgress<AutoConnectUpdate> progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(progress);

        await using var session = new AutoConnectSession(options, _locator, progress, _isCs2Running);
        return await session.RunAsync(cancellationToken).ConfigureAwait(false);
    }
}
