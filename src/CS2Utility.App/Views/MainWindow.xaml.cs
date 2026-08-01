using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using CS2Utility.ViewModels;

namespace CS2Utility.Views;

public partial class MainWindow : Window
{
    private bool _shuttingDown;

    public MainWindow()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Hoãn việc đóng đúng một nhịp để phiên auto connect kịp dọn dẹp — quan trọng
    /// nhất là trả các cửa sổ Steam đang bị đẩy ra ngoài màn hình về chỗ cũ.
    /// </summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);

        if (e.Cancel || _shuttingDown || DataContext is not MainViewModel viewModel)
        {
            return;
        }

        e.Cancel = true;
        _shuttingDown = true;

        // Bắt buộc phải lùi sang nhịp dispatcher sau: Window.Close() gọi ngay trong
        // handler Closing sẽ bị WPF bỏ qua, và cửa sổ kẹt lại mãi mãi.
        _ = Dispatcher.InvokeAsync(
            async () =>
            {
                try
                {
                    await viewModel.AutoConnect.ShutdownAsync();
                }
                catch (Exception)
                {
                    // Đang đóng app — lỗi dọn dẹp không được chặn việc thoát.
                }

                Close();
            },
            DispatcherPriority.Background);
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void OnMaxRestoreClick(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            SystemCommands.RestoreWindow(this);
        }
        else
        {
            SystemCommands.MaximizeWindow(this);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);
}
