using System.Windows;
using TheGuideToTheNewEden.WPF.Views.Windows;
using TheGuideToTheNewEden.WPF.Services;
using TheGuideToTheNewEden.WPF.Services.Assets;

namespace TheGuideToTheNewEden.WPF.Controls.Assets;

public partial class AssetLocationWindow : System.Windows.Controls.UserControl
{
    internal ToolWindow Shell { get; }

    internal AssetLocationWindow(AssetBrowser browser, AssetRow row, AssetFilter filter, bool multi)
    {
        InitializeComponent();
        Shell = AssetTools.Create(this, "Assets.Location", 620, 645, 430, 410);
        DataContext = row;
        var line = row.Line!;
        Identity.Text = $"Type ID {line.Type.Id}    ·    Item ID {line.Item.Id}" +
            (line.Item.BlueprintCopy == true ? "    ·    BPC" : "");
        Character.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
        Character.Content = line.Owner.Name;
        Show(line, row.Value);
        browser.Updated += Update;
        Shell.Closed += (_, _) => browser.Updated -= Update;

        async void Update()
        {
            if (browser.Catalog is not { } catalog) return;
            var prices = browser.Prices;
            var (item, quote) = await Task.Run(() =>
            {
                var same = catalog.Lines.Where(l => l.Type.Id == line.Type.Id);
                var current = same.FirstOrDefault(l => l.Item.Id == line.Item.Id && l.Owner.Id == line.Owner.Id) ?? line;
                var qty = same.Where(filter.Matches).Sum(l => l.Item.Quantity);
                return (current, prices?.Market.Price(line.Type.Id, qty, prices.Settings));
            });
            if (IsVisible && browser.Catalog == catalog && browser.Prices == prices)
            {
                var updated = new AssetRow(item.Type, item.Item.Quantity, quote, item, [], 1, 1);
                DataContext = updated;
                Show(item, updated.Value);
            }
        }
    }

    private void Show(AssetLine line, double? value)
    {
        Amount.Text = $"{LanguageService.Get("Assets.Quantity")}  {line.Item.Quantity:N0}   ·   {value?.ToString("N2") ?? "—"} ISK";
        Unknown.Visibility = line.Place.Unknown ? Visibility.Visible : Visibility.Collapsed;
        Steps.ItemsSource = line.Place.Path;
    }

    private void OpenOwner(object sender, RoutedEventArgs e)
    {
        var id = ((AssetRow)DataContext).Line!.Owner.Id;
        Shell.Close();
        Dispatcher.InvokeAsync(() => Navigation.NavigateToCharacter(id, assets: true));
    }
}
