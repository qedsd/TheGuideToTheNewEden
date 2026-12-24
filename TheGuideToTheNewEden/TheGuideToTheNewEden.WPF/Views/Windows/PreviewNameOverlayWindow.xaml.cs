using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using TheGuideToTheNewEden.Core.Models.GamePreviews;
using TheGuideToTheNewEden.WPF.Helpers.Interop;
using TheGuideToTheNewEden.WPF.Services.GamePreview;
using TheGuideToTheNewEden.WPF.Services.GamePreview.Overlay;

namespace TheGuideToTheNewEden.WPF.Views.Windows;

/// <summary>
/// 预览窗口的"角色名 + 信息叠加层"叠加窗（位置由全局设置指定，左上角为默认值）。
/// <para>
/// <b>为什么必须是独立窗口</b>：DWM 缩略图由系统在窗口自身内容之上合成，
/// 画在预览窗口里的任何 WPF 元素都会被缩略图盖住（实测：样式 1 的名称条与样式 0 的角标都看不见）。
/// 因此角色名只能放在一个独立的、位于预览窗口之上的小窗口里。
/// </para>
/// <para>
/// 该窗口：无边框、背景透明、不抢焦点（<c>ShowActivated=False</c> + <c>WS_EX_NOACTIVATE</c>）、
/// 不进 Alt+Tab 与任务栏，并且带 <c>WS_EX_TRANSPARENT</c> —— 鼠标点击**穿透**到下面的预览窗口，
/// 所以拖动与滚轮缩放不受影响。位置尺寸由 <see cref="GamePreviewWindow"/> 在每次刷新时用物理像素同步。
/// </para>
/// <para>
/// <b>阶段 382</b>：信息行不再是一叠自由文本，而是"胶囊 HUD"——
/// 带 <see cref="PreviewOverlayChip"/> 的行按 预警 → 状态 → 数值 三个 zone 排进同一块底板，
/// 放不下的数值胶囊折叠成 <c>+N</c>；没有 Chip 的行（日志监控命中等低频内容）仍按旧文本行显示。
/// 底板宽度受 <see cref="SetMaxContentWidth"/> 限制，永远夹在预览窗内。
/// </para>
/// <para>
/// 这里刻意用普通 <see cref="Window"/> 而不是 <c>ui:FluentWindow</c>：
/// <c>AllowsTransparency</c> 与 FluentWindow 冲突（后者会把 WindowStyle 重置为单边框，
/// 显示时抛 InvalidOperationException，见 REFACTORING 阶段 43 的实测记录）。
/// 这个窗口本身完全透明、无标题栏，不需要 WPF-UI 的外观。
/// </para>
/// </summary>
public sealed partial class PreviewNameOverlayWindow : Window
{

    /// <summary>信息行字号（由"预警文字"自己的设置换算，不再从角色名字号派生；也是整块 HUD 的基准）。</summary>
    public static readonly DependencyProperty InfoFontSizeProperty = DependencyProperty.Register(
        nameof(InfoFontSize),
        typeof(double),
        typeof(PreviewNameOverlayWindow),
        new PropertyMetadata(12d));

    /// <summary>信息行字体（与角色名叠加各自独立设置）。</summary>
    public static readonly DependencyProperty InfoFontFamilyProperty = DependencyProperty.Register(
        nameof(InfoFontFamily),
        typeof(FontFamily),
        typeof(PreviewNameOverlayWindow),
        new PropertyMetadata(new FontFamily("Microsoft YaHei UI")));

    /// <summary>
    /// 叠加内容的横向对齐（由 <see cref="SetNamePosition"/> 根据全局位置同步）。
    /// 模板里的文本行绑定到它，居中 / 靠右时每一行都跟着角色名对齐。
    /// </summary>
    public static readonly DependencyProperty OverlayHorizontalAlignmentProperty = DependencyProperty.Register(
        nameof(OverlayHorizontalAlignment),
        typeof(HorizontalAlignment),
        typeof(PreviewNameOverlayWindow),
        new PropertyMetadata(HorizontalAlignment.Left));

    /// <summary>
    /// 悬停详情用的 ToolTip（阶段 356）。
    /// <para>
    /// 叠加窗是鼠标穿透的、自己收不到 hover：由下面的预览窗检测光标后调 <see cref="SetDetails"/> 打开。
    /// 用**独立 ToolTip 浮层**而不是往叠加窗里加一块面板——信息行下面的区域要留给以后的功能，
    /// 不能被"详情"长期占位；浮层也不改变叠加窗尺寸，悬停/收起不会引发布局跳动。
    /// </para>
    /// </summary>
    private readonly ToolTip _detailTip;

    private readonly TextBlock _detailText;

    /// <summary>最近一次从 hub 收到的全部行（用于颜色/字号变化后重建胶囊）。</summary>
    private readonly List<PreviewOverlayItem> _items = [];


    /// <summary>胶囊文字的唯一字号（与日志监控小窗一致：标签 / 数值 / 说明同字号，靠字重区分）。</summary>
    private double _chipFontSize = 11;

    /// <summary>叠加层内容的可用高度（DIP，0 = 不限制）。胶囊按它铺满，放不下才折叠成 +N。</summary>
    private double _maxContentHeight;

    /// <summary>角色名叠加的锚点位置（全局设置同步过来；默认左上，兼容旧行为）。</summary>
    private PreviewNamePosition _namePosition = PreviewNamePosition.TopLeft;

