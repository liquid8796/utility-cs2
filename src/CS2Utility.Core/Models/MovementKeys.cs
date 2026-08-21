namespace CS2Utility.Core.Models;

/// <summary>
/// Các phím di chuyển mà tool đang chủ động giữ qua Windows SendInput.
/// Forward không nằm trong tập này: người dùng phải tự nhả W để tránh làm lệch
/// trạng thái giữa phím vật lý và phím mô phỏng.
/// </summary>
[Flags]
public enum MovementKeys
{
    None = 0,
    Left = 1 << 0,
    Right = 1 << 1,
    Duck = 1 << 2,
}
