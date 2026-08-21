using CS2Utility.Core.Models;

namespace CS2Utility.Core.Abstractions;

public interface IBunnyHopEngine
{
    Task<BunnyHopOutcome> RunAsync(
        BunnyHopOptions options,
        IProgress<BunnyHopUpdate> progress,
        CancellationToken cancellationToken);
}
