using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using static TheGuideToTheNewEden.WPF.Controls.Finance.FinanceUi;

namespace TheGuideToTheNewEden.WPF.Controls.Finance;

internal sealed record Field<T>(string Title, Func<T, IComparable?> Value, double Width = 1,
    Func<T, string>? Display = null, Func<T, Brush?>? Color = null, Action<T>? Link = null);

public partial class FinanceTable : UserControl
{
    private const int Size = 100;
    private sealed record Cell(string Text, Brush? Color, string Hint, Action? Open);
    private sealed record Row(Cell[] Cells, Action Open);
    private int _page, _length, _version, _sort;
    private bool _descending;
    private Func<int, bool, Task>? _order;
    private Func<int, Row>? _row;
    private string? _schema;
    public FinanceTable() => InitializeComponent();

    internal void Clear()
    {
        ++_version;
        _order = null;
        _row = null;
        _length = 0;
        Rows.ItemsSource = null;
        Pager.Visibility = Empty.Visibility = Visibility.Collapsed;
    }

    // 保存每页的排序、页码。只对屏幕上的 100 行做格式化及创建跳转命令。
    internal void Show<TItem>(TItem[] data, int sort, Action<TItem> open, bool reset, string empty, params Field<TItem>[] fields)
    {
        var schema = string.Join("/", fields.Select(f => T(f.Title)));
        if (_schema != schema)
        {
            _schema = schema;
            _sort = sort;
            _descending = true;
            _page = 0;
            Rows.Columns.Clear();
            for (int i = 0; i < fields.Length; i++)
            {
                var field = fields[i];
                var style = new Style(typeof(TextBlock));
                style.Setters.Add(new Setter(MarginProperty, new Thickness(10, 0, 4, 0)));
                style.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
                style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
                style.Setters.Add(new Setter(ToolTipProperty, new Binding($"Cells[{i}].Hint")));
                if (field.Link != null) style.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension(Accent)));
                else if (field.Color != null)
                    style.Setters.Add(new Setter(TextBlock.ForegroundProperty, new Binding($"Cells[{i}].Color") { TargetNullValue = FindResource("TextFillColorPrimaryBrush") }));
                Rows.Columns.Add(new DataGridTextColumn
                {
                    Header = T(field.Title), ElementStyle = style, Binding = new Binding($"Cells[{i}].Text"),
                    Width = new(field.Width, DataGridLengthUnitType.Star), MinWidth = Math.Max(82, field.Width * 82),
                    CanUserSort = true, SortMemberPath = field.Title
                });
            }
        }
        if (reset) _page = 0;
        if (data.Length > 500)
        {
            Rows.ItemsSource = null;
            Pager.Visibility = Empty.Visibility = Visibility.Collapsed;
        }
        Empty.Text = empty;
        _order = async (index, descending) =>
        {
            var version = ++_version;
            var value = fields[index].Value;
            TItem[] Sorted() => (descending ? data.OrderByDescending(value) : data.OrderBy(value)).ToArray();
            var sorted = data.Length > 500 ? await Task.Run(Sorted) : Sorted();
            if (_version != version) return;
            _length = sorted.Length;
            _row = i =>
            {
                var item = sorted[i];
                return new Row(fields.Select(f =>
                {
                    var raw = f.Value(item);
                    var text = f.Display?.Invoke(item) ?? (raw is decimal d ? Money(d) : raw?.ToString() ?? "—");
                    return new Cell(text, f.Color?.Invoke(item), raw is decimal n ? Money(n) : text,
                        f.Link == null ? null : () => f.Link(item));
                }).ToArray(), () => open(item));
            };
            Fill();
        };
        _ = _order(_sort, _descending);
    }

    private void Fill()
    {
        var pages = Math.Max(1, (_length + Size - 1) / Size);
        _page = Math.Clamp(_page, 0, pages - 1);
        var offset = _page * Size;
        Rows.ItemsSource = Enumerable.Range(offset, Math.Min(Size, _length - offset)).Select(_row!).ToArray();
        for (int i = 0; i < Rows.Columns.Count; i++)
            Rows.Columns[i].SortDirection = i != _sort ? null :
                _descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        if (Rows.Items.Count > 0) Rows.ScrollIntoView(Rows.Items[0]);
        Empty.Visibility = _length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Pager.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
        Previous.IsEnabled = _page > 0;
        Following.IsEnabled = _page + 1 < pages;
        PageNumber.Text = $"{_page + 1} / {pages}";
        Count.Text = F("Records", _length);
    }

    private void Sort(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var index = Rows.Columns.IndexOf(e.Column);
        _descending = index != _sort || !_descending;
        _sort = index;
        _page = 0;
        _ = _order?.Invoke(_sort, _descending);
    }

    private void Prev(object sender, RoutedEventArgs e) { _page--; Fill(); }
    private void Next(object sender, RoutedEventArgs e) { _page++; Fill(); }

    private void OpenRow(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGridRow { Item: Row row }) return;
        e.Handled = true;
        var column = Rows.Columns.IndexOf(Rows.CurrentCell.Column);
        (column >= 0 ? row.Cells[column].Open ?? row.Open : row.Open)();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Rows.SelectedItem is Row row) { e.Handled = true; row.Open(); }
    }
}
