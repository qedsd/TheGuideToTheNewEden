using System.Windows;
using TheGuideToTheNewEden.WPF.Services;
using TheGuideToTheNewEden.WPF.Services.Assets;
using Wpf.Ui.Controls;

namespace TheGuideToTheNewEden.WPF.Controls.Assets;

public partial class AssetStatisticsWindow : FluentWindow
{
    private readonly AssetBrowser _browser;
    private readonly bool _multi;
    private Button? _selected;
    private CancellationTokenSource? _query;

    internal AssetStatisticsWindow(AssetBrowser browser, bool multi)
    {
        InitializeComponent();
        _browser = browser;
        _multi = multi;
        Table.Activated += row => browser.ShowAsset(row, this);
        Loaded += (_, _) => Refresh();
        browser.Updated += Refresh;
        Closed += (_, _) =>
        {
            browser.Updated -= Refresh;
            CancelQuery();
            Table.Clear("");
        };
    }

    private void CancelQuery()
    {
        _query?.Cancel();
        _query?.Dispose();
    }

    private void SelectIssue(object sender, RoutedEventArgs e)
    {
        if (sender == _selected) return;
        _selected = (Button)sender;
        Render(true);
    }

    private void Refresh()
    {
        if (_browser.Display is not { } result) return;
        var pending = _browser.PricingInProgress || _browser.PriceFailed;
        Unresolved.Content = LanguageService.Format("Assets.Unresolved", result.Unknown);
        History.Content = LanguageService.Format("Assets.Fallback", pending ? "—" : result.Historical);
        Missing.Content = LanguageService.Format("Assets.Missing", pending ? "—" : result.Missing);
        History.IsEnabled = Missing.IsEnabled = !pending;
        Status.Text = _browser.PriceFailed ? LanguageService.Get("Assets.PriceFailed") :
            pending ? LanguageService.Get("Assets.Pricing") :
            _browser.Prices?.Market.Failed is > 0 and var failed ? LanguageService.Format("Assets.FailedQuotes", failed) : "";
        _selected ??= result.Unknown > 0 || pending ? Unresolved :
            result.Historical > 0 ? History : result.Missing > 0 ? Missing : Unresolved;
        Render(false);
    }

    private async void Render(bool reset)
    {
        if (_browser.Display is not { } result) return;
        CancelQuery();
        var token = (_query = new()).Token;
        foreach (var button in new[] { Unresolved, History, Missing })
            button.Appearance = button == _selected ? ControlAppearance.Primary : ControlAppearance.Transparent;
        var grouped = _selected != Unresolved;
        var history = _selected == History;
        var count = !grouped ? result.Unknown : history ? result.Historical : result.Missing;
        Description.Text = LanguageService.Get(!grouped ? "Assets.UnknownHelp" :
            history ? "Assets.FallbackHelp" : "Assets.MissingHelp");
        Table.Configure(_multi, grouped);
        if (reset || count == 0) Table.Clear(count == 0 ? LanguageService.Get("Assets.Empty") : "");
        if (count == 0) return;
        try
        {
            var rows = await Task.Run(() => grouped
                ? result.PricingRows(history, token) : result.UnknownRows(token), token);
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
