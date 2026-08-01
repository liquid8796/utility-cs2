using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace CS2Utility.Views;

public partial class AutoConnectView : UserControl
{
    /// <summary>Sai số cho phép khi coi là "đang ở đáy" (px).</summary>
    private const double BottomTolerance = 4;

    private ScrollViewer? _scroll;
    private INotifyCollectionChanged? _entries;
    private bool _pinnedToBottom = true;
    private bool _scrollQueued;

    public AutoConnectView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _scroll ??= FindScrollViewer(LogList);
        if (_scroll is not null)
        {
            _scroll.ScrollChanged -= OnScrollChanged;
            _scroll.ScrollChanged += OnScrollChanged;
        }

        if (LogList.ItemsSource is INotifyCollectionChanged entries && !ReferenceEquals(entries, _entries))
        {
            Detach();
            _entries = entries;
            _entries.CollectionChanged += OnEntriesChanged;
        }

        QueueScrollToEnd();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_scroll is not null)
        {
            _scroll.ScrollChanged -= OnScrollChanged;
        }

        Detach();
    }

    private void Detach()
    {
        if (_entries is not null)
        {
            _entries.CollectionChanged -= OnEntriesChanged;
            _entries = null;
        }
    }

    /// <summary>
    /// Chỉ cập nhật cờ khi người dùng tự cuộn. Thay đổi do thêm dòng mới luôn kèm
    /// ExtentHeightChange khác 0 — bỏ qua để không hiểu nhầm là người dùng cuộn lên.
    /// </summary>
    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_scroll is null || e.ExtentHeightChange != 0)
        {
            return;
        }

        _pinnedToBottom = _scroll.VerticalOffset >= _scroll.ScrollableHeight - BottomTolerance;
    }

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_pinnedToBottom)
        {
            QueueScrollToEnd();
        }
    }

    /// <summary>
    /// Cuộn sau khi layout đã đo xong dòng mới. Gộp nhiều yêu cầu thành một để
    /// output console dồn dập không làm nghẽn hàng đợi dispatcher.
    /// </summary>
    private void QueueScrollToEnd()
    {
        if (_scrollQueued)
        {
            return;
        }

        _scrollQueued = true;
        Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            () =>
            {
                _scrollQueued = false;
                (_scroll ??= FindScrollViewer(LogList))?.ScrollToEnd();
            });
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ListBox list && list.Template?.FindName("PART_ScrollViewer", list) is ScrollViewer fromTemplate)
        {
            return fromTemplate;
        }

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer scroll)
            {
                return scroll;
            }

            if (FindScrollViewer(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }
}
