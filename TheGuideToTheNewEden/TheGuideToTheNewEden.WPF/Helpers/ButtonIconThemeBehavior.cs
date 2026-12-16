using System.Windows;
using System.Windows.Data;
using Wpf.Ui.Controls;

namespace TheGuideToTheNewEden.WPF.Helpers;

/// <summary>
/// 按钮图标的前景色跟随按钮文字颜色。
/// <para>
/// WPF-UI 的按钮通过 <c>Foreground</c> 控制文字颜色：普通/透明按钮用主题文字色，
/// Primary/Danger 按钮用 TextOnAccent。这里在按钮 Loaded 时把通过
/// <see cref="Wpf.Ui.Controls.Button.Icon"/> 使用的 <see cref="SymbolIcon"/> 前景绑定到
/// 按钮自身的 <c>Foreground</c>，保证图标始终跟随文字颜色。
/// </para>
/// <para>
/// 注意：全局资源里不要再给 SymbolIcon 加隐式 Foreground 样式——那会覆盖继承关系，
/// 导致 Primary 按钮图标与文字反色、NavigationView 汉堡按钮在浅色主题下变白看不见。
/// 显式写在图标上的 Foreground 仍然优先，不覆盖。
/// </para>
/// </summary>
internal static class ButtonIconThemeBehavior
{
    private static bool _initialized;

    public static void Initialize()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;

        EventManager.RegisterClassHandler(
            typeof(Wpf.Ui.Controls.Button),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnButtonLoaded));
    }

    private static void OnButtonLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Wpf.Ui.Controls.Button button
            || button.Icon is not SymbolIcon icon)
        {
            return;
        }

        // 显式写在图标上的颜色优先，不覆盖
        if (icon.ReadLocalValue(IconElement.ForegroundProperty) != DependencyProperty.UnsetValue)
        {
            return;
        }

        // 跟随按钮 Foreground（含主题切换时的动态资源更新），而不是按 Appearance 猜颜色：
        // WPF-UI 的 NavigationView 汉堡按钮等也是 Appearance=Primary 但背景透明。
        icon.SetBinding(
            IconElement.ForegroundProperty,
            new Binding(nameof(System.Windows.Controls.Control.Foreground)) { Source = button });
    }
}
