using System.Windows;
using System.Windows.Controls;

namespace CS2Utility.Behaviors;

/// <summary>
/// <see cref="PasswordBox.Password"/> không phải DependencyProperty nên không bind được.
/// Attached property này bắc cầu hai chiều để ViewModel vẫn giữ được mật khẩu.
/// </summary>
public static class PasswordBoxAssist
{
    // Mặc định null (không phải chuỗi rỗng) là cố ý: binding tới một property đang
    // rỗng vẫn phải kích hoạt callback thì handler mới được gắn.
    public static readonly DependencyProperty BoundPasswordProperty =
        DependencyProperty.RegisterAttached(
            "BoundPassword",
            typeof(string),
            typeof(PasswordBoxAssist),
            new FrameworkPropertyMetadata(
                null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnBoundPasswordChanged));

    /// <summary>Cờ chống vòng lặp khi hai chiều cùng cập nhật.</summary>
    private static readonly DependencyProperty SyncingProperty =
        DependencyProperty.RegisterAttached(
            "Syncing",
            typeof(bool),
            typeof(PasswordBoxAssist),
            new PropertyMetadata(false));

    public static string? GetBoundPassword(DependencyObject element) =>
        (string?)element.GetValue(BoundPasswordProperty);

    public static void SetBoundPassword(DependencyObject element, string? value) =>
        element.SetValue(BoundPasswordProperty, value);

    private static void OnBoundPasswordChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not PasswordBox box || (bool)box.GetValue(SyncingProperty))
        {
            return;
        }

        // -= trước += đảm bảo chỉ có đúng một đăng ký dù callback chạy nhiều lần.
        box.PasswordChanged -= OnPasswordChanged;
        box.Password = e.NewValue as string ?? string.Empty;
        box.PasswordChanged += OnPasswordChanged;
    }

    private static void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        var box = (PasswordBox)sender;
        box.SetValue(SyncingProperty, true);
        SetBoundPassword(box, box.Password);
        box.SetValue(SyncingProperty, false);
    }
}
