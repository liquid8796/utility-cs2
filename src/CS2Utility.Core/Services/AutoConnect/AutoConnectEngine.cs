using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services.AutoConnect;

/// <summary>
/// Tự động retry <c>connect</c> tới server CS2. Chỉ dùng các cơ chế chính chủ của
/// Valve: console VConsole2 (-vconsole), cổng -netconport và giao thức steam://connect
/// + console.log (-condebug). Không hook game, không inject, không đọc/ghi bộ nhớ game.
/// </summary>
public sealed class AutoConnectEngine(ICs2Locator locator) : IAutoConnectEngine
{
    public async Task<AutoConnectOutcome> RunAsync(
        AutoConnectOptions options,
        IProgress<AutoConnectUpdate> progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(progress);

        await using var session = new AutoConnectSession(options, locator, progress);
        return await session.RunAsync(cancellationToken).ConfigureAwait(false);
    }
}
