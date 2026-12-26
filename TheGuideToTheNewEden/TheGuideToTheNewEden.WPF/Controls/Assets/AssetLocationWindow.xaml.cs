using System.Windows;
using TheGuideToTheNewEden.WPF.Services;
using TheGuideToTheNewEden.WPF.Services.Assets;

namespace TheGuideToTheNewEden.WPF.Controls.Assets;

public partial class AssetLocationWindow : Wpf.Ui.Controls.FluentWindow
{
    internal AssetLocationWindow(AssetBrowser browser, AssetRow row, AssetFilter filter, bool multi)
    {
        InitializeComponent();
        DataContext = row;
        var line = row.Line!;
        Identity.Text = $"Type ID {line.Type.Id}    ·    Item ID {line.Item.Id}" +
            (line.Item.BlueprintCopy == true ? "    ·    BPC" : "");
        Character.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
        Character.Content = line.Owner.Name;
        Show(line, row.Value);
        browser.Updated += Update;
        Closed += (_, _) => browser.Updated -= Update;

        async void Update()
        {
            if (browser.Catalog is not { } catalog) return;
            var prices = browser.Prices;
            var (item, value) = await Task.Run(() =>
            {
                var same = catalog.Lines.Where(l => l.Type.Id == line.Type.Id);
                var current = same.FirstOrDefault(l => l.Item.Id == line.Item.Id && l.Owner.Id == line.Owner.Id) ?? line;
                var qty = same.Where(filter.Matches).Sum(l => l.Item.Quantity);
                return (current, prices?.Market.Price(line.Type.Id, qty, prices.Settings).Unit * current.Item.Quantity);
            });
            if (IsVisible && browser.Catalog == catalog && browser.Prices == prices) Show(item, value);
        }
    }

    private string _path = "";

    private void Show(AssetLine line, double? value)
    {
        Amount.Text = $"{line.Item.Quantity:N0} × {line.Alias ?? line.Type.Name}   ·   {value?.ToString("N2") ?? "—"} ISK";
        Unknown.Visibility = line.Place.Unknown ? Visibility.Visible : Visibility.Collapsed;
        Steps.ItemsSource = line.Place.Path;
        _path = line.Place.FullPath;
    }

    private void CopyPath(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_path);
            Copy.Content = LanguageService.Get("Assets.Copied");
        }
        catch (System.Runtime.InteropServices.COMException) { Copy.Content = LanguageService.Get("Assets.Retry"); }
    }

    private void OpenOwner(object sender, RoutedEventArgs e)
    {
        var id = ((AssetRow)DataContext).Line!.Owner.Id;
        var records = Owner as AssetRecordsWindow;
        var statistics = (records?.Owner ?? Owner) as AssetStatisticsWindow;
        Close();
        records?.Close();
        statistics?.Close();
        Dispatcher.InvokeAsync(() => Navigation.NavigateToCharacter(id, assets: true));
    }
}
