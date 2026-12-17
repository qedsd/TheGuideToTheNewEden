using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TextBlock = System.Windows.Controls.TextBlock;

namespace TheGuideToTheNewEden.DevTools.AnnouncementPublisher;

/// <summary>公告效果预览：按客户端弹窗的布局渲染当前公告，不写入任何发布/已读状态。</summary>
public partial class AnnouncementPreviewWindow : Window
{
    private const int MaxImageBytes = 8 * 1024 * 1024;
    // 预览内容区宽 560 - 22×2 = 516；图片区域固定 16:9。
    private const double ImageAreaHeight = 516d * 9d / 16d;

    private static readonly HttpClient ImageHttp = CreateHttpClient();

    private readonly AnnouncementEntry _entry;
    private readonly AnnouncementLanguageEntry _language;
    private readonly bool _darkTheme;
    private readonly CancellationTokenSource _imageCancellation = new();
    private bool _closed;

    public AnnouncementPreviewWindow(
        AnnouncementEntry entry,
        AnnouncementLanguageEntry language,
        bool darkTheme = false)
    {
        InitializeComponent();

        _entry = entry;
        _language = language;
        _darkTheme = darkTheme;
        if (darkTheme)
        {
            ApplyDarkTheme();
        }

        Loaded += OnLoaded;
        PreviewKeyDown += OnPreviewKeyDown;
        Closed += (_, _) =>
        {
            _closed = true;
            _imageCancellation.Cancel();
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        BuildContent();
        BuildFooter();
    }

    private void BuildContent()
    {
        var hasContentText = !string.IsNullOrWhiteSpace(_language.Tag)
            || !string.IsNullOrWhiteSpace(_language.Title)
            || SplitLines(_language.Body).Count > 0;
        var hasTag = !string.IsNullOrWhiteSpace(_language.Tag);

        if (hasTag)
        {
            TagText.Text = _language.Tag.Trim();
            TagBorder.Visibility = Visibility.Visible;
        }

        MetaPanel.Visibility = hasTag ? Visibility.Visible : Visibility.Collapsed;

        if (!string.IsNullOrWhiteSpace(_language.Title))
        {
            TitleText.Text = _language.Title.Trim();
            TitleText.Visibility = Visibility.Visible;
        }

        BodyPanel.Children.Clear();
        foreach (var paragraph in SplitLines(_language.Body))
        {
            var text = new TextBlock
            {
                Text = paragraph,
                Margin = new Thickness(0, 0, 0, 9),
                FontSize = 13,
                LineHeight = 22,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                TextWrapping = TextWrapping.Wrap,
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "PreviewBodyFg");
            BodyPanel.Children.Add(text);
        }

        var publishedAt = new TextBlock
        {
            Text = $"发布时间：{DateTimeOffset.Now.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}",
            Margin = new Thickness(0, 2, 0, 0),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
        };
        publishedAt.SetResourceReference(TextBlock.ForegroundProperty, "PreviewBodyFg");
        BodyPanel.Children.Add(publishedAt);

        TextContent.Visibility = Visibility.Visible;

        var images = PickImages();
        if (images.Count > 0)
        {
            MediaHost.Visibility = Visibility.Visible;
            MediaHost.Height = ImageAreaHeight;
            var validUrls = images.Where(IsHttpUrl).ToList();
            if (validUrls.Count > 0)
            {
                ImagePlaceholder.Text = "图片加载中…";
                _ = LoadImageAsync(validUrls);
            }
            else
            {
                ImagePlaceholder.Text = "图片 URL 无效";
            }
        }

        if (!hasContentText && images.Count == 0)
        {
            TitleText.Text = "当前主题没有可展示内容";
            TitleText.Visibility = Visibility.Visible;
            TextContent.Visibility = Visibility.Visible;
        }
    }

    private void BuildFooter()
    {
        var hasLink = IsHttpUrl(_entry.LinkUrl);
        PreviewDontShowAgainCheck.Visibility = _entry.AllowDontShowAgain
            ? Visibility.Visible
            : Visibility.Collapsed;

        var closeButton = CreateButton(
            "关闭",
            hasLink ? "SecondaryButtonStyle" : "PrimaryButtonStyle",
            OnCloseClick);
        ActionsPanel.Children.Add(closeButton);

        if (hasLink)
        {
            var linkText = string.IsNullOrWhiteSpace(_language.LinkText)
                ? "查看详情"
                : _language.LinkText.Trim();
            var content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            content.Children.Add(CreateExternalLinkIcon());
            content.Children.Add(new TextBlock
            {
                Text = linkText,
                VerticalAlignment = VerticalAlignment.Center,
            });
            ((TextBlock)content.Children[^1]).SetResourceReference(TextBlock.ForegroundProperty, "PreviewOnAccent");

            var linkButton = new Button
            {
                Margin = new Thickness(8, 0, 0, 0),
                Style = (Style)FindResource("PrimaryButtonStyle"),
                Content = content,
                ToolTip = "点击后将调用系统默认浏览器打开",
            };
            linkButton.Click += OnLinkClick;
            ActionsPanel.Children.Add(linkButton);
        }
    }

    private Button CreateButton(string text, string styleKey, RoutedEventHandler onClick)
    {
        var button = new Button
        {
            Style = (Style)FindResource(styleKey),
            Content = text,
        };
        button.Click += onClick;
        return button;
    }

    private static FrameworkElement CreateExternalLinkIcon()
    {
        var path = new System.Windows.Shapes.Path
        {
            Width = 13,
            Height = 13,
            Margin = new Thickness(0, 0, 6, 0),
            Stretch = Stretch.Uniform,
            StrokeThickness = 1.4,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Data = Geometry.Parse("M9,3 H13 V7 M13,3 L7,9 M11,8.5 V12 A1,1 0 0 1 10,13 H4 A1,1 0 0 1 3,12 V6 A1,1 0 0 1 4,5 H7.5"),
        };
        path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "PreviewOnAccent");

        return path;
    }

