using CS2Utility.Core.Models;

namespace CS2Utility.Core.Abstractions;

/// <summary>
/// Ghép cạnh A/D và một vi chuyển động chuột ngang trong cùng batch SendInput.
/// </summary>
public interface IStraightComboInputSender : IMovementInputSender
{
    /// <summary>
    /// Chuyển sang đúng một trong A/D rồi phát mouse delta cùng dấu. Left chỉ nhận
    /// delta âm, Right chỉ nhận delta dương; không hỗ trợ Y, absolute hay mouse button.
    /// </summary>
    bool TryApplyStep(MovementKeys desired, int horizontalMouseDelta);
}
