using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TheGuideToTheNewEden.WPF.Services;
using TheGuideToTheNewEden.WPF.Services.Assets;

namespace TheGuideToTheNewEden.WPF.Controls.Assets;

public partial class AssetTable : UserControl
{
    public static readonly DependencyProperty CompactMoneyProperty =
        DependencyProperty.Register(nameof(CompactMoney), typeof(Visibility), typeof(AssetTable),
            new PropertyMetadata(Visibility.Collapsed));
    public Visibility CompactMoney
    {
        get => (Visibility)GetValue(CompactMoneyProperty);
        private set => SetValue(CompactMoneyProperty, value);
    }

    private AssetRow[] _sorted = [];
    private const int PageSize = 100;
    private AssetRow[]? _rows;
    private int _revision;
    private long _page = 1;
    private long[]? _shipEnds;
    private string _column = "Value";
    private bool _descending = true, _multi;
    private AssetView _view;
    private long Total => _shipEnds is { Length: > 0 } ? _shipEnds[^1] : _sorted.Length;
    private long Pages => Math.Max(1, (Total + PageSize - 1) / PageSize);
    internal event Action<AssetRow>? Activated;
    internal string Message { set => Empty.Text = value; }

    public AssetTable()
    {
        InitializeComponent();
        ArrangeColumns();
    }

    internal void Configure(bool multi, AssetView view)
    {
        if (_view != view)
        {
            _column = view is AssetView.Records or AssetView.Contents ? "Quantity" : "Value";
            _descending = true;
            if (_rows != null) Clear("");
        }
        (_multi, _view) = (multi, view);
        var contents = view == AssetView.Contents;
        Pager.Visibility = contents ? Visibility.Collapsed : Visibility.Visible;
        Rows.RowStyle = (Style)FindResource(contents ? "FluentDataGridRowStyle" : "InteractiveRow");
        ArrangeColumns();
    }

