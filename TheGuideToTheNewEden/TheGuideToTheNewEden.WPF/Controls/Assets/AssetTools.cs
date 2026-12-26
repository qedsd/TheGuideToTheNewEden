using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TheGuideToTheNewEden.WPF.Views.Windows;

namespace TheGuideToTheNewEden.WPF.Controls.Assets;

internal static class AssetTools
{
    public static ToolWindow Create(UserControl content, string title, int width, int height, int minWidth, int minHeight)
    {
        var window = new ToolWindow(content, showTopmostButton: true, showInTaskbar: false, width: width, height: height)
        {
            MinWidth = minWidth,
            MinHeight = minHeight,
            ManualId = "industry/assets"
        };
        window.SetResourceReference(ToolWindow.DisplayTitleProperty, title);
        window.SetResourceReference(ToolWindow.SystemTitleProperty, title);
        content.CommandBindings.Add(new CommandBinding(ApplicationCommands.Close, (_, _) => window.Close()));
        window.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            window.Close();
        };
        return window;
    }
}
