using System.Windows;
using System.Windows.Controls;
using TheGuideToTheNewEden.Core;
using TheGuideToTheNewEden.WPF.Services.Finance;
using TheGuideToTheNewEden.WPF.Views.Windows;
using static TheGuideToTheNewEden.WPF.Controls.Finance.FinanceUi;

namespace TheGuideToTheNewEden.WPF.Controls.Finance;

public partial class FinanceLedger : UserControl
{
    private sealed record Choice(string Title, object? Value)
    {
        public override string ToString() => Title;
    }
    private sealed record Group(int Type, string Name, long Purchased, decimal Cost, long Sold, decimal Sales)
    {
        public decimal? BuyAverage => Purchased == 0 ? null : Cost / Purchased;
        public decimal? SellAverage => Sold == 0 ? null : Sales / Sold;
    }

    private Movement[] _journal = [];
    private Trade[] _trades = [];
    private HashSet<long> _selected = [];
    private DateOnly _today;
    private bool _market, _updating = true, _grouped;
    private Dictionary<string, string> _categories = [];
    private int _period;
    private CancellationTokenSource? _filter;
    private Drill _drill = new();
    internal event Action<Movement>? OpenMovement;
    internal event Action<Trade>? OpenTrade;
    internal int Days => (int?)Selected(Period) ?? _period;
    private static object? Selected(ComboBox box) => (box.SelectedItem as Choice)?.Value;

    public FinanceLedger() => InitializeComponent();

    private static void SetChoices(ComboBox box, Choice[] choices, object? value)
    {
        box.ItemsSource = choices;
        box.SelectedIndex = Math.Max(0, Array.FindIndex(choices, c => Equals(c.Value, value)));
    }

    internal async Task BindAsync(Pilot[] pilots, DateOnly today, int period, Movement[]? movements,
        Trade[]? trades, CancellationToken token)
    {
        bool market = trades != null;
        var selected = pilots.Select(p => p.Id).ToHashSet();
        var choices = await Task.Run(() =>
        {
            if (market)
                return trades!.Where(r => selected.Contains(r.Pilot.Id)).DistinctBy(r => r.Fill.LocationId)
                    .OrderBy(r => r.Place).Select(r => new Choice(r.Place, r.Fill.LocationId)).ToArray();
            return movements!.Where(r => selected.Contains(r.Pilot.Id) && !r.Internal(selected))
                .Select(r => r.Category).Distinct().Select(k => new Choice(k, k)).ToArray();
        }, token);
        token.ThrowIfCancellationRequested();
        _updating = true;
        _market = market;
        _today = today;
        _period = period;
        _journal = movements ?? [];
        _trades = trades ?? [];
        _selected = selected;
        Query.PlaceholderText = T(market ? "TradeSearch" : "JournalSearch");
        if (!market)
        {
            _categories = choices.ToDictionary(c => c.Title, c => T(c.Title));
            _categories["Internal"] = T("Internal");
        }
        SetChoices(Role, [new(T("All"), null), .. pilots.Select(p => new Choice(p.Name, p.Id))], null);
        SetChoices(Period, [.. new[] { 7, 14, 30 }.Select(d => new Choice(F("Period", d), d))], period);
        SetChoices(Side, [new(T("Directions"), 0), new(T(market ? "Buy" : "ExternalIn"), 1),
            new(T(market ? "Sell" : "ExternalOut"), 2)], 0);
        SetChoices(Category, market ? [new(T("Locations"), null), .. choices] :
            [new(T("Types"), null), new(T("Internal"), "Internal"), new(T("External"), "External"),
                .. choices.Select(c => new Choice(T(c.Title), c.Value)).OrderBy(c => c.Title)], null);
        _updating = false;
        _grouped = false;
        await Apply(new());
    }

    internal Task Apply(Drill target)
    {
        _updating = true;
        _drill = target;
        Query.Clear();
        Role.SelectedItem = Role.Items.Cast<Choice>().FirstOrDefault(c => Equals(c.Value, target.Pilot));
        Side.SelectedIndex = target.Direction;
        Period.SelectedItem = Period.Items.Cast<Choice>().First(c => Equals(c.Value, target.Period ?? _period));
        Category.SelectedItem = Category.Items.Cast<Choice>().FirstOrDefault(c => Equals(c.Value, target.Category)) ?? Category.Items[0];
        _grouped = false;
        _updating = false;
        return FilterAsync(false);
    }

