using System.Windows;
using TheGuideToTheNewEden.Core;
using TheGuideToTheNewEden.WPF.Services.Assets;
using TheGuideToTheNewEden.WPF.Services.Business;

namespace TheGuideToTheNewEden.WPF.Controls.Assets;

public partial class AssetBrowser
{
    private CancellationTokenSource? _valuation;
    private int[] _typeIds = [];
    private bool _priceFailed;
    private AssetPricing? _pricing;
    private AppraisalSetting? _settings;

    private void SetLoading(bool busy)
    {
        Pricing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Value.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        Progress.IsIndeterminate = busy;
        ProgressText.Text = T("Pricing");
        ResultsChanged?.Invoke();
    }

    private void RetryClick(object sender, RoutedEventArgs e) => _ = LoadPricesAsync();

    // 单独的任务和取消源。行情晚到时对最新筛选重算，不阻塞资产快照或位置补齐。
    private async Task LoadPricesAsync(bool force = true, int[]? additional = null)
    {
        Cancel(ref _valuation);
        var token = (_valuation = new()).Token;
        var types = _typeIds;
        _priceFailed = false;
        SetLoading(true);
        UpdateSubscriptions();
        Retry.Visibility = Visibility.Collapsed;
        long last = 0;
        void Report(string key, int done, int total)
        {
            var now = Environment.TickCount64;
            if (token.IsCancellationRequested || done != total && done > 0 && now - Interlocked.Read(ref last) < 150) return;
            Interlocked.Exchange(ref last, now);
            Dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested || Pricing.Visibility != Visibility.Visible) return;
                ProgressText.Text = $"{Services.LanguageService.Get(key)}  {done:N0} / {total:N0}";
                Progress.IsIndeterminate = total == 0;
                Progress.Maximum = Math.Max(1, total);
                Progress.Value = done;
            });
        }

        try
        {
            var settings = _settings ?? await Task.Run(AssetMarket.ReadSettings, token);
            token.ThrowIfCancellationRequested();
            _settings = settings;
            _settingsWindow?.SetPricing(settings);
            UpdateSettingsHint();
            var previous = _pricing?.Market;
            var market = await Task.Run(() => additional != null && previous != null
                ? previous.AddTypesAsync(additional, settings, Report, token, force)
                : AssetMarket.LoadAsync(types, settings, Report, token, force), token);
            token.ThrowIfCancellationRequested();
            if (types != _typeIds)
            {
                var extra = _typeIds.Except(types).ToArray();
                market = await Task.Run(() => market.AddTypesAsync(extra, settings, Report, token, force), token);
                token.ThrowIfCancellationRequested();
            }
            _pricing = new(market, _settings);
            await RenderAsync(false);
            token.ThrowIfCancellationRequested();
            SetLoading(false);
            if (market.Failed > 0) Retry.Visibility = Visibility.Visible;
            NotifyStatistics();
            Updated?.Invoke();
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            Log.Error(ex);
            _priceFailed = true;
            SetLoading(false);
            Value.Text = T("PriceFailed");
            Retry.Visibility = Visibility.Visible;
            NotifyStatistics();
            Updated?.Invoke();
        }
        finally
        {
            if (!token.IsCancellationRequested) UpdateSubscriptions();
        }
    }
}