    public PreviewNameOverlayWindow()
    {
        InitializeComponent();
        UpdateStackLayout();

        _detailText = new TextBlock
        {
            MaxWidth = 460,
            TextWrapping = TextWrapping.Wrap,
            // 必须显式左对齐：长内容折行时若走两端对齐，行内的分隔空格会被拉开，
            // 表现为"频道名 / 发言人 / 内容"间隔很远（用户反馈）。
            TextAlignment = TextAlignment.Left,
        };

        _detailTip = new ToolTip
        {
            Content = _detailText,
            // 挂在信息行上、出现在行下方：光标仍停在行上，不会因为浮层盖住光标而反复开关
            PlacementTarget = InfoList,
            Placement = PlacementMode.Relative,
            StaysOpen = true,
            UseLayoutRounding = true,
        };

        UpdateChipFontMetrics(InfoFontSize);
    }

    /// <summary>显示的角色名；传空则隐藏名字（只留信息行，用于"带标题栏"样式）。</summary>
    public string DisplayName
    {
        get => NameText.Text;
        set => NameText.Text = value ?? string.Empty;
    }

    /// <summary>名字单独控制显隐：带标题栏样式的窗口里名字已写在标题栏，这里只显示信息行。</summary>
    public void SetNameVisible(bool visible)
    {
        var next = visible ? Visibility.Visible : Visibility.Collapsed;
        if (Badge.Visibility != next)
        {
            Badge.Visibility = next;
            UpdateStackLayout();
        }
    }

    /// <summary>当前叠加内容的横向对齐（主要供模板绑定 / 探针核对）。</summary>
    public HorizontalAlignment OverlayHorizontalAlignment
    {
        get => (HorizontalAlignment)GetValue(OverlayHorizontalAlignmentProperty);
        set => SetValue(OverlayHorizontalAlignmentProperty, value);
    }

    /// <summary>当前角色名位置（测试 / 排查用）。</summary>
    public PreviewNamePosition NamePosition => _namePosition;

    /// <summary>
    /// 套用全局「角色名位置」。
    /// <para>
    /// 上、下两组不只是移位：上方组维持「名字 → 信息」的自上而下顺序，
    /// 下方组把整块信息翻到名字上方（名字在最下），这样信息永远紧挨角色名，
    /// 并随内容增多向远离名字的方向展开。左右 / 居中同时作用于名字、信息行与每行胶囊。
    /// </para>
    /// </summary>
    public void SetNamePosition(PreviewNamePosition position)
    {
        var normalized = PreviewNamePositionHelper.Normalize(position);
        if (_namePosition == normalized)
        {
            return;
        }

        _namePosition = normalized;
        UpdateStackLayout();

        // 详情浮层的位置也跟名字走（上方位置在信息下方，下方位置在信息上方）
        if (_detailTip.IsOpen)
        {
            _detailTip.IsOpen = false;
            ApplyDetailPlacement();
            _detailTip.IsOpen = true;
        }
    }

    public double InfoFontSize
    {
        get => (double)GetValue(InfoFontSizeProperty);
        set => SetValue(InfoFontSizeProperty, value);
    }

    public FontFamily InfoFontFamily
    {
        get => (FontFamily)GetValue(InfoFontFamilyProperty);
        set => SetValue(InfoFontFamilyProperty, value);
    }

    /// <summary>
    /// 叠加层内容的可用宽度（DIP）。传 0 表示不限制（探针与旧路径）。
    /// <para>
    /// 预览窗在每次刷新时按"客户区宽 − 12"传入；底板、文本行与角色名都会被它夹住，
    /// 任何 provider 都不能再把叠加窗撑宽。
    /// </para>
    /// </summary>
    public void SetMaxContentWidth(double width)
    {
        var next = width > 0 ? width : double.PositiveInfinity;
        if (AreClose(RootPanel.MaxWidth, next))
        {
            return;
        }

        RootPanel.MaxWidth = next;
        RebuildChips();
    }

    /// <summary>
    /// 叠加层内容的可用高度（DIP）。传 0 表示不限制。
    /// <para>
    /// 预览窗在每次刷新时按"客户区高 − 上下留白 − 标题栏"传入；胶囊会一直铺到这块高度，
    /// 实在放不下才把剩余胶囊折叠成 <c>+N</c>；窗口变大/变小都会重新铺一次。
    /// </para>
    /// </summary>
    public void SetMaxContentHeight(double height)
    {
        var next = height > 0 ? height : 0;
        if (Math.Abs(next - _maxContentHeight) < 0.5)
        {
            return;
        }

        _maxContentHeight = next;
        RootPanel.MaxHeight = next > 0 ? next : double.PositiveInfinity;
        RebuildChips();
    }

    /// <summary>
    /// 套用信息行：空集合 = 整块隐藏。调用方随后应自行 <c>UpdateLayout()</c> 并重摆窗口
    /// （<c>SizeToContent</c> 改变了宽高，必须重新按物理像素 <see cref="SetBounds"/>）。
    /// </summary>
    public void SetInfoItems(IReadOnlyList<PreviewOverlayItem>? items)
    {
        _items.Clear();
        if (items is { Count: > 0 })
        {
            _items.AddRange(items);
        }

        // 不带 Chip 的行（日志监控命中等）仍走旧文本行模板
        var textRows = _items.Where(p => p.Chip is null).ToList();
        if (textRows.Count > 0)
        {
            InfoList.ItemsSource = textRows;
            InfoList.Visibility = Visibility.Visible;
        }
        else
        {
            InfoList.ItemsSource = null;
            InfoList.Visibility = Visibility.Collapsed;
        }

        UpdateStackLayout();
        RebuildChips();
    }

