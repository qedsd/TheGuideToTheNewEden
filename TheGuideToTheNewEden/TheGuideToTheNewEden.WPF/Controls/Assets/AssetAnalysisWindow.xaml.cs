using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TheGuideToTheNewEden.WPF.Services;
using TheGuideToTheNewEden.WPF.Services.Assets;
using TheGuideToTheNewEden.WPF.Views.Windows;
using static TheGuideToTheNewEden.WPF.Controls.Assets.AssetAnalysisView;

namespace TheGuideToTheNewEden.WPF.Controls.Assets;

public partial class AssetAnalysisWindow : UserControl
{
    private const int PageSize = 100;
    private readonly AssetBrowser _browser;
    private readonly AssetFilter _filter;
    private readonly Distribution _kind;
    private readonly AnalysisMetric _metric;
    private AssetAnalysis? _report;
    private CancellationTokenSource? _query;
    private AnalysisKey? _group, _site;
    private string _sort = "Percent";
    private bool _descending = true;
    private AnalysisRow[] _sorted = [];
    private int _page;
    private double _denominator;
    private int Pages => Math.Max(1, (_sorted.Length + PageSize - 1) / PageSize);
    internal ToolWindow Shell { get; }

    internal AssetAnalysisWindow(AssetBrowser browser, AssetAnalysis report, AnalysisMetric metric,
        Distribution kind, AnalysisKey? group)
    {
        InitializeComponent();
        Shell = AssetTools.Create(this, "Assets.Analysis", 1100, 710, 580, 380);
        _browser = browser;
        _filter = report.Filter;
        _report = report;
        _metric = metric;
        _kind = kind;
        _group = group;
        browser.Updated += Refresh;
        Shell.Closed += (_, _) =>
        {
            browser.Updated -= Refresh;
            CancelQuery();
            Rows.ItemsSource = null;
        };
        Render();
    }

    private void CancelQuery()
    {
        _query?.Cancel();
        _query?.Dispose();
        _query = null;
    }

    // 保留打开时的筛选和分布依据。行情或位置补齐后优先复用概览已更新的统计结果。
    private void Refresh()
    {
        var current = _browser.Report.Current;
        _report = current?.Filter == _filter ? current : null;
        Render();
    }

    private static AnalysisRow[] Order(IReadOnlyCollection<AnalysisRow> rows, AnalysisMetric metric, string column, bool desc)
    {
        Func<AnalysisRow, double?> value = column switch
        {
            "Types" => r => r.Types, "Value" => r => r.Value, "Quantity" => r => r.Quantity,
            "Volume" => r => r.Volume, "Unit" => r => r.Unit, "Density" => r => r.Density,
            "UnitVolume" => r => r.UnitVolume, _ => r => r.Measure(metric)
        };
        if (column == "Name")
        {
            if (rows.Any(r => r.Key.Band.HasValue))
                return (desc ? rows.OrderByDescending(r => r.Key.Band) : rows.OrderBy(r => r.Key.Band)).ToArray();
            return (desc ? rows.OrderByDescending(r => r.Name) : rows.OrderBy(r => r.Name)).ToArray();
        }
        return (desc ? rows.OrderByDescending(value) : rows.OrderBy(value)).ThenBy(r => r.Name).ToArray();
    }