    private void ArrangeColumns()
    {
        static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
        var ships = _view == AssetView.Ships;
        var contents = _view == AssetView.Contents;
        var grouped = _view == AssetView.Summary;
        var compact = ships || ActualWidth < (_multi ? 820 : 665);
        CompactMoney = Show(compact);
        TypeColumn.Visibility = Show(_view != AssetView.Records);
        QuantityColumn.Visibility = Show(!ships);
        ValueColumn.Visibility = Show(ships || !compact);
        OwnerColumn.Visibility = Show(_multi && !grouped);
        SystemColumn.Visibility = Show(!grouped && !compact && !contents);
        SiteColumn.Visibility = Show(!grouped && !contents);
        OwnersColumn.Visibility = Show(_multi && grouped);
        SitesColumn.Visibility = CountColumn.Visibility = Show(grouped);
        UnitColumn.Visibility = Show(grouped || ships || contents);
        FittedColumn.Visibility = CargoColumn.Visibility = Show(ships);
        CompartmentColumn.Visibility = Show(contents);
        // 窄窗口优先露出舰名与总价值，拆分金额仍可横向滚动查看。
        var valueIndex = ships && ActualWidth < (_multi ? 820 : 665) ? 1 : Rows.Columns.IndexOf(ValueColumn);
        if (ValueColumn.DisplayIndex != valueIndex) ValueColumn.DisplayIndex = valueIndex;
        TypeColumn.Header = LanguageService.Get(ships ? "Assets.Ship" : "Assets.Type");
        UnitColumn.Header = LanguageService.Get(ships ? "Assets.HullValue" : "Assets.Unit");
        ValueColumn.Header = LanguageService.Get(ships ? "Assets.ShipTotal" : "Assets.Value");
        Numbers.Visibility = Show(ActualWidth >= 620);
        JumpLabel.Visibility = Show(ActualWidth >= 725);
        QuantityColumn.Header = LanguageService.Get(compact ? "Assets.QuantityValue" : "Assets.Quantity");
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => ArrangeColumns();

    internal void Clear(string message)
    {
        _revision++;
        _rows = null;
        _shipEnds = null;
        _sorted = [];
        ShowPage(1);
        Message = message;
    }

    internal async Task BindAsync(AssetRow[] rows, bool reset)
    {
        _rows = rows;
        var current = ++_revision;
        var key = _column;
        var desc = _descending;
        var ships = _view == AssetView.Ships;
        var (sorted, ends) = await Task.Run(() =>
        {
            var ordered = AssetResults.Sort(rows, key, desc);
            // 打包舰船按堆叠排序，用累计数量定位页首，仅实例化当前页上的单船行。
            long[]? offsets = null;
            if (ships && ordered.Any(r => r.Copies > 1))
            {
                offsets = new long[ordered.Length];
                long count = 0;
                for (var i = 0; i < ordered.Length; i++) offsets[i] = count += ordered[i].Copies;
            }
            return (ordered, offsets);
        });
        if (current != _revision) return;
        _sorted = sorted;
        _shipEnds = ends;
        foreach (var column in Rows.Columns)
            column.SortDirection = column.SortMemberPath != key ? null :
                desc ? ListSortDirection.Descending : ListSortDirection.Ascending;
        ShowPage(reset ? 1 : _page, reset);
        Message = sorted.Length == 0 ? LanguageService.Get("Assets.Empty") : "";
    }

    private async void Sort(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        if (_rows == null) return;
        var key = e.Column.SortMemberPath;
        _descending = key == _column ? !_descending : key is not ("Type" or "Owner" or "Site" or "System" or "Compartment");
        _column = key;
        await BindAsync(_rows, true);
    }

    private AssetRow[] Slice(long start, long end)
    {
        if (_shipEnds == null) return _sorted[(int)start..(int)end];
        var index = Array.BinarySearch(_shipEnds, start + 1);
        if (index < 0) index = ~index;
        var rows = new AssetRow[end - start];
        for (var i = 0; i < rows.Length; i++)
        {
            if (start + i >= _shipEnds[index]) index++;
            var previous = index == 0 ? 0 : _shipEnds[index - 1];
            rows[i] = _sorted[index].ForCopy(start + i + 1 - previous);
        }
        return rows;
    }

    private void ShowPage(long page, bool scroll = true)
    {
        if (_view == AssetView.Contents)
        {
            // 单船舱室使用表格自身的行虚拟化，不截取前 100 条。
            Rows.ItemsSource = _sorted;
            if (scroll && _sorted.Length != 0) Rows.ScrollIntoView(_sorted[0]);
            return;
        }
        _page = Math.Clamp(page, 1, Pages);
        var start = (_page - 1) * PageSize;
        var end = Math.Min(start + PageSize, Total);
        var slice = Slice(start, end);
        Rows.ItemsSource = slice;
        if (scroll && slice.Length > 0) Rows.ScrollIntoView(slice[0]);
        PageCount.Text = $"/ {Pages:N0}";
        Jump.Text = _page.ToString();
        Range.Text = $"{(end == 0 ? 0 : start + 1):N0}–{end:N0} / {Total:N0}";
        Prev.IsEnabled = _page > 1;
        Next.IsEnabled = _page < Pages;
        Numbers.Children.Clear();
        var first = Math.Clamp(_page - 2, 1, Math.Max(1, Pages - 4));
        for (var i = first; i <= Math.Min(Pages, first + 4); i++)
        {
            var n = i;
            var button = new Wpf.Ui.Controls.Button
            {
                Content = n.ToString(), MinWidth = 28, Padding = new Thickness(5, 3, 5, 3),
                Margin = new Thickness(1, 0, 1, 0),
                Appearance = n == _page ? Wpf.Ui.Controls.ControlAppearance.Primary : Wpf.Ui.Controls.ControlAppearance.Transparent
            };
            button.Click += (_, _) => ShowPage(n);
            Numbers.Children.Add(button);
        }
    }

    private void Previous(object sender, RoutedEventArgs e) => ShowPage(_page - 1);
    private void Following(object sender, RoutedEventArgs e) => ShowPage(_page + 1);

    private void OnJump(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ShowPage(long.TryParse(Jump.Text, out var page) ? page : _page);
        e.Handled = true;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (Activated == null || e.Key != Key.Enter || Rows.SelectedItem is not AssetRow row) return;
        e.Handled = true;
        Activated?.Invoke(row);
    }

    // 存放位置只展示路径和悬浮提示，点击此列不触发行窗口。
    private void OnLocationMouseUp(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void OpenRow(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGridRow { Item: AssetRow row, IsSelected: true }) return;
        e.Handled = true;
        Activated?.Invoke(row);
    }
}
