namespace CS2Utility.Core.Models;

public enum BunnyHopPhase
{
    WaitingForGame,
    Ready,
    Active,
    Paused,
    Stopped,
    Failed,
}

public enum BunnyHopOutcome
{
    Stopped,
    Failed,
}

/// <summary>Ảnh chụp trạng thái nhẹ để engine cập nhật giao diện.</summary>
public sealed record BunnyHopUpdate
{
    public required BunnyHopPhase Phase { get; init; }

    public long JumpCount { get; init; }

    public bool IsActivationKeyDown { get; init; }

    public bool IsCs2Foreground { get; init; }

    public bool IsForwardKeyDown { get; init; }

    public MovementKeys MovementKeys { get; init; }

    public VisualLandingState VisualLandingState { get; init; }

    public double VisualConfidence { get; init; }

    public bool IsVisualLandingSupported { get; init; }

    public bool IsVisualLandingSignalValid { get; init; }

    public long AdaptiveJumpCount { get; init; }

    public string? Message { get; init; }
}
