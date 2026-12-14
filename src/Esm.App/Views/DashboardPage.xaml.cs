using System.Windows.Controls;
using Esm.App.ViewModels;

namespace Esm.App.Views;

public partial class DashboardPage : UserControl
{
    ScrollViewer? _scroll;
    bool _follow = true;

    public DashboardPage()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MainViewModel old) old.ConsoleAppended -= ScrollToEnd;
            if (e.NewValue is MainViewModel vm) vm.ConsoleAppended += ScrollToEnd;
        };
        LogList.Loaded += (_, _) =>
        {
            _scroll = FindScroll(LogList);
            if (_scroll is not null)
                _scroll.ScrollChanged += (_, a) =>
                {
                    // follow the newest line unless the user scrolled up to read
                    if (a.ExtentHeightChange == 0) _follow = _scroll.VerticalOffset >= _scroll.ScrollableHeight - 4;
                };
            ScrollToEnd();
        };
    }

    void ScrollToEnd()
    {
        if (!_follow || !IsVisible) return;
        Dispatcher.BeginInvoke(() => _scroll?.ScrollToEnd(), System.Windows.Threading.DispatcherPriority.Background);
    }

    static ScrollViewer? FindScroll(System.Windows.DependencyObject d)
    {
        if (d is ScrollViewer s) return s;
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
            if (FindScroll(System.Windows.Media.VisualTreeHelper.GetChild(d, i)) is { } r) return r;
        return null;
    }
}
