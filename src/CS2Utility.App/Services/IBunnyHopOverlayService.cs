namespace CS2Utility.Services;

/// <summary>
/// Nhận snapshot hiển thị từ tab Bunny Hop. Implementation tự quyết định lúc nào cửa sổ
/// overlay được phép hiện; producer không được giữ HWND hoặc điều khiển focus trực tiếp.
/// </summary>
public interface IBunnyHopOverlayService
{
    void Publish(BunnyHopOverlayUpdate update);

    void Hide();
}

internal sealed class NullBunnyHopOverlayService : IBunnyHopOverlayService
{
    internal static NullBunnyHopOverlayService Instance { get; } = new();

    public void Publish(BunnyHopOverlayUpdate update)
    {
    }

    public void Hide()
    {
    }
}
