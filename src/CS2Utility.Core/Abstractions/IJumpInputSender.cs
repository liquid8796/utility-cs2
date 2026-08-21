namespace CS2Utility.Core.Abstractions;

/// <summary>Phát một nhịp Space hoàn chỉnh qua hệ điều hành.</summary>
public interface IJumpInputSender
{
    /// <returns><see langword="true"/> khi Windows nhận đủ cả DOWN và UP.</returns>
    bool TryPulseJump();

    /// <summary>Nhả Space cưỡng bức khi dừng, mất focus hoặc gặp lỗi.</summary>
    void ReleaseJump();
}
