using System.Windows;
using System.Windows.Controls;

namespace TheGuideToTheNewEden.WPF.Controls;

/// <summary>
/// 叠加层胶囊的换行面板：量测 / 换行规则完全沿用 <see cref="WrapPanel"/>，
/// 只额外支持把每一行按 <see cref="ItemHorizontalAlignment"/> 居中或靠右摆。
/// <para>
/// WPF 自带的 WrapPanel 不论自身对齐方式如何，每一行都从容器左边开始排；
/// 角色名放在右上 / 右下时，较短的最后一行胶囊会贴到整块 HUD 的左边，和角色名对不齐。
/// 这里按行（与 WrapPanel 相同的断行规则）二次排列，左对齐时仍走原始实现。
/// </para>
/// </summary>
public sealed class PreviewChipWrapPanel : WrapPanel
{
    public static readonly DependencyProperty ItemHorizontalAlignmentProperty = DependencyProperty.Register(
        nameof(ItemHorizontalAlignment),
        typeof(HorizontalAlignment),
        typeof(PreviewChipWrapPanel),
        new FrameworkPropertyMetadata(
            HorizontalAlignment.Left,
            FrameworkPropertyMetadataOptions.AffectsArrange));

    /// <summary>每一行内部的横向对齐方式（不是面板自身在父容器里的对齐）。</summary>
    public HorizontalAlignment ItemHorizontalAlignment
    {
        get => (HorizontalAlignment)GetValue(ItemHorizontalAlignmentProperty);
        set => SetValue(ItemHorizontalAlignmentProperty, value);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var alignment = ItemHorizontalAlignment;
        // 竖向换行面板与左对齐保持 WrapPanel 原样；当前叠加层只用横向胶囊。
        if (Orientation != Orientation.Horizontal
            || alignment is not (HorizontalAlignment.Center or HorizontalAlignment.Right))
        {
            return base.ArrangeOverride(finalSize);
        }

        var line = new List<UIElement>();
        var y = 0d;
        var lineWidth = 0d;
        var lineHeight = 0d;
        foreach (UIElement child in InternalChildren)
        {
            var size = child.DesiredSize;
            if (line.Count > 0 && lineWidth + size.Width > finalSize.Width)
            {
                ArrangeLine(line, lineWidth, lineHeight, finalSize.Width, y, alignment);
                y += lineHeight;
                line.Clear();
                lineWidth = 0d;
                lineHeight = 0d;
            }

            line.Add(child);
            lineWidth += size.Width;
            lineHeight = Math.Max(lineHeight, size.Height);
        }

        if (line.Count > 0)
        {
            ArrangeLine(line, lineWidth, lineHeight, finalSize.Width, y, alignment);
        }

        return finalSize;
    }

    private static void ArrangeLine(
        List<UIElement> line,
        double lineWidth,
        double lineHeight,
        double containerWidth,
        double y,
        HorizontalAlignment alignment)
    {
        var x = alignment == HorizontalAlignment.Center
            ? Math.Max(0d, (containerWidth - lineWidth) / 2d)
            : Math.Max(0d, containerWidth - lineWidth);
        foreach (var child in line)
        {
            child.Arrange(new Rect(x, y, child.DesiredSize.Width, child.DesiredSize.Height));
            x += child.DesiredSize.Width;
        }
    }
}
