using System.Globalization;
using TheGuideToTheNewEden.WPF.Services.Finance;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static TheGuideToTheNewEden.WPF.Controls.Finance.FinanceUi;

namespace TheGuideToTheNewEden.WPF.Controls.Finance;

internal sealed class Composition((decimal Amount, Brush Color)[] parts, decimal total) : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var radius = Math.Min(center.X, center.Y) * .83;
        if (radius < 2) return;
        var sum = parts.Sum(p => Math.Max(0, p.Amount));
        var angle = -Math.PI / 2;
        Point At(double a) => new(center.X + radius * Math.Cos(a), center.Y + radius * Math.Sin(a));
        if (sum == 0) dc.DrawEllipse(null, new Pen((Brush)FindResource(Divider), radius * .24), center, radius, radius);
        foreach (var (amount, color) in parts.Where(p => p.Amount > 0))
        {
            var arc = 2 * Math.PI * (double)(amount / sum);
            var pen = new Pen(color, radius * .24);
            if (amount == sum) dc.DrawEllipse(null, pen, center, radius, radius);
            else
            {
                var path = new StreamGeometry();
                using (var context = path.Open())
                {
                    context.BeginFigure(At(angle), false, false);
                    context.ArcTo(At(angle + arc), new(radius, radius), 0, arc > Math.PI,
                        SweepDirection.Clockwise, true, false);
                }
                dc.DrawGeometry(null, pen, path);
            }
            angle += arc;
        }
        void Text(string text, double size, double y, string resource)
        {
            var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI Semibold"), Math.Max(1, size), (Brush)FindResource(resource), VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(formatted, new(center.X - formatted.Width / 2, center.Y + y - formatted.Height / 2));
        }
        Text(Compact(total), radius * .24, -radius * .12, "TextFillColorPrimaryBrush");
        Text("ISK", radius * .17, radius * .21, Sub);
    }
}

internal sealed class Timeline : Control
{
    private readonly record struct PointValue(DateOnly Day, decimal First, decimal Second);
    private readonly PointValue[] _points;
    private readonly bool _line;
    private readonly Action<DateOnly>? _open;
    private readonly ToolTip _tip = new();
    private int _lastIndex = -1;
    private const int Left = 65, Right = 19;

    public Timeline(Daily[] daily, Action<DateOnly> open)
    {
        _points = daily.Select(x => new PointValue(x.Day, x.Value.Income, x.Value.Expense)).ToArray();
        _open = open;
        Cursor = Cursors.Hand;
    }

    public Timeline(DayValue[] days, Func<Wealth, decimal> selector)
    {
        _line = true;
        _points = days.Select(x => new PointValue(x.Day, selector(x.Value), 0)).ToArray();
    }

    private double Step => (ActualWidth - Left - Right) / (_points[^1].Day.DayNumber - _points[0].Day.DayNumber + (_line ? 0 : 1));
    private double X(PointValue p) => Left + Step * (p.Day.DayNumber - _points[0].Day.DayNumber + (_line ? 0 : .5));

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualHeight < 50 || ActualWidth < 130 || _points.Length < 2) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var max = _points.Max(x => _line ? x.First : Math.Max(x.First, x.Second));
        var min = _line ? _points.Min(x => x.First) : 0;
        var margin = _line ? Math.Max(.01m, Math.Max((max - min) / 10, Math.Abs(max) * .001m)) : 0;
        max += margin;
        min -= margin;
        if (max <= min) max = min + 1;
        var bottom = ActualHeight - 25;
        double Y(decimal value) => bottom - (bottom - 12) * (double)((value - min) / (max - min));
        var grid = new Pen((Brush)FindResource(Divider), 1) { DashStyle = DashStyles.Dash };
        var ink = (Brush)FindResource(Sub);
        void Text(string value, double x, double y, bool centered)
        {
            var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 11, ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text, new(x - text.Width * (centered ? .5 : 1), y - text.Height / 2));
        }
        var divisions = ActualHeight < 150 ? 2 : 4;
        for (int i = 0; i <= divisions; i++)
        {
            var value = min + (max - min) * i / divisions;
            var y = Y(value);
            dc.DrawLine(grid, new(Left, y), new(ActualWidth - Right, y));
            Text(Compact(value), Left - 6, y, false);
        }
        double previous = -100;
        PointValue? last = null;
        foreach (var point in _points)
        {
            var x = X(point);
            if (point == _points[^1] || x - previous >= 42 && X(_points[^1]) - x >= 42)
            {
                Text(point.Day.ToString("MM/dd"), x, bottom + 15, true);
                previous = x;
            }
            if (_line)
            {
                var end = new Point(x, Y(point.First));
                if (last is { } prior && prior.Day.DayNumber + 1 == point.Day.DayNumber)
                {
                    var start = new Point(X(prior), Y(prior.First));
                    var area = new StreamGeometry();
                    using (var ctx = area.Open())
                    {
                        ctx.BeginFigure(start, true, true);
                        ctx.PolyLineTo([end, new(x, bottom), new(start.X, bottom)], false, false);
                    }
                    dc.PushOpacity(.12);
                    dc.DrawGeometry(Blue, null, area);
                    dc.Pop();
                    dc.DrawLine(new(Blue, 2), start, end);
                }
                dc.DrawEllipse(Blue, null, end, 3, 3);
                last = point;
            }
            else
            {
                var w = Math.Min(19, Step * .34);
                void Bar(decimal value, Brush color, double left)
                {
                    if (value > 0) dc.DrawRoundedRectangle(color, null, new(left, Y(value), w, bottom - Y(value)), 2, 2);
                }
                Bar(point.First, Green, x - w - 1);
                Bar(point.Second, Red, x + 1);
            }
        }
    }

    private int Index(double x) => Array.FindIndex(_points, p => Math.Abs(X(p) - x) <= Step * .5);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int i = Index(e.GetPosition(this).X);
        if (i == _lastIndex) return;
        _lastIndex = i;
        if (i < 0) { ToolTip = null; _tip.IsOpen = false; return; }
        var p = _points[i];
        _tip.Content = $"{p.Day:MM/dd}    " + (_line ? Money(p.First) : $"+{Money(p.First)}    −{Money(p.Second)}") + " ISK";
        ToolTip = _tip;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var i = Index(e.GetPosition(this).X);
        if (i >= 0) _open?.Invoke(_points[i].Day);
    }
}