    /// <summary>当前是否有信息行（决定"带标题栏样式"下叠加窗是否需要显示）。</summary>
    public bool HasInfoItems
        => InfoList.Visibility == Visibility.Visible || Plate.Visibility == Visibility.Visible;

    /// <summary>当前是否展开了悬停详情。</summary>
    public bool HasDetails => _detailTip.IsOpen;

    /// <summary>测试 / 排查用：悬停详情的文字元素（可直接渲染出来核对排版）。</summary>
    public FrameworkElement DetailsVisual => _detailText;

    /// <summary>
    /// 悬停详情：传 null / 空串即收起。由 <see cref="GamePreviewWindow"/> 在光标进入叠加区域时调用
    /// （叠加窗本身是鼠标穿透的，收不到鼠标消息）。
    /// </summary>
    public void SetDetails(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            if (_detailTip.IsOpen)
            {
                _detailTip.IsOpen = false;
            }

            return;
        }

        if (!string.Equals(_detailText.Text, text, StringComparison.Ordinal))
        {
            _detailText.Text = text;
        }

        // 用的是标准 ToolTip 外观（WPF-UI 主题）；只把字体/字号跟预警行对齐，
        // 颜色交给主题（深色主题下是深底浅字），不套用户给信息行自选的半透明底色。
        _detailText.FontFamily = InfoFontFamily;
        _detailText.FontSize = Math.Clamp(InfoFontSize, 12d, 18d);

