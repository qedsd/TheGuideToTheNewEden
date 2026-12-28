using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TheGuideToTheNewEden.WPF.Services;
using Symbol = Wpf.Ui.Controls.SymbolRegular;

namespace TheGuideToTheNewEden.WPF.Controls.Finance;

internal static class FinanceUi
{
    public const string Sub = "TextFillColorSecondaryBrush";
    public const string Accent = "AccentTextFillColorPrimaryBrush";
    public const string Divider = "DividerStrokeColorDefaultBrush";
    public static readonly Brush Blue = ColorBrush(17, 141, 205), Purple = ColorBrush(137, 111, 220),
        Green = ColorBrush(5, 158, 129), Red = ColorBrush(229, 93, 69), Gold = ColorBrush(212, 137, 26);

    private static Brush ColorBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public static string T(string key) => LanguageService.Get(key.Contains('.') ? key : "Finance." + key);
    public static string F(string key, params object[] args) => LanguageService.Format("Finance." + key, args);
    public static string Money(decimal? value) => value?.ToString("#,0.##") ?? "—";
    public static string Signed(decimal? value) => value is > 0 ? "+" + Money(value) : Money(value);
    public static Brush? SignColor(decimal? value) => value > 0 ? Green : value < 0 ? Red : null;
    public static string Compact(decimal? value, bool signed = false)
    {
        if (!value.HasValue) return "—";
        var scale = Math.Abs(value.Value) switch
        {
            >= 1_000_000_000_000m => (1_000_000_000_000m, "T"),
            >= 1_000_000_000m => (1_000_000_000m, "B"),
            >= 1_000_000m => (1_000_000m, "M"),
            >= 1_000m => (1_000m, "K"),
            _ => (1m, "")
        };
        return (signed && value > 0 ? "+" : "") + Money(value / scale.Item1) + scale.Item2;
    }

    public static TextBlock Label(string value, double size = 13, bool bold = false, string? resource = null)
    {
        var text = new TextBlock
        {
            Text = value, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
        };
        if (resource != null) text.SetResourceReference(TextBlock.ForegroundProperty, resource);
        return text;
    }

    public static void Click(FrameworkElement element, Action action)
    {
        element.Cursor = Cursors.Hand;
        element.MouseLeftButtonUp += (_, e) => { e.Handled = true; action(); };
    }

    public static TextBlock Link(string text, Action action)
    {
        var label = Label(text, 13, false, Accent);
        label.Margin = new Thickness(10, 0, 0, 0);
        Click(label, action);
        return label;
    }

    public static StackPanel Choices(string[] titles, int index, Action<int> changed)
    {
        var host = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < titles.Length; i++)
        {
            var position = i;
            var button = new Wpf.Ui.Controls.Button
            {
                Content = T(titles[i]), FontSize = 12, Padding = new Thickness(8, 3, 8, 3), MinHeight = 25,
                Appearance = index == i ? Wpf.Ui.Controls.ControlAppearance.Secondary : Wpf.Ui.Controls.ControlAppearance.Transparent
            };
            button.Click += (_, _) => changed(position);
            host.Children.Add(button);
        }
        return host;
    }

    public static void Metric(Panel strip, string title, string value, Brush color, string? note = null,
        string? tooltip = null, Action? action = null, bool busy = false)
    {
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var header = new DockPanel();
        var icon = title switch
        {
            "Cash" or "Delta" => Symbol.Wallet24,
            "Goods" or "Items" => Symbol.Layer24,
            "Orders" => Symbol.Receipt24,
            "Expense" or "ExternalOut" or "Cost" => Symbol.ArrowUpRight24,
            "Income" or "ExternalIn" or "Sales" => Symbol.ArrowDownLeft24,
            "Transfer" => Symbol.ArrowSwap24,
            "DailyNet" => Symbol.Calendar24,
            "Opening" or "Current" or "Total" => Symbol.BuildingBank24,
            "Fills" => Symbol.TextBulletList24,
            "Rate" => Symbol.DataPie24,
            _ => Symbol.ArrowTrending24
        };
        var tint = color.Clone();
        tint.Opacity = .1;
        header.Children.Add(new Border
        {
            Background = tint, CornerRadius = new(4), Width = 23, Height = 23, Margin = new(0, 0, 6, 0),
            Child = new Wpf.Ui.Controls.SymbolIcon { Symbol = icon, FontSize = 16, Foreground = color }
        });
        header.Children.Add(Label(T(title), 13, false, Sub));
        panel.Children.Add(header);
        if (busy)
            panel.Children.Add(new SpinnerIcon { FontSize = 22, Height = 34, HorizontalAlignment = HorizontalAlignment.Left, IsActive = true });
        else
        {
            var text = Label(value, 24, true);
            text.Foreground = color;
            panel.Children.Add(new Viewbox { Height = 34, HorizontalAlignment = HorizontalAlignment.Left, StretchDirection = StretchDirection.DownOnly, Child = text });
        }
        if (note != null) panel.Children.Add(Label(note, 12, false, Sub));
        var border = new Border
        {
            BorderThickness = new Thickness(strip.Children.Count > 0 ? 1 : 0, 0, 0, 0),
            Padding = new(14, 0, 8, 0), Child = panel, ToolTip = tooltip
        };
        border.SetResourceReference(Border.BorderBrushProperty, Divider);
        if (action != null) { border.Background = Brushes.Transparent; Click(border, action); }
        strip.Children.Add(border);
    }
}
