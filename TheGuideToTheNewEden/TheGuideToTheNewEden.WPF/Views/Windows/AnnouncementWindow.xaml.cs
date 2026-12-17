using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TheGuideToTheNewEden.WPF.Services;
using TheGuideToTheNewEden.WPF.Services.Announcement;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace TheGuideToTheNewEden.WPF.Views.Windows;

/// <summary>启动公告弹窗；内容形态与布局对应 design/announcement/announcement-ui.html。</summary>
public partial class AnnouncementWindow : FluentWindow
{
    // 内容区宽 560 - 22×2 = 516；图片区域固定 16:9。
    private const double ImageAreaHeight = 516d * 9d / 16d;

    private readonly AnnouncementDisplayItem _display;
    private CancellationTokenSource? _imageCancellation;
    private bool _closed;

    public AnnouncementWindowResult Result { get; private set; } = AnnouncementWindowResult.Close;

    /// <summary>用户勾选“不再显示此公告”（仅公告允许时有效）。</summary>
    public bool DontShowAgain =>
        DontShowAgainCheckBox.Visibility == Visibility.Visible
        && DontShowAgainCheckBox.IsChecked == true;

    public AnnouncementWindow(AnnouncementDisplayItem display, Window owner)
    {
        InitializeComponent();

        _display = display;
        Owner = owner;

        Loaded += OnLoaded;
        PreviewKeyDown += OnPreviewKeyDown;
        Closed += (_, _) =>
        {
            _closed = true;
            _imageCancellation?.Cancel();
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        BuildContent();
        BuildFooter();

        var primary = GetPrimaryButton();
        Dispatcher.BeginInvoke(
            new Action(() => primary?.Focus()),
            DispatcherPriority.ApplicationIdle);
    }

    private void BuildContent()
    {
        var content = _display.Content;
        var hasContentText = !string.IsNullOrWhiteSpace(content.Tag)
            || !string.IsNullOrWhiteSpace(content.Title)
            || (content.Body?.Any(p => !string.IsNullOrWhiteSpace(p)) == true);
        var hasTag = !string.IsNullOrWhiteSpace(content.Tag);
        var hasPublishedAt = _display.PublishedAt is not null;

        if (hasTag)
        {
            TagText.Text = content.Tag.Trim();
            TagBorder.Visibility = Visibility.Visible;
        }

        MetaPanel.Visibility = hasTag ? Visibility.Visible : Visibility.Collapsed;

        if (!string.IsNullOrWhiteSpace(content.Title))
        {
            TitleText.Text = content.Title.Trim();
            TitleText.Visibility = Visibility.Visible;
        }

        BodyPanel.Children.Clear();
        if (content.Body is { Count: > 0 })
        {
            foreach (var paragraph in content.Body.Where(p => !string.IsNullOrWhiteSpace(p)))
            {
                BodyPanel.Children.Add(new TextBlock
                {
                    Text = paragraph.Trim(),
                    Margin = new Thickness(0, 0, 0, 9),
                    FontSize = 13,
                    LineHeight = 22,
                    LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ResourceBrush("TextFillColorSecondaryBrush"),
                });
            }
        }

        if (_display.PublishedAt is { } publishedAt)
        {
            BodyPanel.Children.Add(new TextBlock
            {
                Text = LanguageService.Format(
                    "AnnouncementWindow_PublishedAt",
                    publishedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)),
                Margin = new Thickness(0, 2, 0, 0),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ResourceBrush("TextFillColorTertiaryBrush"),
            });
        }

        TextContent.Visibility = hasContentText || hasPublishedAt
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (_display.ResolvedImageUrls.Count > 0)
        {
            MediaHost.Visibility = Visibility.Visible;
            MediaHost.Height = ImageAreaHeight;
            AutomationProperties.SetName(
                MediaHost,
                content.ImageAlt ?? content.Title ?? LanguageService.Get("AnnouncementWindow_ImageFallback"));
            _ = LoadImageAsync(_display.ResolvedImageUrls);
        }
        else
        {
            MediaHost.Visibility = Visibility.Collapsed;
            if (!hasContentText)
            {
                Result = AnnouncementWindowResult.Skip;
                Dispatcher.BeginInvoke(new Action(Close), DispatcherPriority.ApplicationIdle);
            }
        }
    }