    private async void Render(bool reorder = false)
    {
        CancelQuery();
        var token = (_query = new()).Token;
        var report = _report;
        var catalog = _browser.Catalog;
        var prices = _browser.Prices;
        var group = _group;
        var site = _site;
        var sort = _sort;
        var descending = _descending;
        var cached = reorder && _sorted.Length > 0 ? _sorted : null;
        if (cached == null)
        {
            _sorted = [];
            Rows.ItemsSource = null;
            PageText.Text = DetailSummary.Text = "";
            Prev.IsEnabled = Next.IsEnabled = false;
            Message.Text = T("Calculating");
            BackButton.Visibility = group.HasValue ? Visibility.Visible : Visibility.Collapsed;
            PathLabel.Text = string.Join("  /  ", new[] { T(_kind.ToString()), group?.Name, site?.Name }.Where(s => s != null));
        }
        try
        {
            if (report == null)
            {
                if (catalog == null) return;
                report = await Task.Run(() => new AssetAnalysis(
                    AssetResults.Compute(catalog.Lines, _filter, true, prices, token), token), token);
                token.ThrowIfCancellationRequested();
                _report = report;
            }
            var (data, total) = await Task.Run(() =>
            {
                var rows = cached ?? (group == null ? report.Rows(_kind) : report.Children(_kind, group.Value, site, token));
                token.ThrowIfCancellationRequested();
                return (Order(rows, _metric, sort, descending), Sum(rows, _metric));
            }, token);
            token.ThrowIfCancellationRequested();
            _sorted = data;
            _denominator = total;
            Message.Text = data.Length == 0 ? LanguageService.Get("Assets.Empty") : "";
            ShowDetails();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Core.Log.Error(ex);
            if (!token.IsCancellationRequested) Message.Text = LanguageService.Get("Assets.LoadFailed");
        }
    }

    private void ShowDetails()
    {
        var items = _kind == Distribution.Items || (_group != null && (_kind != Distribution.Region || _site != null));
        Rows.RowStyle = (Style)FindResource(items ? "FluentDataGridRowStyle" : "OpenGroup");
        NameColumn.Header = items ? LanguageService.Get("Assets.Type") :
            _group == null ? T(_kind.ToString()) : LanguageService.Get("Assets.Location");
        ShareColumn.Header = T(_metric + "Share");
        TypesColumn.Visibility = items ? Visibility.Collapsed : Visibility.Visible;
        UnitColumn.Visibility = SizeColumn.Visibility = items ? Visibility.Visible : Visibility.Collapsed;
        foreach (var column in Rows.Columns)
            column.SortDirection = column.SortMemberPath != _sort ? null :
                _descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        DetailSummary.Text = F("Subtotal", _sorted.Length, Number(_denominator), T(_metric + "Unit"));
        ShowPage(_page);
    }

    private void ShowPage(int page)
    {
        if (_sorted.Length == 0) return;
        _page = Math.Clamp(page, 0, Pages - 1);
        var slice = _sorted.Skip(_page * PageSize).Take(PageSize)
            .Select(r => new Bar(_kind, r, r.Measure(_metric), _denominator)).ToArray();
        Rows.ItemsSource = slice;
        Rows.ScrollIntoView(slice[0]);
        PageText.Text = $"{_page + 1:N0} / {Pages:N0}";
        Prev.IsEnabled = _page > 0;
        Next.IsEnabled = _page + 1 < Pages;
    }

    private void Previous(object sender, RoutedEventArgs e) => ShowPage(_page - 1);
    private void Following(object sender, RoutedEventArgs e) => ShowPage(_page + 1);

    private void Open(Bar bar)
    {
        if (bar.TypeId > 0)
        {
            ItemDetailWindow.ShowItem(bar.TypeId);
            return;
        }
        if (_kind == Distribution.Region && _group != null) _site = bar.Data?.Key;
        else _group = bar.Data?.Key;
        ChangeLevel();
    }

    private void SelectRow(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGridRow { Item: Bar bar, IsSelected: true }) Open(bar);
    }

    private void OnRowKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Rows.SelectedItem is not Bar bar) return;
        e.Handled = true;
        Open(bar);
    }

    private void Back(object sender, RoutedEventArgs e)
    {
        if (_site != null) _site = null;
        else _group = null;
        ChangeLevel();
    }

    private void ChangeLevel()
    {
        _page = 0;
        _sort = "Percent";
        _descending = true;
        Render();
    }

    private void Sort(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var key = e.Column.SortMemberPath;
        _descending = key == _sort ? !_descending : key != "Name";
        _sort = key;
        _page = 0;
        Render(reorder: true);
    }
}
