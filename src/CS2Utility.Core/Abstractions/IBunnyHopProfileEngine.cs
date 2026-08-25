using CS2Utility.Core.Models;

namespace CS2Utility.Core.Abstractions;

public interface IBunnyHopProfileEngine
{
    Task<BunnyHopOutcome> RunAsync(
        BunnyHopProfileSessionOptions options,
        IProgress<BunnyHopUpdate> progress,
        CancellationToken cancellationToken);
}