    private void Change(object sender, RoutedEventArgs e)
    {
        if (!_updating) _ = FilterAsync(sender == Query);
    }
    private void Reset(object sender, RoutedEventArgs e) => _ = Apply(new());
    private void CancelFilter()
    {
        _filter?.Cancel();
        _filter?.Dispose();
        _filter = null;
    }

    internal void Cancel()
    {
        CancelFilter();
        _updating = true;
        _journal = [];
        _trades = [];
        Tools.Children.Clear();
        Table.Clear();
    }

    private async Task FilterAsync(bool debounce)
    {
        CancelFilter();
        _filter = new();
        var token = _filter.Token;
        var query = Query.Text.Trim();
        var role = Role.SelectedIndex < 0 ? _drill.Pilot : (long?)Selected(Role);
        var category = Selected(Category);
        var direction = Side.SelectedIndex;
        var since = _today.AddDays(1 - Days);
        var until = _today;
        var drill = _drill;
        var selected = _selected;
        var trades = _trades;
        var journal = _journal;
        var grouped = _grouped;
        bool Includes(string? text) => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        bool Match(Pilot pilot, DateTime time)
        {
            token.ThrowIfCancellationRequested();
            if (!selected.Contains(pilot.Id) || role.HasValue && pilot.Id != role) return false;
            var date = DateOnly.FromDateTime(time);
            return drill.Day != null ? date == drill.Day : date >= since && date <= until;
        }

        try
        {
            if (debounce) await Task.Delay(200, token);
            if (_market)
            {
                var result = await Task.Run(() =>
                {
                    var rows = trades.Where(t => Match(t.Pilot, t.Fill.Time)
                        && (drill.Type == null || t.Fill.TypeId == drill.Type)
                        && (drill.Journal == null || t.Fill.JournalId == drill.Journal)
                        && (category == null || t.Fill.LocationId == (long)category)
                        && (direction == 0 || t.Fill.Buy == (direction == 1))
                        && (query == "" || Includes(t.Pilot.Name) || Includes(t.Item) || Includes(t.Place)
                            || Includes(t.Fill.Id.ToString()) || Includes(t.Fill.TypeId.ToString()))).ToArray();
                    var groups = rows.GroupBy(t => t.Fill.TypeId).Select(g => new Group(g.Key, g.First().Item,
                        g.Sum(t => t.Fill.Buy ? t.Fill.Quantity : 0), g.Sum(t => t.Fill.Buy ? t.Fill.Total : 0),
                        g.Sum(t => t.Fill.Buy ? 0 : t.Fill.Quantity), g.Sum(t => t.Fill.Buy ? 0 : t.Fill.Total))).ToArray();
                    return (rows, groups, cost: groups.Sum(g => g.Cost), sales: groups.Sum(g => g.Sales));
                }, token);
                token.ThrowIfCancellationRequested();
                RenderMarket(result.rows, result.groups, result.cost, result.sales, grouped);
            }
            else
            {
                var result = await Task.Run(() =>
                {
                    Totals totals = default;
                    var rows = new List<Movement>();
                    foreach (var row in journal)
                    {
                        var x = row.Line;
                        if (!Match(row.Pilot, x.Time) || drill.Journal != null && x.Id != drill.Journal) continue;
                        var inside = row.Internal(selected);
                        var key = inside ? "Internal" : row.Category;
                        if (direction != 0 && (inside || (direction == 1 ? x.Amount <= 0 : x.Amount >= 0))) continue;
                        if (category is string kind && (kind == "External" ? inside : key != kind)) continue;
                        if (query.Length != 0 && !Includes(row.Pilot.Name) && !Includes(x.Description) &&
                            !Includes(x.Reason) && !Includes(x.Reference) && !Includes(x.Id.ToString())) continue;
                        totals = totals.Add(x.Amount, key);
                        rows.Add(row);
                    }
                    return (rows: rows.ToArray(), totals);
                }, token);
                token.ThrowIfCancellationRequested();
                RenderJournal(result.rows, result.totals);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Log.Error(ex); Summary.Text = T("Error"); }
    }

    private void Header(int length)
    {
        Strip.Children.Clear();
        Tools.Children.Clear();
        Summary.Text = $"{F("Records", length)}   ·   {T("LocalTime")}   ·   ISK";
        string? filter = _drill.Day?.ToString("MM/dd") ?? (_drill.Journal.HasValue ? $"#{_drill.Journal}" :
            _drill.Type.HasValue ? $"ID {_drill.Type}" : null);
        if (filter != null) Tools.Children.Add(Link(filter + "  ×", () =>
        {
            _drill = new();
            _ = FilterAsync(false);
        }));
    }

    private void RenderJournal(Movement[] rows, Totals t)
    {
        Header(rows.Length);
        Metric(Strip, "ExternalIn", Compact(t.Income), Green, tooltip: Money(t.Income));
        Metric(Strip, "ExternalOut", Compact(t.Expense), Red, tooltip: Money(t.Expense));
        Metric(Strip, "Transfer", Compact(t.Transfer, true), Purple, tooltip: Money(t.Transfer));
        Metric(Strip, "Delta", Compact(t.Delta, true), SignColor(t.Delta) ?? Green, tooltip: Money(t.Delta));
        Tools.Children.Add(Label(T("JournalDetails"), 14, true));
        Tools.Children.Add(Link(T("Internal") + "  " + Compact(Math.Max(t.TransferIn, t.TransferOut)),
            () => _ = Apply(new((long?)Selected(Role), "Internal", Period: Days))));
        // 排序可能在工作线程，先捕获本次选择及本地化名称，避免跨线程访问 WPF 资源。
        var selected = _selected;
        var categories = _categories;
        string CategoryName(Movement m) => categories[m.Internal(selected) ? "Internal" : m.Category];
        string Memo(Movement m) => string.IsNullOrWhiteSpace(m.Line.Reason) ? m.Line.Description ?? m.Line.Reference : m.Line.Reason;
        Table.Show(rows, 0, m => OpenMovement?.Invoke(m), true, T("Empty"),
            new("Time", m => m.Line.Time, 1.17, m => m.Line.Time.ToString("MM/dd HH:mm")),
            new("Pilot", m => m.Pilot.Name), new("Category", CategoryName, 1, Link: m => OpenMovement?.Invoke(m)),
            new("Amount", m => m.Line.Amount, 1.25, m => Signed(m.Line.Amount), m => SignColor(m.Line.Amount)),
            new("After", m => m.Line.Balance, 1.36), new("Memo", Memo, 1.85));
    }

    private void RenderMarket(Trade[] rows, Group[] groups, decimal cost, decimal sales, bool grouped)
    {
        Header(rows.Length);
        Summary.Text = $"{T("Turnover")}   {Money(cost + sales)} ISK";
        Metric(Strip, "Fills", Money(rows.Length), Blue);
        Metric(Strip, "Items", Money(groups.Length), Purple);
        Metric(Strip, "Cost", Compact(cost), Red, tooltip: Money(cost));
        Metric(Strip, "Sales", Compact(sales), Green, tooltip: Money(sales));
        Tools.Children.Add(Choices(["Individual", "ByItem"], grouped ? 1 : 0, i =>
        {
            _grouped = i == 1;
            RenderMarket(rows, groups, cost, sales, _grouped);
        }));
        if (grouped)
        {
            Table.Show(groups, 7, g =>
            {
                _drill = _drill with { Type = g.Type };
                _grouped = false;
                _ = FilterAsync(false);
            }, true, T("Empty"),
                new("Item", g => g.Name, 1.4, Link: g => ItemDetailWindow.ShowItem(g.Type)),
                new("Purchased", g => g.Purchased, 1, g => Money(g.Purchased)), new("BuyAvg", g => g.BuyAverage),
                new("Cost", g => g.Cost, 1.2), new("Sold", g => g.Sold, 1, g => Money(g.Sold)),
                new("SellAvg", g => g.SellAverage), new("Sales", g => g.Sales, 1.2),
                new("Turnover", g => g.Cost + g.Sales, 1.2));
        }
        else
        {
            Table.Show(rows, 0, t => OpenTrade?.Invoke(t), true, T("Empty"),
                new("Time", t => t.Fill.Time, 1.2, t => t.Fill.Time.ToString("MM/dd HH:mm")), new("Pilot", t => t.Pilot.Name),
                new("Item", t => t.Item, 1.3, Link: t => ItemDetailWindow.ShowItem(t.Fill.TypeId)),
                new("Side", t => t.Fill.Buy, .75, t => T(t.Fill.Buy ? "Buy" : "Sell"), t => t.Fill.Buy ? Red : Green),
                new("Unit", t => t.Fill.Price, 1.05), new("Quantity", t => t.Fill.Quantity, .9, t => Money(t.Fill.Quantity)),
                new("Turnover", t => t.Fill.Total, 1.25), new("Place", t => t.Place, 1.3));
        }
    }
}
