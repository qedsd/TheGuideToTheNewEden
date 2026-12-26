using System.Windows;
using TheGuideToTheNewEden.WPF.Views.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using TheGuideToTheNewEden.WPF.Services;
using TheGuideToTheNewEden.WPF.Services.Assets;

namespace TheGuideToTheNewEden.WPF.Controls.Assets;

public partial class AssetRecordsWindow : System.Windows.Controls.UserControl
{
    internal ToolWindow Shell { get; }

    private readonly AssetBrowser _browser;
    private readonly AssetFilter _filter;
    private readonly int _typeId;
    private CancellationTokenSource? _query;
    private AssetFilter Scope => Filtered.IsChecked == true ? _filter : new(_filter.Owners, "", [], []);

    internal AssetRecordsWindow(AssetBrowser browser, AssetRow row, AssetFilter filter, bool multi)
    {
        InitializeComponent();
        Shell = AssetTools.Create(this, "Assets.Records", 1000, 740, 590, 450);
        _browser = browser;
        _filter = filter;
        _typeId = row.Type.Id;
        DataContext = row;
        Identity.Text = $"Type ID {_typeId}";
        Filtered.Visibility = filter.Places.Count != 0 || filter.Search != ""
            ? Visibility.Visible : Visibility.Collapsed;
        Distribution.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
        Table.Configure(multi, AssetView.Records);
        Table.Activated += r => browser.ShowTool(new AssetLocationWindow(browser, r, Scope, multi).Shell, Shell);
        Loaded += (_, _) => Render(true);
        browser.Updated += OnUpdated;
        Shell.Closed += (_, _) =>
        {
            browser.Updated -= OnUpdated;
            CancelQuery();
        };
    }

    private void OnUpdated() => Render(false);
    private void ToggleFilter(object sender, RoutedEventArgs e) => Render(true);
    private void CancelQuery()
    {
        _query?.Cancel();
        _query?.Dispose();
    }

    private async void Render(bool reset)
    {
        if (_browser.Catalog is not { } catalog) return;
        CancelQuery();
        var token = (_query = new()).Token;
        var scope = Scope;
        var prices = _browser.Prices;
        try
        {
            var (result, owners) = await Task.Run(() =>
            {
                var lines = catalog.Lines.Where(l => l.Type.Id == _typeId).ToList();
                var result = AssetResults.Compute(lines, scope, false, prices, token);
                var owners = result.Rows.GroupBy(r => r.Line!.Owner)
                    .Select(g => (g.Key.Name, Quantity: g.Sum(r => r.Quantity)))
                    .OrderByDescending(o => o.Quantity).ToList();
                return (result, owners);
            }, token);
            token.ThrowIfCancellationRequested();
            var unit = result.Rows.FirstOrDefault()?.Unit;
            Totals.Text = LanguageService.Format("Assets.RecordTotals", result.Rows.Length, result.Quantity,
                unit?.ToString("N2") ?? "—", result.Value?.ToString("N2") ?? "—");
            if (owners.Count > 3)
            {
                long rest = owners.Skip(3).Sum(o => o.Quantity);
                owners.RemoveRange(3, owners.Count - 3);
                owners.Add((LanguageService.Get("Assets.Others"), rest));
            }
            Bar.ColumnDefinitions.Clear();
            Bar.Children.Clear();
            Legend.Children.Clear();
            Color[] colors = [Color.FromRgb(14, 151, 224), Color.FromRgb(16, 179, 152),
                Color.FromRgb(142, 111, 241), Color.FromRgb(138, 156, 179)];
            foreach (var (name, amount) in owners)
            {
                var index = Bar.Children.Count;
                var brush = new SolidColorBrush(colors[index]);
                Bar.ColumnDefinitions.Add(new() { Width = new GridLength((double)amount / result.Quantity, GridUnitType.Star) });
                var segment = new Rectangle { Fill = brush };
                Grid.SetColumn(segment, index);
                Bar.Children.Add(segment);
                Legend.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = brush });
                Legend.Children.Add(new TextBlock { Text = $"{name}  {amount:N0}", Margin = new Thickness(6, 0, 18, 0), FontSize = 12 });
            }
            await Table.BindAsync(result.Rows, reset);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Core.Log.Error(ex);
            Table.Clear(LanguageService.Get("Assets.LoadFailed"));
        }
    }
}
