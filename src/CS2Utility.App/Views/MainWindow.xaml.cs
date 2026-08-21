using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using CS2Utility.Services;
using CS2Utility.ViewModels;

namespace CS2Utility.Views;

public partial class MainWindow : Window
{
    private readonly TrayIcon _tray;
    private readonly AppSettings _settings;

    /// <summary>Đang chạy dọn dẹp để đóng thật — không được bắt lại lần Closing thứ hai.</summary>
    private bool _shuttingDown;

    /// <summary>Người dùng chọn "Thoát" ở khay: lần đóng này là đóng thật, đừng thu xuống khay.</summary>
    private bool _exitRequested;

    /// <summary>Đã nhắc "app vẫn chạy dưới khay" trong phiên này chưa.</summary>
    private bool _hintShown;

    /// <summary>Trạng thái không-thu-nhỏ gần nhất, để bung lại đúng như cũ.</summary>
    private WindowState _restoreState = WindowState.Normal;

    public MainWindow(TrayIcon tray, AppSettings settings)
    {
        InitializeComponent();

        _tray = tray;
        _settings = settings;

        // NotifyIcon được tạo trên thread UI nên các sự kiện của nó cũng về thread UI.
        _tray.RestoreRequested += (_, _) => BringToFront();
        _tray.ExitRequested += (_, _) => ExitFromTray();
    }

    /// <summary>Nhớ trạng thái trước khi thu nhỏ, để lúc bung ra trả lại đúng maximize/normal.</summary>
    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);

        if (WindowState != WindowState.Minimized)
        {
            _restoreState = WindowState;
        }
    }

    /// <summary>
    /// Hoãn việc đóng đúng một nhịp để mọi tác vụ nền kịp dọn dẹp — nhả Space của
    /// Bunny Hop và trả các cửa sổ Steam bị đẩy ra ngoài màn hình về chỗ cũ.
    /// </summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);

        if (e.Cancel || _shuttingDown)
        {
            return;
        }

        // Thu xuống khay được kiểm tra trước, và không phụ thuộc DataContext: đây chỉ là
        // giấu cửa sổ đi, không có gì để dọn dẹp cả.
        if (!_exitRequested && _settings.MinimizeToTrayOnClose && TryHideToTray())
        {
            e.Cancel = true;
            return;
        }

        if (DataContext is not MainViewModel viewModel)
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
                    await viewModel.ShutdownAsync();
                }
                catch (Exception)
                {
                    // Đang đóng app — lỗi dọn dẹp không được chặn việc thoát.
                }

                Close();
            },
            DispatcherPriority.Background);
    }

    /// <summary>Giấu cửa sổ xuống khay. False = không giấu được, cứ đóng như thường.</summary>
    private bool TryHideToTray()
    {
        // Thứ tự này là bắt buộc: chỉ giấu cửa sổ SAU khi chắc chắn khay đã có icon,
        // không thì app biến mất mà người dùng không còn cách nào gọi nó ra.
        if (!_tray.TryShow())
        {
            return false;
        }

        Hide();

        if (!_hintShown)
        {
            _hintShown = true;
            _tray.ShowHint();
        }

        return true;
    }

    /// <summary>
    /// Đưa cửa sổ ra trước mặt người dùng, dù nó đang ẩn dưới khay, đang thu nhỏ hay chỉ
    /// nằm sau cửa sổ khác. Dùng cho cả nhấp đúp icon khay lẫn lúc người dùng mở app lần hai.
    /// </summary>
    public void BringToFront()
    {
        _tray.Hide();

        if (!IsVisible)
        {
            Show();
        }

        // Hide() giữ nguyên WindowState, nên chỉ cần bung khi cửa sổ thật sự đang thu nhỏ.
        if (WindowState == WindowState.Minimized)
        {
            WindowState = _restoreState;
        }

        Activate();
    }

    private void ExitFromTray()
    {
        _exitRequested = true;
        _tray.Hide();
        Close();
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