    private async Task LoadImageAsync(IReadOnlyList<string> urls)
    {
        foreach (var url in urls)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_imageCancellation.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(12));

                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                using var response = await ImageHttp.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    timeout.Token);
                if (!response.IsSuccessStatusCode
                    || response.Content.Headers.ContentLength is > MaxImageBytes)
                {
                    continue;
                }

                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                using var memory = new MemoryStream();
                var buffer = new byte[81920];
                int read;
                while ((read = await stream.ReadAsync(buffer, timeout.Token)) > 0)
                {
                    if (memory.Length + read > MaxImageBytes)
                    {
                        memory.SetLength(0);
                        break;
                    }

                    memory.Write(buffer, 0, read);
                }

                if (memory.Length == 0)
                {
                    continue;
                }

                if (_closed)
                {
                    return;
                }

                memory.Position = 0;
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = memory;
                bitmap.EndInit();
                bitmap.Freeze();

                var brush = new ImageBrush(bitmap)
                {
                    Stretch = IsContainFit(_entry.ImageFit)
                        ? Stretch.Uniform
                        : Stretch.UniformToFill,
                    AlignmentX = AlignmentX.Center,
                    AlignmentY = AlignmentY.Center,
                };
                brush.Freeze();
                ImageLayer.Background = brush;
                ImagePlaceholder.Visibility = Visibility.Collapsed;
                return;
            }
            catch (OperationCanceledException) when (_imageCancellation.IsCancellationRequested)
            {
                return;
            }
            catch
            {
                // 当前图片失败，继续尝试下一个链接。
            }
        }

        if (!_closed)
        {
            SetImageFailure();
        }
    }

    private void SetImageFailure()
    {
        if (_closed)
        {
            return;
        }

        ImageLayer.Background = Brushes.Transparent;
        ImagePlaceholder.Text = "图片加载失败";
        ImagePlaceholder.Visibility = Visibility.Visible;
    }

    private void OnTitleBarMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        try
        {
            DragMove();
        }
        catch
        {
            // 非按下状态等边界情况忽略。
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnLinkClick(object sender, RoutedEventArgs e)
    {
        if (!IsHttpUrl(_entry.LinkUrl))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(_entry.LinkUrl!.Trim()) { UseShellExecute = true });
        }
        catch
        {
            // 工具预览不弹系统错误框；实际客户端会同样走系统浏览器。
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        Close();
        e.Handled = true;
    }

    private static bool IsHttpUrl(string? text) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static bool IsContainFit(string? imageFit) =>
        string.Equals(imageFit?.Trim(), "contain", StringComparison.OrdinalIgnoreCase);

    private List<string> PickImages()
    {
        var result = new List<string>();
        result.AddRange(SplitLines(_darkTheme ? _language.ImageDark : _language.ImageLight));
        result.AddRange(SplitLines(_language.Image));
        return result
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void ApplyDarkTheme()
    {
        SetBrush("PreviewWindowBg", "#24262B");
        SetBrush("PreviewWindowBorder", "#1AFFFFFF");
        SetBrush("PreviewTitleBarFg", "#99FFFFFF");
        SetBrush("PreviewAccent", "#60CDFF");
        SetBrush("PreviewTagBg", "#1F60CDFF");
        SetBrush("PreviewTagBorder", "#3D60CDFF");
        SetBrush("PreviewTitleFg", "#E4FFFFFF");
        SetBrush("PreviewBodyFg", "#B3FFFFFF");
        SetBrush("PreviewDivider", "#14FFFFFF");
        SetBrush("PreviewPrimaryBg", "#60CDFF");
        SetBrush("PreviewPrimaryHover", "#7BD7FF");
        SetBrush("PreviewOnAccent", "#000000");
        SetBrush("PreviewSecondaryBg", "#2B2E34");
        SetBrush("PreviewSecondaryHover", "#363A42");
        SetBrush("PreviewSecondaryBorder", "#33FFFFFF");
        SetBrush("PreviewCloseHover", "#0FFFFFFF");
    }

    private void SetBrush(string key, string color)
        => Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));

    private static List<string> SplitLines(string? text) =>
        (text ?? string.Empty)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All,
        };
        var client = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("TheGuideToTheNewEden-DevTools/1.0");
        return client;
    }
}
