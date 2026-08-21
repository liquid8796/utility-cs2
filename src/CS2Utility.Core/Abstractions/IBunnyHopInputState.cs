using CS2Utility.Core.Models;

namespace CS2Utility.Core.Abstractions;

/// <summary>Đọc input người dùng và trạng thái foreground; tách riêng để engine test được.</summary>
public interface IBunnyHopInputState
{
    bool IsActivationKeyDown(BunnyHopActivationKey key);

    bool IsCs2Foreground();
}
