using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services.BunnyHop;

internal readonly record struct BunnyHopProfileArbitrationResult(
    int? ProfileIndex,
    bool IsAnyActivationKeyDown,
    bool RequiresRearm);

/// <summary>
/// Chọn profile theo cạnh DOWN quan sát gần nhất. Các cạnh cùng xuất hiện trong một
/// poll dùng thứ tự khai báo profile làm tie-break ổn định (profile đứng trước thắng).
/// </summary>
internal sealed class BunnyHopProfileArbiter
{
    private readonly BunnyHopActivationKey[] _keys;
    private readonly KeyState[] _states;
    private readonly bool[] _down;
    private long _pressSequence;

    internal BunnyHopProfileArbiter(IReadOnlyList<BunnyHopComboProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        _keys = profiles.Select(static profile => profile.ActivationKey).ToArray();
        _states = new KeyState[_keys.Length];
        _down = new bool[_keys.Length];
    }

    internal BunnyHopProfileArbitrationResult Observe(
        bool isCs2Foreground,
        Func<BunnyHopActivationKey, bool> isKeyDown)
    {
        ArgumentNullException.ThrowIfNull(isKeyDown);

        var hasRisingEdge = false;
        for (var index = 0; index < _keys.Length; index++)
        {
            _down[index] = isKeyDown(_keys[index]);
            ref var state = ref _states[index];

            if (!isCs2Foreground)
            {
                if (_down[index])
                {
                    state.RequiresRearm = true;
                }

                state.WasDown = _down[index];
                continue;
            }

            if (state.RequiresRearm)
            {
                if (!_down[index])
                {
                    // Một UP được quan sát trong CS2 chỉ mở khóa latch; profile cần
                    // cạnh DOWN kế tiếp mới được arm.
                    state.RequiresRearm = false;
                    state.WasDown = false;
                }
                else
                {
                    state.WasDown = true;
                }

                continue;
            }

            if (_down[index] && !state.WasDown)
            {
                hasRisingEdge = true;
            }
        }

        if (isCs2Foreground && hasRisingEdge)
        {
            var batchSequence = ++_pressSequence;
            for (var index = 0; index < _keys.Length; index++)
            {
                ref var state = ref _states[index];
                if (_down[index] && !state.WasDown && !state.RequiresRearm)
                {
                    // Mọi cạnh cùng poll nhận cùng sequence; phép duyệt winner từ
                    // đầu danh sách bên dưới làm tie-break hoàn toàn xác định.
                    state.LastPressSequence = batchSequence;
                }
            }
        }

        int? winner = null;
        var winningSequence = long.MinValue;
        var anyDown = false;
        var requiresRearm = false;
        for (var index = 0; index < _keys.Length; index++)
        {
            ref var state = ref _states[index];
            anyDown |= _down[index];
            requiresRearm |= _down[index] && state.RequiresRearm;

            if (isCs2Foreground &&
                _down[index] &&
                !state.RequiresRearm &&
                state.LastPressSequence > winningSequence)
            {
                winner = index;
                winningSequence = state.LastPressSequence;
            }

            state.WasDown = _down[index];
        }

        return new BunnyHopProfileArbitrationResult(winner, anyDown, requiresRearm);
    }

    private struct KeyState
    {
        internal bool WasDown;
        internal bool RequiresRearm;
        internal long LastPressSequence;
    }
}
