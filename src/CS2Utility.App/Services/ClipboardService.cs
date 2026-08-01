using System.Windows;

namespace CS2Utility.Services;

public sealed class ClipboardService : IClipboardService
{
    public bool TrySetText(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (Exception)
        {
            // Clipboard có thể bị process khác giữ — báo thất bại thay vì crash.
            return false;
        }
    }
}
