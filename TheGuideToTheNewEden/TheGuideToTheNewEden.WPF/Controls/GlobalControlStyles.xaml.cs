using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace TheGuideToTheNewEden.WPF.Controls;

/// <summary>
/// TabControl 的页签头预留区域：页面可以在右端放覆盖元素（如常驻搜索框），
/// 让全局 TabControl 模板的页签行自动让开这段宽度，滚动箭头也停在预留区左侧。
/// </summary>
public static class TabControlAssist
{
    public static readonly DependencyProperty HeaderMarginProperty =
        DependencyProperty.RegisterAttached(
            "HeaderMargin",
            typeof(Thickness),
            typeof(TabControlAssist),
            new FrameworkPropertyMetadata(new Thickness(0)));

    public static Thickness GetHeaderMargin(DependencyObject d) => (Thickness)d.GetValue(HeaderMarginProperty);

    public static void SetHeaderMargin(DependencyObject d, Thickness value) => d.SetValue(HeaderMarginProperty, value);
}

/// <summary>
/// 全局控件样式字典的代码后置：负责全局 TabControl 模板里页签头的横向滚动。
/// </summary>
public partial class GlobalControlStyles : ResourceDictionary
{
    // 该字典在 App.xaml 中通过 Source 加载，BAML 载入器会直接填充内容，
    // 不能再在构造函数里调用 InitializeComponent（会触发“无法重新初始化 ResourceDictionary 实例”）。

    private void OnTabControlLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TabControl tab)
        {
            return;
        }

        tab.Dispatcher.BeginInvoke(
            new Action(() => UpdateTabScrollButtons(tab)),
            DispatcherPriority.Loaded);
    }

    private void OnTabScrollLeftClick(object sender, RoutedEventArgs e) => ScrollTabHeader(sender, -1);

    private void OnTabScrollRightClick(object sender, RoutedEventArgs e) => ScrollTabHeader(sender, 1);

    private static void ScrollTabHeader(object sender, int direction)
    {
        if (sender is not FrameworkElement element || element.TemplatedParent is not TabControl tab
            || tab.Template.FindName("TabHeaderScrollViewer", tab) is not ScrollViewer scroll)
        {
            return;
        }

        var step = Math.Max(96, scroll.ViewportWidth * 0.6);
        var maxOffset = Math.Max(0, scroll.ExtentWidth - scroll.ViewportWidth);
        scroll.ScrollToHorizontalOffset(Math.Clamp(scroll.HorizontalOffset + direction * step, 0, maxOffset));
    }

    private void OnTabHeaderScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (sender is ScrollViewer { TemplatedParent: TabControl tab })
        {
            UpdateTabScrollButtons(tab);
        }
    }

    /// <summary>选中页签变化时把它滚入可视范围（例如追加新页签后自动切过去）。</summary>
    private void OnTabControlSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not TabControl tab || tab.SelectedItem is null)
        {
            return;
        }

        tab.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (tab.ItemContainerGenerator.ContainerFromItem(tab.SelectedItem) is TabItem item)
            {
                item.BringIntoView();
            }

            UpdateTabScrollButtons(tab);
        }), DispatcherPriority.Loaded);
    }

    /// <summary>页签溢出时显示左右箭头，并只在对应方向还有可滚动内容时启用。</summary>
    private static void UpdateTabScrollButtons(TabControl tab)
    {
        if (tab.Template.FindName("TabHeaderScrollViewer", tab) is not ScrollViewer scroll)
        {
            return;
        }

        var hasOverflow = scroll.ExtentWidth > scroll.ViewportWidth + 0.5;
        var visibility = hasOverflow ? Visibility.Visible : Visibility.Collapsed;
        if (tab.Template.FindName("TabScrollLeftButton", tab) is Button left)
        {
            left.Visibility = visibility;
            left.IsEnabled = scroll.HorizontalOffset > 0.5;
        }

        if (tab.Template.FindName("TabScrollRightButton", tab) is Button right)
        {
            right.Visibility = visibility;
            right.IsEnabled = scroll.HorizontalOffset + scroll.ViewportWidth < scroll.ExtentWidth - 0.5;
        }
    }
}
