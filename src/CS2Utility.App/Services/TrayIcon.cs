using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace CS2Utility.Services;

/// <summary>
/// Biểu tượng ở khay hệ thống, hiện ra khi app thu xuống khay và biến mất khi app trở lại.
/// Dùng NotifyIcon của WinForms vì WPF không có sẵn thứ tương đương — nó lo hộ luôn việc
/// gắn lại icon khi Explorer khởi động lại.
///
/// Bọc kín WinForms trong lớp này: phần còn lại của app chỉ thấy hai sự kiện.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const string Tooltip = "CS2 Utility";
    private const string RestoreLabel = "Mở CS2 Utility";
    private const string ExitLabel = "Thoát";
    private const int HintDurationMs = 5000;

    /// <summary>
    /// Ghi rõ tên assembly (dạng ";component") thay vì đường dẫn trần: dạng trần phải dựa
    /// vào Application.ResourceAssembly, thứ chỉ trỏ đúng khi assembly này là entry point.
    /// </summary>
    private static readonly Uri IconUri =
        new("pack://application:,,,/CS2Utility;component/Assets/cs2utility.ico");

    private NotifyIcon? _icon;
    private bool _disposed;

    /// <summary>Người dùng muốn cửa sổ hiện lại (nhấp đúp icon hoặc chọn trong menu).</summary>
    public event EventHandler? RestoreRequested;

    /// <summary>Người dùng chọn "Thoát" trong menu chuột phải.</summary>
    public event EventHandler? ExitRequested;

    /// <summary>Hiện icon ở khay.</summary>
    /// <returns>
    /// <see langword="false"/> nếu không tạo được icon. Người gọi BẮT BUỘC kiểm tra giá trị
    /// này: giấu cửa sổ đi mà khay lại không có icon là app biến mất không đường quay lại.
    /// </returns>
    public bool TryShow()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        try
        {
            _icon ??= Create();
            _icon.Visible = true;
            return true;
        }
        catch (Exception)
        {
            // Bắt rộng là CỐ Ý: đây là chốt chặn cho lời hứa "không bao giờ giấu cửa sổ khi
            // chưa có icon". Nuốt lỗi ở đây không giấu sự cố — người gọi nhận false rồi đóng
            // cửa sổ theo cách thường, tức là hành vi cũ trước khi có tính năng này.
            DestroyIcon();
            return false;
        }
    }

    public void Hide()
    {
        if (_icon is { } icon)
        {
            icon.Visible = false;
        }
    }

    /// <summary>Nhắc cho người dùng biết app chui xuống khay chứ chưa thoát.</summary>
    public void ShowHint()
    {
        if (_icon is not { Visible: true } icon)
        {
            return;
        }

        icon.BalloonTipTitle = Tooltip;
        icon.BalloonTipText = "App vẫn đang chạy dưới khay hệ thống. Nhấp đúp vào đây để mở lại.";
        icon.BalloonTipIcon = ToolTipIcon.Info;
        icon.ShowBalloonTip(HintDurationMs);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DestroyIcon();
    }

    private void DestroyIcon()
    {
        if (_icon is not { } icon)
        {
            return;
        }

        _icon = null;

        // Phải tắt Visible trước khi Dispose, nếu không icon còn nằm lại trong khay cho tới
        // khi người dùng vô tình rê chuột qua nó.
        icon.Visible = false;
        icon.ContextMenuStrip?.Dispose();
        icon.Icon?.Dispose();
        icon.Dispose();
    }

    private NotifyIcon Create()
    {
        var menu = new ContextMenuStrip
        {
            // Menu khay là thứ duy nhất lọt ra ngoài giao diện tối của app — tô lại cho khỏi
            // chói, chứ mặc định nó trắng.
            BackColor = Color.FromArgb(0x1B, 0x1B, 0x1F),
            ForeColor = Color.FromArgb(0xEC, 0xEC, 0xF0),
            ShowImageMargin = false,
        };

        menu.Items.Add(RestoreLabel, null, (_, _) => RestoreRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add(ExitLabel, null, (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty));

        var icon = new NotifyIcon
        {
            Text = Tooltip,
            Icon = LoadIcon(),
            ContextMenuStrip = menu,
        };

        icon.DoubleClick += (_, _) => RestoreRequested?.Invoke(this, EventArgs.Empty);
        return icon;
    }

    /// <summary>Lấy đúng cỡ icon nhỏ mà khay hệ thống cần, theo DPI hiện tại.</summary>
    private static Icon LoadIcon()
    {
        var resource = System.Windows.Application.GetResourceStream(IconUri)
                       ?? throw new IOException($"Không tìm thấy resource icon: {IconUri}");

        using var stream = resource.Stream;
        return new Icon(stream, SystemInformation.SmallIconSize);
    }
}
