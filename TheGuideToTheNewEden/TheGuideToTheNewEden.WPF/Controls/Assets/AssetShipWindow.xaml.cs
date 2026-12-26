using System.Windows;
using TheGuideToTheNewEden.WPF.Views.Windows;
using System.Windows.Controls;
using TheGuideToTheNewEden.WPF.Services;
using TheGuideToTheNewEden.WPF.Services.Assets;

namespace TheGuideToTheNewEden.WPF.Controls.Assets;

public partial class AssetShipWindow : System.Windows.Controls.UserControl
{
    internal ToolWindow Shell { get; }

    private readonly AssetBrowser _browser;
    private readonly bool _multi;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _query;
    private ShipCompartment? Selected => (Compartments.SelectedItem as TabItem)?.Tag as ShipCompartment;

    internal AssetShipWindow(AssetBrowser browser, AssetRow row, bool multi)
    {
        InitializeComponent();
        Shell = AssetTools.Create(this, "Assets.ShipDetails", 920, 700, 590, 450);
        _browser = browser;
        _multi = multi;
        Table.Configure(false, AssetView.Contents);
        SetShip(row);
        browser.Updated += Refresh;
        Shell.Closed += (_, _) =>
        {
            browser.Updated -= Refresh;
            _lifetime.Cancel();
            _lifetime.Dispose();
            CancelQuery();
            Table.Clear("");
        };
    }

    private async void Refresh()
    {
        var row = (AssetRow)DataContext;
        var line = row.Line!;
        var updated = _browser.Display?.Ships?.FirstOrDefault(r =>
            r.Line!.Owner.Id == line.Owner.Id && r.Line.Item.Id == line.Item.Id);
        if (updated == null && _browser.Catalog is { } catalog)
        {
            var prices = _browser.Prices;
            var token = _lifetime.Token;
            try
            {
                updated = await Task.Run(() => row.Ship!.Refresh(catalog, prices, token), token);
                if (token.IsCancellationRequested || _browser.Catalog != catalog || _browser.Prices != prices) return;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex) { Core.Log.Error(ex); return; }
        }
        if (updated != null) SetShip(updated.ForCopy(row.Copy));
    }

    private void SetShip(AssetRow row)
    {
        var previous = (DataContext as AssetRow)?.Ship?.Inventory;
        DataContext = row;
        var ship = row.Ship!.Inventory;
        var owner = _multi ? $"{ship.Hull.Owner.Name}    ·    " : "";
        Identity.Text = $"{owner}Type ID {row.Type.Id}    ·    Item ID {ship.Hull.Item.Id}";

        // 估值补齐时沿用当前页签。位置索引改变时仍按原始槽位标记找回选择。
        if (!ReferenceEquals(previous, ship))
        {
            var key = Selected?.Key;
            Compartments.SelectionChanged -= ChangeTab;
            Compartments.Items.Clear();
            // “全部”只负责展示，不作为一个额外舱室参与计价。
            var count = ship.Compartments.Sum(c => c.Items.Length);
            Compartments.Items.Add(new TabItem { Header = $"{LanguageService.Get("Assets.AllItems")} ({count:N0})" });
            foreach (var compartment in ship.Compartments)
            {
                Compartments.Items.Add(new TabItem
                {
                    Header = $"{compartment.Label} ({compartment.Items.Length:N0})",
                    Tag = compartment
                });
            }
            Compartments.SelectedIndex = 1 + Array.FindIndex(ship.Compartments, c => c.Key == key);
            Compartments.SelectionChanged += ChangeTab;
        }
        Render(previous == null);
    }

    private void ChangeTab(object sender, SelectionChangedEventArgs e) => Render(true);

    private void CancelQuery()
    {
        _query?.Cancel();
        _query?.Dispose();
        _query = null;
    }

    private async void Render(bool reset)
    {
        CancelQuery();
        var value = ((AssetRow)DataContext).Ship!;
        var groups = value.Inventory.Compartments;
        if (groups.Length == 0)
        {
            Table.Clear(LanguageService.Get("Assets.EmptyCompartment"));
            return;
        }
        if (Selected is { } selected) groups = [selected];
        var token = (_query = new()).Token;
        if (reset) Table.Clear("");
        try
        {
            var rows = await Task.Run(() =>
            {
                var result = new AssetRow[groups.Sum(c => c.Items.Length)];
                var index = 0;
                foreach (var item in groups.SelectMany(c => c.Items))
                {
                    token.ThrowIfCancellationRequested();
                    result[index++] = value.ItemRow(item);
                }
                return result;
            }, token);
            token.ThrowIfCancellationRequested();
            await Table.BindAsync(rows, reset);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Core.Log.Error(ex);
            if (!token.IsCancellationRequested) Table.Clear(LanguageService.Get("Assets.LoadFailed"));
        }
    }
}