        if (!_detailTip.IsOpen)
        {
            ApplyDetailPlacement();
            _detailTip.IsOpen = true;
        }
    }

    /// <summary>
    /// 详情浮层相对信息的出现方向：上方位置在信息下方（原行为），
    /// 下方位置改到信息上方，避免名字贴近窗口下沿时浮层被挤出预览窗。
    /// </summary>
    private void ApplyDetailPlacement()
    {
        FrameworkElement target = Plate.Visibility == Visibility.Visible ? Plate : InfoList;
        _detailTip.PlacementTarget = target;
        _detailTip.HorizontalOffset = 0;
        if (PreviewNamePositionHelper.IsBottom(_namePosition))
        {
            _detailTip.Placement = PlacementMode.Top;
            _detailTip.VerticalOffset = -6;
        }
        else
        {
            _detailTip.Placement = PlacementMode.Relative;
            _detailTip.VerticalOffset = target.ActualHeight + 6;
        }
    }

    /// <summary>角色名文字色（测试 / 排查用）。</summary>
    public Brush NameForeground => NameText.Foreground;

    /// <summary>
    /// 测试 / 排查用：当前可见的胶囊数量（按 zone 统计；Overflow 表示出现了 <c>+N</c>）。
    /// </summary>
    public (int Intel, int State, int Value, int Overflow) GetChipCounts()
    {
        static int Visible(WrapPanel panel)
            => panel.Children.OfType<FrameworkElement>().Count(p => p.Visibility == Visibility.Visible && !Equals(p.Tag, "overflow"));

        static int Overflow(WrapPanel panel)
            => panel.Children.OfType<FrameworkElement>().Count(p => Equals(p.Tag, "overflow"));

        return (Visible(IntelPanel), Visible(StatePanel), Visible(ValuePanel), Overflow(IntelPanel) + Overflow(StatePanel) + Overflow(ValuePanel));
    }

    /// <summary>测试 / 排查用：HUD 底板的实际宽度 / 高度（DIP）。</summary>
    public (double Width, double Height) GetPlateSize() => (Plate.ActualWidth, Plate.ActualHeight);

    /// <summary>测试 / 排查用：叠加元素的纵向排列顺序（从上到下；隐藏元素不列出）。</summary>
    public IReadOnlyList<string> GetVisibleStackOrder()
    {
        var order = new List<string>();
        foreach (var child in RootPanel.Children.OfType<FrameworkElement>())
        {
            if (child.Visibility != Visibility.Visible)
            {
                continue;
            }

            order.Add(ReferenceEquals(child, Badge) ? "Name"
                : ReferenceEquals(child, InfoList) ? "Info"
                : "Plate");
        }

        return order;
    }

    /// <summary>测试 / 排查用：角色名徽标 / 文本行 / 胶囊底板在叠加窗内的矩形（DIP）。</summary>
    public Rect GetElementBounds(string element)
    {
        FrameworkElement target = element switch
        {
            "Name" => Badge,
            "Info" => InfoList,
            _ => Plate,
        };

        if (target.Visibility != Visibility.Visible || target.ActualWidth <= 0 || target.ActualHeight <= 0)
        {
            return Rect.Empty;
        }

        return target.TransformToAncestor(RootPanel)
            .TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight));
    }


    /// <summary>测试 / 排查用：各枚预警胶囊的透明度（降级预警应为 0.55）。</summary>
    public IReadOnlyList<double> GetIntelChipOpacities()
        => IntelPanel.Children.OfType<FrameworkElement>().Select(p => p.Opacity).ToList();

    /// <summary>测试 / 排查用：某一段里第一枚可见胶囊的文字颜色。</summary>
    public Brush? GetChipForeground(PreviewOverlayChipKind kind)
    {
        var panel = kind switch
        {
            PreviewOverlayChipKind.Intel => IntelPanel,
            PreviewOverlayChipKind.State => StatePanel,
            _ => ValuePanel,
        };

        var first = panel.Children.OfType<Border>().FirstOrDefault(p => p.Visibility == Visibility.Visible);
        return first is null ? null : FirstTextBlock(first)?.Foreground;
    }

    /// <summary>测试 / 排查用：按第一段文字（分类短名 / 预警标签）找胶囊的文字颜色。</summary>
    public Brush? GetChipForegroundByLabel(string label)
    {
        foreach (var panel in new[] { IntelPanel, StatePanel, ValuePanel })
        {
            foreach (var chip in panel.Children.OfType<Border>())
            {
                if (chip.Visibility != Visibility.Visible)
                {
                    continue;
                }

                var text = FindTextBlock(chip, label);
                if (text is not null)
                {
                    return text.Foreground;
                }
            }
        }

        return null;
    }

    /// <summary>测试 / 排查用：第一枚数值胶囊的外观快照（圆角 / 边框 / 底色 / 文字字号）。</summary>
    public (double Radius, double BorderThickness, Color? Background, IReadOnlyList<double> FontSizes)? GetChipStyleSnapshot()
    {
        var chip = ValuePanel.Children.OfType<Border>().FirstOrDefault(p => p.Visibility == Visibility.Visible);
        if (chip is null)
        {
            return null;
        }

        var sizes = new List<double>();
        CollectFontSizes(chip, sizes);
        return (chip.CornerRadius.TopLeft, chip.BorderThickness.Left, (chip.Background as SolidColorBrush)?.Color, sizes);
    }

    private static void CollectFontSizes(DependencyObject root, List<double> sizes)
    {
        if (root is TextBlock block)
        {
            sizes.Add(block.FontSize);
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            CollectFontSizes(VisualTreeHelper.GetChild(root, i), sizes);
        }
    }

    /// <summary>测试 / 排查用：在胶囊里按文字找 TextBlock（跳过 ▼/▲ 方向箭头）。</summary>
    private static TextBlock? FindTextBlock(DependencyObject root, string text)
    {
        if (root is TextBlock block && string.Equals(block.Text, text, StringComparison.Ordinal))
        {
            return block;
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindTextBlock(VisualTreeHelper.GetChild(root, i), text);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static TextBlock? FirstTextBlock(DependencyObject root)
    {
        if (root is TextBlock block)
        {
            return block;
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FirstTextBlock(VisualTreeHelper.GetChild(root, i));
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// 套用外观设置：角色名的字体/字号/文字色/背景色，以及叠加层的字体/字号。
    /// <para>
    /// 阶段 385：叠加层的**文字色 / 背景色不再开放设置**——胶囊颜色由分类 tone 决定
    /// （红=受损、绿=受益、紫=电子战；预警按 最近 / 最新 / 降级 取 红 / 黄 / 灰），
    /// 这里只保留字体与字号（字号也是整块 HUD 的基准）。
    /// </para>
    /// </summary>
    public void ApplyAppearance(
        string? fontFamily,
        double fontSize,
        System.Drawing.Color foregroundColor,
        System.Drawing.Color backgroundColor,
        string? infoFontFamily,
        double infoFontSize)
    {
        if (!string.IsNullOrWhiteSpace(fontFamily) && !string.Equals(NameText.FontFamily.Source, fontFamily, StringComparison.OrdinalIgnoreCase))
        {
            // 字体名可能来自别处（未安装/来自 WinUI 版的配置），解析失败就用默认字体，不抛异常
            try
            {
                NameText.FontFamily = new FontFamily(fontFamily);
            }
            catch (Exception ex)
            {
                Core.Log.Error(ex);
            }
        }

        NameText.FontSize = Math.Max(1, fontSize);
        var foreground = PreviewColorHelper.ToBrush(foregroundColor);
        var background = PreviewColorHelper.ToBrush(backgroundColor);
        NameText.Foreground = foreground;
        Badge.Background = background;

        // 叠加层：字体 / 字号（颜色由分类 tone 决定，不再有单独设置）
        InfoFontFamily = ResolveFontFamily(infoFontFamily) ?? InfoFontFamily;
        InfoFontSize = Math.Max(1, infoFontSize);

        var changed = UpdateChipFontMetrics(InfoFontSize);
        if (changed)
        {
            // 字号变了：胶囊的字号是建的时候算好的，需要重建（尺寸会变，SizeToContent 跟着更新）
            RebuildChips();
        }

        UpdateLayout();
    }


    /// <summary>
    /// 按基准字号算胶囊字号；与日志监控小窗的胶囊口径一致：**所有文字同一个字号**，
    /// 靠字重（标签 / 主值 SemiBold、说明 Normal）和颜色区分，不再做三档字号。
    /// 返回是否发生变化。
    /// </summary>
    private bool UpdateChipFontMetrics(double baseSize)
    {
        var size = Math.Clamp(baseSize, 12d, 40d);
        // 默认 30（跟随缩放时 480 窗约 15）→ 11.7 DIP，与日志监控小窗的 11 px 基本一致
        var chip = Math.Max(11d, size * 0.78);
        var changed = Math.Abs(chip - _chipFontSize) > 0.01;
        _chipFontSize = chip;
        return changed;
    }

    // ---------- 胶囊构建 ----------

    private void RebuildChips()
    {
        IntelPanel.Children.Clear();
        StatePanel.Children.Clear();
        ValuePanel.Children.Clear();

        // 折叠要靠真实排版位置判断行数：先让三个 zone 回到可见状态（上一轮可能被折叠成 Collapsed）
        IntelPanel.Visibility = Visibility.Visible;
        StatePanel.Visibility = Visibility.Visible;
        ValuePanel.Visibility = Visibility.Visible;
        Plate.Visibility = Visibility.Visible;

        var chips = _items.Where(p => p.Chip is not null).ToList();
        if (chips.Count == 0)
        {
            UpdateZoneLayout();
            Plate.Visibility = Visibility.Collapsed;
            UpdateStackLayout();
            return;
        }

        foreach (var item in chips.Where(p => p.Chip!.Kind == PreviewOverlayChipKind.Intel).OrderBy(p => p.Order))
        {
            IntelPanel.Children.Add(CreateChip(item));
        }

        foreach (var item in chips.Where(p => p.Chip!.Kind == PreviewOverlayChipKind.State).OrderBy(p => p.Order))
        {
            StatePanel.Children.Add(CreateChip(item));
        }

        foreach (var item in chips.Where(p => IsValueKind(p.Chip!.Kind)).OrderBy(p => p.Order))
        {
            ValuePanel.Children.Add(CreateChip(item));
        }

        // 先按当前有几个区块刷新顺序、间距（Plate 刚从隐藏变可见时旧 Margin 不能再用），
        // 再量非胶囊部分占掉的高度，剩下的才是可用预算。
        UpdateStackLayout();

        // 阶段 388：不限制行数——按可用高度依次铺满 预警 → 状态 → 数值；
        // 前一段用掉的高度从预算里扣掉，最后剩下的才给数值区，放不下折叠成 +N。
        var budget = AvailableChipHeight();
        var intelHeight = FoldToHeight(IntelPanel, budget);
        if (intelHeight > 0)
        {
            budget -= intelHeight + 4;
        }

        var stateHeight = FoldToHeight(StatePanel, Math.Max(0, budget));
        if (stateHeight > 0)
        {
            budget -= stateHeight + 4;
        }

        FoldToHeight(ValuePanel, Math.Max(0, budget));

        UpdateZoneLayout();
        Plate.Visibility = HasChips ? Visibility.Visible : Visibility.Collapsed;
        UpdateStackLayout();
    }

    private bool HasChips
        => IntelPanel.Children.OfType<FrameworkElement>().Any(p => p.Visibility == Visibility.Visible)
           || StatePanel.Children.OfType<FrameworkElement>().Any(p => p.Visibility == Visibility.Visible)
           || ValuePanel.Children.OfType<FrameworkElement>().Any(p => p.Visibility == Visibility.Visible);

    private static bool IsValueKind(PreviewOverlayChipKind kind)
        => kind is PreviewOverlayChipKind.Value or PreviewOverlayChipKind.Damage or PreviewOverlayChipKind.Rep;

    /// <summary>
    /// 建一枚胶囊：外观与日志监控小窗的战斗胶囊一致（圆角 10、无边框、8×2、同字号），
    /// 颜色恢复为**分类 tone**（阶段 385）：红=受损、绿=受益、紫=电子战、黄=提示、白=中性。
    /// 预警胶囊没有战斗分类，按 severity（最近 / 最新 / 降级）映射成 红 / 黄 / 灰。
    /// </summary>
    private Border CreateChip(PreviewOverlayItem item)
    {
        var chip = item.Chip!;
        var isDamage = chip.Kind == PreviewOverlayChipKind.Damage;
        var isRep = chip.Kind == PreviewOverlayChipKind.Rep;
        var isIntel = chip.Kind == PreviewOverlayChipKind.Intel;

        var tone = isIntel ? ToneOfSeverity(item.Severity) : chip.Tone;
        var foreground = ToneBrush(tone);

        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(0),
            Background = ToneSurfaceBrush(tone),
            Margin = new Thickness(0, 0, 4, 4),
            SnapsToDevicePixels = true,
            UseLayoutRounding = true,
            Opacity = chip.Dimmed ? 0.55 : 1.0,
            // 单枚胶囊永远不允许比可用宽还宽（极端情况：超长英文标签 + 大字号 + 窄窗）。
            // 真的放不下时宁可裁掉，也不能把叠加窗撑到预览窗外面。
            MaxWidth = PanelWidth(),
            ClipToBounds = true,
        };

        if (isDamage)
        {
            // 折叠时伤害永不优先被砍（见 Fold）
            border.Tag = "pinned";
        }

        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 2, 8, 2),
        };

        // 阶段 387：与日志监控一致——▼ 承受 / ▲ 输出；预警（Outgoing = null）没有箭头。
        if (chip.Outgoing is { } outgoing)
        {
            content.Children.Add(new TextBlock
            {
                Text = outgoing ? "▲" : "▼",
                FontFamily = InfoFontFamily,
                FontSize = _chipFontSize,
                Foreground = foreground,
                Opacity = 0.9,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 3, 0),
                LineHeight = Math.Round(_chipFontSize * 1.2, 2),
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            });
        }

        if (!string.IsNullOrEmpty(chip.Label))
        {
            content.Children.Add(ChipText(chip.Label, FontWeights.SemiBold, isIntel ? 0.85 : 1.0, foreground));
        }

        if (!string.IsNullOrEmpty(chip.Value))
        {
            content.Children.Add(ChipText(chip.Value, FontWeights.SemiBold, 1.0, foreground, 4));
        }

        var metaText = ComposeMeta(chip);
        if (!string.IsNullOrEmpty(metaText))
        {
            content.Children.Add(ChipText(metaText, FontWeights.Normal, 0.85, foreground, 4));
        }

        var layerBrush = isRep ? BuildLayerBrush(chip.LayerShare) : null;
        if (layerBrush is null)
        {
            border.Child = content;
        }
        else
        {
            // 遥修盾/甲/构微条贴在胶囊底边（数据可视化，不是装饰）
            var grid = new Grid();
            grid.Children.Add(content);
            grid.Children.Add(new Border
            {
                Height = 2,
                Background = layerBrush,
                CornerRadius = new CornerRadius(1),
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(3, 0, 3, 2),
                IsHitTestVisible = false,
            });
            border.Child = grid;
        }

        return border;
    }

    /// <summary>胶囊里的一段文字：统一字号，靠字重 / 透明度区分（与日志监控小窗一致）。</summary>
    private TextBlock ChipText(string text, FontWeight weight, double opacity, Brush foreground, double leftMargin = 0)
        => new()
        {
            Text = text,
            FontFamily = InfoFontFamily,
            FontSize = _chipFontSize,
            FontWeight = weight,
            Foreground = foreground,
            Opacity = opacity,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(leftMargin, 0, 0, 0),
            LineHeight = Math.Round(_chipFontSize * 1.2, 2),
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        };

    /// <summary>单位 + 副信息：预警用「跳 · 2min」，战斗用「HP 42/s」。</summary>
    private static string ComposeMeta(PreviewOverlayChip chip)
    {
        if (string.IsNullOrEmpty(chip.Meta))
        {
            return chip.Unit;
        }

        if (string.IsNullOrEmpty(chip.Unit))
        {
            return chip.Meta;
        }

        return chip.Kind == PreviewOverlayChipKind.Intel
            ? $"{chip.Unit} · {chip.Meta}"
            : $"{chip.Unit} {chip.Meta}";
    }

    /// <summary>遥修微条：盾 / 甲 / 构 三段硬边渐变；不足两段或全 0 时返回 null。</summary>
    private static Brush? BuildLayerBrush(IReadOnlyList<double>? shares)
    {
        if (shares is null || shares.Count < 3)
        {
            return null;
        }

        var total = shares[0] + shares[1] + shares[2];
        if (total <= 0 || shares.Count(p => p > 0) < 2)
        {
            return null;
        }

        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
        };

        var offset = 0d;
        var colors = new[] { LayerShieldColor, LayerArmorColor, LayerHullColor };
        for (var i = 0; i < 3; i++)
        {
            var share = shares[i] / total;
            if (share <= 0)
            {
                continue;
            }

            brush.GradientStops.Add(new GradientStop(colors[i], offset));
            offset = Math.Min(1d, offset + share);
            brush.GradientStops.Add(new GradientStop(colors[i], offset));
        }

        brush.Freeze();
        return brush;
    }

    private static readonly Color LayerShieldColor = Color.FromRgb(0x5F, 0xA8, 0xE8);
    private static readonly Color LayerArmorColor = Color.FromRgb(0xD9, 0xB4, 0x5A);
    private static readonly Color LayerHullColor = Color.FromRgb(0xE0, 0x66, 0x66);

    /// <summary>预警没有战斗分类：最近=红、最新=黄、降级=灰。</summary>
    private static string ToneOfSeverity(PreviewOverlaySeverity severity) => severity switch
    {
        PreviewOverlaySeverity.Critical => "harm",
        PreviewOverlaySeverity.Caution => "caution",
        _ => "neutral",
    };

    /// <summary>tone → 主题色（与日志监控战斗胶囊同一套：红 / 绿 / 紫 / 黄 / 中性）。</summary>
    private static Color ToneColor(string tone) => tone switch
    {
        "harm" => ThemeColor("SystemFillColorCriticalBrush", Color.FromRgb(0xC4, 0x2B, 0x1C)),
        "benefit" => ThemeColor("SystemFillColorSuccessBrush", Color.FromRgb(0x0F, 0x7B, 0x0F)),
        "ew" => Color.FromRgb(0xC0, 0x84, 0xFC),
        "caution" => ThemeColor("SystemFillColorCautionBrush", Color.FromRgb(0x9D, 0x5D, 0x00)),
        _ => ThemeColor("TextFillColorPrimaryBrush", Colors.White),
    };

    private static Color ThemeColor(string key, Color fallback)
    {
        try
        {
            return Application.Current?.TryFindResource(key) is SolidColorBrush brush ? brush.Color : fallback;
        }
        catch (Exception ex)
        {
            Core.Log.Error(ex);
            return fallback;
        }
    }

    private static Brush ToneBrush(string tone)
    {
        var brush = new SolidColorBrush(ToneColor(tone));
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// 胶囊底色：与日志监控小窗一致——tone 颜色 **12% alpha** 的透明底（0x1F）。
    /// <para>
    /// 之前这里是"tone 28% 混深色底"的不透明实色（0xE6），实机看着明显比日志监控的胶囊深、
    /// 像一块实心色块；现在直接采用日志窗口同款 TintOf 口径（0x1F），文字仍是 tone 色。
    /// </para>
    /// </summary>
    private static Brush ToneSurfaceBrush(string tone)
    {
        var color = ToneColor(tone);
        var brush = new SolidColorBrush(Color.FromArgb(0x1F, color.R, color.G, color.B));
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// 按全局位置重排叠加内容：顺序、每个元素的上间距与横向对齐都从这里统一落。
    /// <para>
    /// 上方组：Badge → InfoList → Plate（与阶段 355 的布局相同，信息向下展开）；
    /// 下方组：Plate → InfoList → Badge（整块信息翻到名字上方，名字在最下，向上展开）。
    /// 下方组内部仍保持 预警 → 状态 → 数值 的自上而下顺序，因此最靠近名字的是
    /// 数值 / 战斗胶囊；所有内容都紧贴名字这一侧。
    /// </para>
    /// <para>
    /// 间距只在“相邻的两个可见元素”之间加，避免隐藏某个区块后留下双倍空隙；
    /// 名字与普通文本行之间是 3 DIP，其余相邻元素之间是 4 DIP（与旧布局的 3 / 4 一致）。
    /// </para>
    /// </summary>
    private void UpdateStackLayout()
    {
        var alignment = HorizontalAlignment.Left;
        switch (PreviewNamePositionHelper.GetHorizontalSlot(_namePosition))
        {
            case 1:
                alignment = HorizontalAlignment.Center;
                break;
            case 2:
                alignment = HorizontalAlignment.Right;
                break;
        }

        OverlayHorizontalAlignment = alignment;
        Badge.HorizontalAlignment = alignment;
        InfoList.HorizontalAlignment = alignment;
        Plate.HorizontalAlignment = alignment;
        IntelPanel.ItemHorizontalAlignment = alignment;
        StatePanel.ItemHorizontalAlignment = alignment;
        ValuePanel.ItemHorizontalAlignment = alignment;

        var order = PreviewNamePositionHelper.IsBottom(_namePosition)
            ? new FrameworkElement[] { Plate, InfoList, Badge }
            : new FrameworkElement[] { Badge, InfoList, Plate };

        // 只调整这三个元素的相对顺序，不清空集合（避免反复卸载再挂载 InfoList 的项模板）。
        for (var i = 0; i < order.Length; i++)
        {
            var index = RootPanel.Children.IndexOf(order[i]);
            if (index == i)
            {
                continue;
            }

            if (index >= 0)
            {
                RootPanel.Children.RemoveAt(index);
            }

            RootPanel.Children.Insert(i, order[i]);
        }

        FrameworkElement? previous = null;
        foreach (var child in order)
        {
            if (child.Visibility != Visibility.Visible)
            {
                child.Margin = new Thickness(0);
                continue;
            }

            if (previous is null)
            {
                child.Margin = new Thickness(0);
            }
            else
            {
                // 名字 ↔ 文本行是 3；名字 ↔ 胶囊底板、文本行 ↔ 胶囊底板都是 4。
                var isNamePair = (ReferenceEquals(previous, Badge) && ReferenceEquals(child, InfoList))
                                 || (ReferenceEquals(previous, InfoList) && ReferenceEquals(child, Badge));
                child.Margin = new Thickness(0, isNamePair ? 3 : 4, 0, 0);
            }

            previous = child;
        }
    }


    /// <summary>zone 显隐与间距：第一个可见的 zone 不要上间距。</summary>
    private void UpdateZoneLayout()
    {
        var first = true;
        foreach (var panel in new[] { IntelPanel, StatePanel, ValuePanel })
        {
            var has = panel.Children.OfType<FrameworkElement>().Any(p => p.Visibility == Visibility.Visible);
            panel.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            if (!has)
            {
                continue;
            }

            panel.Margin = new Thickness(0, first ? 0 : 4, 0, 0);
            first = false;
        }
    }

    // ---------- 高度预算 / +N 折叠（阶段 388） ----------

    /// <summary>
    /// 把某个 zone 折叠到 maxHeight 高度内：从末尾隐藏（伤害 / +N 不参与），追加 <c>+N</c>；
    /// 返回折叠后该 zone 的实际高度（0 = 没有内容或连 +N 都放不下）。
    /// </summary>
    private double FoldToHeight(WrapPanel panel, double maxHeight)
    {
        if (panel.Children.Count == 0)
        {
            return 0;
        }

        // 清掉上一次的 +N，并恢复所有胶囊可见
        for (var i = panel.Children.Count - 1; i >= 0; i--)
        {
            if (panel.Children[i] is FrameworkElement { Tag: "overflow" })
            {
                panel.Children.RemoveAt(i);
            }
        }

        foreach (FrameworkElement child in panel.Children)
        {
            child.Visibility = Visibility.Visible;
        }

        var width = PanelWidth();
        var hidden = 0;
        var guard = 0;
        while (MeasureHeight(panel, width) > maxHeight && guard++ < 128)
        {
            var last = LastFoldable(panel) ?? LastVisible(panel);
            if (last is null)
            {
                break;
            }

            last.Visibility = Visibility.Collapsed;
            hidden++;
        }

        if (hidden == 0)
        {
            return MeasureHeight(panel, width);
        }

        var marker = CreateOverflowChip(hidden, out var markerText);
        panel.Children.Add(marker);

        guard = 0;
        while (MeasureHeight(panel, width) > maxHeight && guard++ < 128)
        {
            var next = LastFoldable(panel) ?? LastVisible(panel);
            if (next is null)
            {
                break;
            }

            next.Visibility = Visibility.Collapsed;
            hidden++;
            markerText.Text = $"+{hidden}";
        }

        // 连 +N 都放不下：这一 zone 整个让位（避免把叠加窗撑出窗口）
        if (MeasureHeight(panel, width) > maxHeight)
        {
            panel.Children.Remove(marker);
            return 0;
        }

        return MeasureHeight(panel, width);
    }

    private static double MeasureHeight(WrapPanel panel, double width)
    {
        panel.Measure(new Size(Math.Max(1, width), double.PositiveInfinity));
        return panel.DesiredSize.Height;
    }

    /// <summary>
    /// 胶囊可用高度 = 内容上限 − 名字 − 文本行 − 间距；未设置上限时返回无穷。
    /// 这里按实际 Margin 统计，上方组 / 下方组都能得到同一份真实预算（下方组只是顺序翻转）。
    /// </summary>
    private double AvailableChipHeight()
    {
        if (_maxContentHeight <= 0)
        {
            return double.PositiveInfinity;
        }

        var width = PanelWidth();
        var used = Plate.Visibility == Visibility.Visible ? Plate.Margin.Top : 0d;
        foreach (var child in new FrameworkElement[] { Badge, InfoList })
        {
            if (child.Visibility != Visibility.Visible)
            {
                continue;
            }

            child.Measure(new Size(width, double.PositiveInfinity));
            used += child.Margin.Top + child.DesiredSize.Height;
        }

        return Math.Max(0, _maxContentHeight - used);
    }

    private Border CreateOverflowChip(int count, out TextBlock text)
    {
        var foreground = ToneBrush("neutral");
        text = new TextBlock
        {
            Text = $"+{count}",
            FontFamily = InfoFontFamily,
            FontSize = _chipFontSize,
            FontWeight = FontWeights.SemiBold,
            Foreground = foreground,
            Opacity = 0.8,
            VerticalAlignment = VerticalAlignment.Center,
        };

        return new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(0),
            Background = ToneSurfaceBrush("neutral"),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(0, 0, 4, 4),
            Child = text,
            Tag = "overflow",
        };
    }

    /// <summary>兜底：连伤害（pinned）都要让位时，从末尾找任意可见胶囊（跳过 +N）。</summary>
    private static FrameworkElement? LastVisible(WrapPanel panel)
    {
        for (var i = panel.Children.Count - 1; i >= 0; i--)
        {
            if (panel.Children[i] is FrameworkElement { Visibility: Visibility.Visible } child
                && !Equals(child.Tag, "overflow"))
            {
                return child;
            }
        }

        return null;
    }

    /// <summary>下一枚可以被折叠的胶囊（从末尾找，跳过 +N 与伤害）。</summary>
    private static FrameworkElement? LastFoldable(WrapPanel panel)
    {
        for (var i = panel.Children.Count - 1; i >= 0; i--)
        {
            if (panel.Children[i] is not FrameworkElement child || child.Visibility != Visibility.Visible)
            {
                continue;
            }

            if (Equals(child.Tag, "overflow") || Equals(child.Tag, "pinned"))
            {
                continue;
            }

            return child;
        }

        return null;
    }

    /// <summary>胶囊可用的宽度：底板已经不带边框/内边距（阶段 384），直接用上限。</summary>
    private double PanelWidth()
    {
        var cap = RootPanel.MaxWidth;
        if (double.IsInfinity(cap) || cap <= 0)
        {
            return 4096;
        }

        return Math.Max(80, cap);
    }

    private static bool AreClose(double left, double right)
    {
        if (double.IsInfinity(left) || double.IsInfinity(right))
        {
            return double.IsInfinity(left) && double.IsInfinity(right);
        }

        return Math.Abs(left - right) < 0.5;
    }

    /// <summary>解析字体名；未安装/非法名称返回 null（调用方保留原字体）。</summary>
    private static FontFamily? ResolveFontFamily(string? family)
    {
        if (string.IsNullOrWhiteSpace(family))
        {
            return null;
        }

        try
        {
            return new FontFamily(family);
        }
        catch (Exception ex)
        {
            Core.Log.Error(ex);
            return null;
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(
            hwnd,
            NativeMethods.GWL_EXSTYLE,
            exStyle | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TRANSPARENT);
    }

    /// <summary>按物理像素摆放（不激活、不改 Z 序，保证仍贴在预览窗口之上）。</summary>
    public void SetBounds(int x, int y, int width, int height)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.SetWindowBounds(hwnd, x, y, Math.Max(1, width), Math.Max(1, height));
    }

    /// <summary>窗口销毁时把悬停浮层一起关掉（ToolTip 是独立 popup，不会随窗口自动消失）。</summary>
    protected override void OnClosed(EventArgs e)
    {
        _detailTip.IsOpen = false;
        base.OnClosed(e);
    }
}
