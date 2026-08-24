using System.Windows;
using System.Windows.Interop;
using CS2Utility.Services;

namespace CS2Utility.Views;

public partial class BunnyHopOverlayWindow : Window
{
    private HwndSource? _source;

    public BunnyHopOverlayWindow()
    {
        InitializeComponent();
    }

    internal void UpdatePresentation(BunnyHopOverlayPresentation presentation) =>
        DataContext = presentation;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var handle = new WindowInteropHelper(this).Handle;
        BunnyHopOverlayNative.ApplyClickThroughNoActivateStyles(handle);
        _source = HwndSource.FromHwnd(handle);
        _source?.AddHook(WindowProcedure);
    }

    protected override void OnClosed(EventArgs e)
    {
        _source?.RemoveHook(WindowProcedure);
        _source = null;
        base.OnClosed(e);
    }

    private static IntPtr WindowProcedure(
        IntPtr hwnd,
        int message,
        IntPtr wParam,
        IntPtr lParam,
        ref bool handled)
    {
        if (message == BunnyHopOverlayNative.WmNcHitTest)
        {
            handled = true;
            return new IntPtr(BunnyHopOverlayNative.HtTransparent);
        }

        if (message == BunnyHopOverlayNative.WmMouseActivate)
        {
            handled = true;
            return new IntPtr(BunnyHopOverlayNative.MaNoActivate);
        }

        return IntPtr.Zero;
    }
}
