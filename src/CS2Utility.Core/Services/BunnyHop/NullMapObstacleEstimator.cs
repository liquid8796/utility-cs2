using System.Diagnostics;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services.BunnyHop;

/// <summary>
/// Compatibility observer for callers that do not opt into map geometry. It always
/// fails open so legacy input behavior remains unchanged.
/// </summary>
internal sealed class NullMapObstacleEstimator : IMapObstacleEstimator
{
    internal static NullMapObstacleEstimator Instance { get; } = new();

    private NullMapObstacleEstimator()
    {
    }

    public MapObstacleObservation Analyze(GameMovementTelemetry telemetry, long sessionGeneration) =>
        MapObstacleObservation.Unknown(
            Stopwatch.GetTimestamp(),
            isSupported: false,
            "map-observer-disabled");

    public void Reset(long sessionGeneration)
    {
    }
}
