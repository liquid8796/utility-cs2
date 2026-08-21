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

    public string? Message { get; init; }
}
