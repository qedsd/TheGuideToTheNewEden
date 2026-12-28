using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using TheGuideToTheNewEden.WPF.Services.Finance;
using static TheGuideToTheNewEden.WPF.Controls.Finance.FinanceUi;

namespace TheGuideToTheNewEden.WPF.Controls.Finance;

internal sealed record Drill(long? Pilot = null, string? Category = null, int Direction = 0,
    DateOnly? Day = null, long? Journal = null, int? Type = null, int? Period = null);

public partial class FinanceReport : UserControl
{
    private int _metric, _side;
    private TextBlock? _progress;
    internal event Action<Drill>? Journal;
    internal event Action<Pilot>? Details;
    internal event Action? Rules;

    public FinanceReport() => InitializeComponent();

    internal void Clear()
    {
        Table.Clear();
        Strip.Children.Clear();
        Links.Children.Clear();
        Chart.Children.Clear();
        Bars.Children.Clear();
        LeftAction.Content = RightAction.Content = null;
        _progress = null;
    }

    private void Start(string left, string right, string table)
    {
        Strip.Children.Clear();
        Chart.Children.Clear();
        Bars.Children.Clear();
        Links.Children.Clear();
        LeftTitle.Text = T(left);
        RightTitle.Text = T(right);
        TableTitle.Text = T(table);
        _progress = null;
    }

    private static TextBlock Notice(string message)
    {
        var label = Label(message, 13, false, Sub);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.TextWrapping = TextWrapping.Wrap;
        label.TextAlignment = TextAlignment.Center;
        return label;
    }

    private void Bar(string title, decimal value, decimal scale, Brush color, Action? open = null, bool signed = false, bool pilot = false)
    {
        var row = new DockPanel { Height = signed ? 35 : pilot ? 42 : 36, Background = Brushes.Transparent, ToolTip = title + "   " + Money(value) + " ISK" };
        if (pilot && title.Length > 0)
        {
            var tint = color.Clone();
            tint.Opacity = .12;
            var initial = Label(System.Globalization.StringInfo.GetNextTextElement(title), 13, true);
            initial.Foreground = color;
            initial.HorizontalAlignment = HorizontalAlignment.Center;
            row.Children.Add(new Border { Child = initial, Width = 27, Height = 27, CornerRadius = new(14),
                Background = tint, Margin = new(0, 0, 7, 0) });
        }
        var name = Label(title);
        name.Width = pilot ? 76 : 100;
        row.Children.Add(name);
        if (!signed)
        {
            var percent = Label(scale > 0 ? $"{value / scale:P1}" : "—", 12, false, Sub);
            percent.Width = 55;
            percent.TextAlignment = TextAlignment.Right;
            DockPanel.SetDock(percent, Dock.Right);
            row.Children.Add(percent);
        }
        var amount = Label(Compact(value, signed), 13, true);
        amount.Width = 85;
        amount.TextAlignment = TextAlignment.Right;
        if (signed) amount.Foreground = color;
        DockPanel.SetDock(amount, Dock.Right);
        row.Children.Add(amount);
        var bar = new RatioBar { Height = 7, BarBrush = color, Ratio = scale > 0 ? (double)(Math.Abs(value) * 100 / scale) : 0 };
        if (signed)
        {
            var axis = new UniformGrid { Rows = 1, Columns = 2 };
            if (value < 0) bar.FlowDirection = FlowDirection.RightToLeft;
            if (value >= 0) axis.Children.Add(new Border());
            axis.Children.Add(bar);
            var host = new Grid();
            var zero = new Border { Width = 1, HorizontalAlignment = HorizontalAlignment.Center };
            zero.SetResourceReference(Border.BackgroundProperty, Divider);
            host.Children.Add(zero);
            host.Children.Add(axis);
            row.Children.Add(host);
        }
        else
        {
            bar.SetResourceReference(RatioBar.TrackBrushProperty, Divider);
            row.Children.Add(bar);
        }
        if (open != null) Click(row, open);
        Bars.Children.Add(row);
    }

    internal void Progress(string text)
    {
        if (_progress != null) _progress.Text = text;
    }

