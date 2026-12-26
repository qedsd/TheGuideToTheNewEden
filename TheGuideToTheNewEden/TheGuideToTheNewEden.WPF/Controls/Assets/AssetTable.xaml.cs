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
    private int _page = 1, _revision;
    private string _column = "Quantity";
    private bool _descending = true, _multi, _grouped, _records;
    private int Pages => Math.Max(1, (_sorted.Length + PageSize - 1) / PageSize);
    internal event Action<AssetRow>? Activated;
    internal string Message { set => Empty.Text = value; }

    public AssetTable()
    {
        InitializeComponent();
        ArrangeColumns();
    }

    internal void Configure(bool multi, bool grouped, bool records = false)
    {
        if (_grouped != grouped || _records != records)
        {
            _column = "Quantity";
            _descending = true;
        }
        (_multi, _grouped, _records) = (multi, grouped, records);
        ArrangeColumns();
    }

    private void ArrangeColumns()
    {
        static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
        var compact = ActualWidth < (_multi ? 820 : 665);
        CompactMoney = Show(compact);
        TypeColumn.Visibility = Show(!_records);
        ValueColumn.Visibility = Show(!compact);
        OwnerColumn.Visibility = Show(_multi && !_grouped);
        SystemColumn.Visibility = Show(!_grouped && !compact);
        SiteColumn.Visibility = Show(!_grouped);
        OwnersColumn.Visibility = Show(_multi && _grouped);
        UnitColumn.Visibility = SitesColumn.Visibility = CountColumn.Visibility = Show(_grouped);
        Numbers.Visibility = Show(ActualWidth >= 620);
        JumpLabel.Visibility = Show(ActualWidth >= 725);
        QuantityColumn.Header = LanguageService.Get(compact ? "Assets.QuantityValue" : "Assets.Quantity");
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => ArrangeColumns();

    internal void Clear(string message)
    {
        _revision++;
        _rows = null;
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
        var sorted = await Task.Run(() => AssetResults.Sort(rows, key, desc));
        if (current != _revision) return;
        _sorted = sorted;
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
        _descending = key == _column ? !_descending : key is not ("Type" or "Owner" or "Site" or "System");
        _column = key;
        await BindAsync(_rows, true);
    }

    private void ShowPage(int page, bool scroll = true)
    {
        _page = Math.Clamp(page, 1, Pages);
        var start = (_page - 1) * PageSize;
        var end = Math.Min(start + PageSize, _sorted.Length);
        var slice = _sorted[start..end];
        Rows.ItemsSource = slice;
        if (scroll && slice.Length > 0) Rows.ScrollIntoView(slice[0]);
        PageCount.Text = $"/ {Pages:N0}";
        Jump.Text = _page.ToString();
        Range.Text = $"{(end == 0 ? 0 : start + 1):N0}–{end:N0} / {_sorted.Length:N0}";
        Prev.IsEnabled = _page > 1;
        Next.IsEnabled = _page < Pages;
        Numbers.Children.Clear();
        int first = Math.Clamp(_page - 2, 1, Math.Max(1, Pages - 4));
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
        ShowPage(int.TryParse(Jump.Text, out var page) ? page : _page);
        e.Handled = true;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Rows.SelectedItem is not AssetRow row) return;
        e.Handled = true;
        Activated?.Invoke(row);
    }

    private void OpenRow(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGridRow { Item: AssetRow row, IsSelected: true }) return;
        e.Handled = true;
        Activated?.Invoke(row);
    }
}