    private void BuildFooter()
    {
        var hasNext = _display.Total > 1 && _display.Index < _display.Total;
        var hasLink = HasValidLink(_display.Item.LinkUrl);

        NextButton.Visibility = hasNext ? Visibility.Visible : Visibility.Collapsed;
        LinkButton.Visibility = hasLink ? Visibility.Visible : Visibility.Collapsed;
        DontShowAgainCheckBox.Visibility = _display.Item.AllowDontShowAgain
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (hasLink)
        {
            var text = string.IsNullOrWhiteSpace(_display.Content.LinkText)
                ? LanguageService.Get("AnnouncementWindow_ViewDetails")
                : _display.Content.LinkText!.Trim();
            LinkButton.Content = text;
        }

        if (hasNext)
        {
            CloseButton.Appearance = ControlAppearance.Secondary;
            LinkButton.Appearance = ControlAppearance.Secondary;
            NextButton.Appearance = ControlAppearance.Primary;
            NextButton.IsDefault = true;
        }
        else if (hasLink)
        {
            CloseButton.Appearance = ControlAppearance.Secondary;
            LinkButton.Appearance = ControlAppearance.Primary;
            LinkButton.IsDefault = true;
        }
        else
        {
            CloseButton.Appearance = ControlAppearance.Primary;
            CloseButton.IsDefault = true;
        }

        BuildQueueIndicator();
    }

    private void BuildQueueIndicator()
    {
        QueuePanel.Children.Clear();
        QueuePanel.Visibility = _display.Total > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (_display.Total <= 1)
        {
            return;
        }

        QueuePanel.Children.Add(new TextBlock
        {
            Text = LanguageService.Format("AnnouncementWindow_QueueFormat", _display.Index, _display.Total),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12,
            Foreground = ResourceBrush("TextFillColorTertiaryBrush"),
        });

        var dots = new StackPanel
        {
            Margin = new Thickness(9, 0, 0, 0),
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };

        for (var i = 1; i <= _display.Total; i++)
        {
            var active = i == _display.Index;
            dots.Children.Add(new Border
            {
                Width = active ? 13 : 5,
                Height = 5,
                Margin = new Thickness(0, 0, 4, 0),
                CornerRadius = new CornerRadius(3),
                Background = active
                    ? ResourceBrush("SystemAccentColorPrimaryBrush")
                    : ResourceBrush("TextFillColorTertiaryBrush"),
            });
        }

        QueuePanel.Children.Add(dots);
    }

    private async Task LoadImageAsync(IReadOnlyList<string> urls)
    {
        _imageCancellation?.Cancel();
        _imageCancellation = new CancellationTokenSource();
        var token = _imageCancellation.Token;

        foreach (var url in urls)
        {
            byte[]? bytes;
            try
            {
                bytes = await AnnouncementService.DownloadImageAsync(url, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_closed || token.IsCancellationRequested)
            {
                return;
            }

            if (bytes is null)
            {
                continue;
            }

            try
            {
                using var stream = new MemoryStream(bytes);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                var brush = new ImageBrush(bitmap)
                {
                    Stretch = IsContainFit(_display.Item.ImageFit)
                        ? Stretch.Uniform
                        : Stretch.UniformToFill,
                    AlignmentX = AlignmentX.Center,
                    AlignmentY = AlignmentY.Center,
                };
                brush.Freeze();
                ImageLayer.Background = brush;
                return;
            }
            catch (Exception ex)
            {
                Core.Log.Warn($"[公告] 图片解码失败，尝试下一张：{url} —— {ex.Message}");
            }
        }

        if (!_closed && !token.IsCancellationRequested)
        {
            HandleImageFailure();
        }
    }

    private void HandleImageFailure()
    {
        MediaHost.Visibility = Visibility.Collapsed;

        if (TextContent.Visibility == Visibility.Visible)
        {
            return;
        }

        Result = AnnouncementWindowResult.Skip;
        Close();
    }

    private void OnLinkButtonClick(object sender, RoutedEventArgs e)
    {
        AnnouncementService.OpenLink(_display.Item.LinkUrl);
    }

    private void OnCloseButtonClick(object sender, RoutedEventArgs e)
    {
        Result = AnnouncementWindowResult.Close;
        Close();
    }

    private void OnNextButtonClick(object sender, RoutedEventArgs e)
    {
        Result = AnnouncementWindowResult.Next;
        Close();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        Result = AnnouncementWindowResult.Close;
        Close();
        e.Handled = true;
    }

    private Wpf.Ui.Controls.Button? GetPrimaryButton()
    {
        if (NextButton.Visibility == Visibility.Visible)
        {
            return NextButton;
        }

        if (LinkButton.Visibility == Visibility.Visible)
        {
            return LinkButton;
        }

        return CloseButton;
    }

    private static bool HasValidLink(string? url) =>
        !string.IsNullOrWhiteSpace(url)
        && Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static bool IsContainFit(string? imageFit) =>
        string.Equals(imageFit?.Trim(), "contain", StringComparison.OrdinalIgnoreCase);

    private Brush ResourceBrush(string key) =>
        TryFindResource(key) as Brush ?? Brushes.Gray;
}