    internal void Overview(Account[] rows, Comparison comparison, bool busy, string note)
    {
        Start("Composition", "Distribution", "RoleSummary");
        decimal? Sum(Func<Account, decimal?> select) => rows.All(a => select(a).HasValue) ? rows.Sum(select) : null;
        var cash = Sum(a => a.Cash);
        var goods = Sum(a => a.Goods);
        var listed = Sum(a => a.Listed);
        var escrow = Sum(a => a.Escrow);
        var total = cash + goods + listed + escrow;
        var change = comparison.Available ? total - comparison.Days[0].Value.Total : null;
        Metric(Strip, "Cash", Compact(cash), Blue, T("Liquid"), Money(cash), () => Journal?.Invoke(new()));
        Metric(Strip, "Goods", Compact(goods), Purple, T("Appraisal"), Money(goods), () => Rules?.Invoke(), busy);
        Metric(Strip, "Orders", Compact(listed + escrow), Gold, T("Committed"), Money(listed + escrow), () => Rules?.Invoke(), busy);
        Metric(Strip, "Total", Compact(total), Green, change.HasValue ? T("Change") + "  " + Compact(change, true) :
            busy ? T("Appraisal") : note, Money(total), busy: busy);
        LeftAction.Content = Link(T("Pricing"), () => Rules?.Invoke());
        RightAction.Content = Label(T(busy ? "Balance" : "Share"), 12, false, Sub);
        if (total is { } all)
        {
            (string Name, decimal Amount, Brush Color)[] parts =
                [("Goods", goods!.Value, Purple), ("Cash", cash!.Value, Blue), ("Listed", listed!.Value, Green), ("Escrow", escrow!.Value, Gold)];
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new() { Width = new(.82, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new());
            grid.Children.Add(new Composition(parts.Select(p => (p.Amount, p.Color)).ToArray(), all));
            var legend = new UniformGrid { Columns = 1, Rows = 4, Margin = new(6, 5, 0, 5) };
            Grid.SetColumn(legend, 1);
            var positive = parts.Sum(p => Math.Max(0, p.Amount));
            foreach (var part in parts)
            {
                var entry = new DockPanel { ToolTip = T(part.Name) + "   " + Money(part.Amount) + " ISK" };
                entry.Children.Add(new Border { Background = part.Color, Height = 9, Width = 9, CornerRadius = new(5), Margin = new(0, 0, 6, 0) });
                var ratio = Label(positive > 0 && part.Amount >= 0 ? $"{part.Amount / positive:P1}" : "—", 12, false, Sub);
                ratio.TextAlignment = TextAlignment.Right;
                ratio.Width = 54;
                DockPanel.SetDock(ratio, Dock.Right);
                entry.Children.Add(ratio);
                var amount = Label(Compact(part.Amount), 13, true);
                DockPanel.SetDock(amount, Dock.Right);
                entry.Children.Add(amount);
                entry.Children.Add(Label(T(part.Name)));
                legend.Children.Add(entry);
            }
            grid.Children.Add(legend);
            Chart.Children.Add(grid);
        }
        else Chart.Children.Add(_progress = Notice(note));
        var colors = new[] { Green, Blue, Purple, Gold };
        var index = 0;
        decimal? Ranking(Account a) => busy ? a.Cash : a.Total;
        var denominator = rows.Sum(a => Math.Max(0, Ranking(a) ?? 0));
        foreach (var row in rows.Where(a => Ranking(a).HasValue).OrderByDescending(Ranking))
            Bar(row.Pilot.Name, Ranking(row)!.Value, denominator, colors[index++ % colors.Length],
                () => Details?.Invoke(row.Pilot), pilot: true);
        if (index == 0) Bars.Children.Add(Notice(note));
        Links.Children.Add(Label(F("PilotCount", rows.Length), 12, false, Sub));
        decimal? Delta(Account a) => a.Total - comparison.Start.GetValueOrDefault(a.Pilot.Id)?.Total;
        Table.Show(rows, 1, a => Details?.Invoke(a.Pilot), false, T("Empty"),
            new("Pilot", a => a.Pilot.Name, 1.4), new("Balance", a => a.Cash, 1, a => Compact(a.Cash), Link: a => Journal?.Invoke(new(a.Pilot.Id))),
            new("Goods", a => a.Goods, 1, a => Compact(a.Goods)),
            new("Escrow", a => a.Escrow, 1, a => Compact(a.Escrow), Link: a => Details?.Invoke(a.Pilot)),
            new("Listed", a => a.Listed, 1, a => Compact(a.Listed), Link: a => Details?.Invoke(a.Pilot)),
            new("Total", a => a.Total, 1, a => Compact(a.Total)),
            new("Change", a => Delta(a), 1, a => Compact(Delta(a), true), a => SignColor(Delta(a))));
    }

    internal void Flows(Pilot[] pilots, CashFlow flow)
    {
        Start("Daily", "Categories", "RoleFlows");
        var t = flow.Total;
        var period = flow.Days.Length;
        Metric(Strip, "Income", Compact(t.Income), Green, F("Average", Compact(t.Income / period)), Money(t.Income), () => Journal?.Invoke(new(Direction: 1)));
        Metric(Strip, "Expense", Compact(t.Expense), Red, F("Average", Compact(t.Expense / period)), Money(t.Expense), () => Journal?.Invoke(new(Direction: 2)));
        Metric(Strip, "Net", Compact(t.Net, true), SignColor(t.Net) ?? Green, T("Excluded"), Money(t.Net));
        Metric(Strip, "DailyNet", Compact(t.Net / period, true), Blue, F("Period", period), Money(t.Net / period));
        var key = new StackPanel { Orientation = Orientation.Horizontal };
        key.Children.Add(new TextBlock { Text = "● " + T("In") + "    ", Foreground = Green });
        key.Children.Add(new TextBlock { Text = "● " + T("Out"), Foreground = Red });
        LeftAction.Content = key;
        Chart.Children.Add(new Timeline(flow.Days, day => Journal?.Invoke(new(Day: day, Category: "External"))));
        void Categories(int side)
        {
            _side = side;
            RightAction.Content = Choices(["Sources", "Spending"], side, Categories);
            Bars.Children.Clear();
            var values = side == 0 ? flow.Income : flow.Expenses;
            foreach (var (category, value) in values.OrderByDescending(p => p.Value))
                Bar(T(category), value, side == 0 ? t.Income : t.Expense, side == 0 ? Green : Red,
                    () => Journal?.Invoke(new(Category: category, Direction: side + 1)));
            if (values.Count == 0) Bars.Children.Add(Notice(T("Empty")));
        }
        Categories(_side);
        const string tax = "Home.Wallet.Type.Tax";
        Links.Children.Add(Link(T("Tax") + "  " + Compact(t.Tax), () => Journal?.Invoke(new(Category: tax))));
        Links.Children.Add(Link(T("Internal") + "  " + Compact(t.TransferIn), () => Journal?.Invoke(new(Category: "Internal"))));
        Totals Value(Pilot p) => flow.Roles.GetValueOrDefault(p.Id);
        Table.Show(pilots, 3, p => Journal?.Invoke(new(p.Id)), false, T("Empty"),
            new("Pilot", p => p.Name, 1.4), new("In", p => Value(p).Income, 1, p => Compact(Value(p).Income)),
            new("Out", p => Value(p).Expense, 1, p => Compact(Value(p).Expense)),
            new("Net", p => Value(p).Net, 1, p => Compact(Value(p).Net, true), p => SignColor(Value(p).Net)),
            new("Tax", p => Value(p).Tax, 1, p => Compact(Value(p).Tax), Link: p => Journal?.Invoke(new(p.Id, tax))),
            new("Transfer", p => Value(p).Transfer, 1, p => Compact(Value(p).Transfer, true), p => SignColor(Value(p).Transfer)),
            new("Delta", p => Value(p).Delta, 1, p => Compact(Value(p).Delta, true), p => SignColor(Value(p).Delta)));
    }

    internal void Growth(Account[] accounts, Comparison comparison, DateOnly today, string note, bool busy)
    {
        Start("Trend", "Contributions", "RoleGrowth");
        var days = comparison.Days;
        var start = days.FirstOrDefault();
        var end = days.LastOrDefault();
        var elapsed = start == null ? 0 : today.DayNumber - start.Day.DayNumber;
        var current = accounts.All(a => a.Total.HasValue) ? accounts.Sum(a => a.Total) : null;
        var delta = current - start?.Value.Total;
        static decimal? Rate(decimal? amount, decimal? basis) => basis > 0 ? amount / basis : null;
        static string Percent(decimal? rate) => rate?.ToString("+0.0%;-0.0%;0%") ?? "—";
        var rate = Rate(delta, start?.Value.Total);
        Metric(Strip, "Opening", Compact(start?.Value.Total), Blue, start?.Day.ToString("MM/dd") ?? "—", Money(start?.Value.Total));
        Metric(Strip, "Current", Compact(current), Purple, today.ToString("MM/dd"), Money(current), busy: busy);
        Metric(Strip, "Growth", Compact(delta, true), SignColor(delta) ?? Green,
            elapsed > 0 ? F("Average", Compact(delta / elapsed, true)) : "—", Money(delta));
        Metric(Strip, "Rate", Percent(rate), SignColor(rate) ?? Green, elapsed > 0 ? F("Period", elapsed) : "—");
        RightAction.Content = Label("ISK", 12, false, Sub);
        void Trend(int index)
        {
            _metric = index;
            LeftAction.Content = Choices(["NetWorth", "Balance", "Goods"], index, Trend);
            Chart.Children.Clear();
            if (comparison.Available)
                Chart.Children.Add(new Timeline(days, w => index == 0 ? w.Total : index == 1 ? w.Wallet : w.Goods));
            else Chart.Children.Add(_progress = Notice(note));
        }
        Trend(_metric);
        if (start != null && end != null)
        {
            var first = start.Value;
            var last = end.Value;
            var impact = new Dictionary<string, decimal>
            {
                ["Balance"] = last.Wallet - first.Wallet, ["Holdings"] = comparison.Quantity, ["Price"] = comparison.Price,
                ["Orders"] = last.Escrow + last.Listed - first.Escrow - first.Listed
            };
            if (comparison.Coverage != 0) impact["Coverage"] = comparison.Coverage;
            var max = impact.Values.Max(v => Math.Abs(v));
            foreach (var (name, amount) in impact) Bar(T(name), amount, max, SignColor(amount) ?? Blue, signed: true);
            var sum = Label(T("Growth") + "     " + Compact(delta, true), 14, true);
            sum.Margin = new(0, 8, 0, 0);
            Bars.Children.Add(sum);
        }
        else Bars.Children.Add(Link(T("Rules"), () => Rules?.Invoke()));
        Wealth? Begin(Account a) => comparison.Start.GetValueOrDefault(a.Pilot.Id);
        decimal? Change(Account a) => a.Total - Begin(a)?.Total;
        decimal? Wallet(Account a) => a.Cash - Begin(a)?.Wallet;
        decimal? Other(Account a) => Change(a) - Wallet(a);
        decimal? GrowthRate(Account a) => Rate(Change(a), Begin(a)?.Total);
        Table.Show(accounts, 5, a => Details?.Invoke(a.Pilot), false, note,
            new("Pilot", a => a.Pilot.Name, 1.4), new("Opening", a => Begin(a)?.Total, 1, a => Compact(Begin(a)?.Total)),
            new("Current", a => a.Total, 1, a => Compact(a.Total)),
            new("CashChange", a => Wallet(a), 1, a => Compact(Wallet(a), true), a => SignColor(Wallet(a))),
            new("OtherChange", a => Other(a), 1, a => Compact(Other(a), true), a => SignColor(Other(a))),
            new("Growth", a => Change(a), 1, a => Compact(Change(a), true), a => SignColor(Change(a))),
            new("Rate", a => GrowthRate(a), 1, a => Percent(GrowthRate(a)), a => SignColor(GrowthRate(a))));
    }
}
