using System.Windows;
using System.Windows.Controls;
using TheGuideToTheNewEden.WPF.Helpers;
using TheGuideToTheNewEden.WPF.Services;
using TheGuideToTheNewEden.WPF.Services.Assets;
using TheGuideToTheNewEden.WPF.Views.Windows;

namespace TheGuideToTheNewEden.WPF.Controls.Assets;

public partial class AssetAnalysisView : UserControl
{
    private AssetResults? _source;
    private CancellationTokenSource? _work;
    private AnalysisMetric _preferred;
    private bool _switching;
    internal AssetAnalysis? Current { get; private set; }
    internal event Action<AssetAnalysis, AnalysisMetric, Distribution, AnalysisKey?>? DetailRequested;
    private AnalysisMetric Metric => (AnalysisMetric)Basis.SelectedIndex;

    internal static string T(string key) => LanguageService.Get("Assets.Analysis." + key);
    internal static string F(string key, params object[] args) => LanguageService.Format("Assets.Analysis." + key, args);
    internal static string Number(double? n) => n?.ToString("#,##0.####") ?? "—";
    private static string PercentText(double? fraction) => fraction switch
    {
        null => "—",
        > 0 and < 0.001 => "<0.1%",
        _ => $"{fraction * 100:N1}%"
    };

    private static string Accent(Distribution kind) => kind switch
    {
        Distribution.Region => "#0DA88E",
        Distribution.ShipClass => "#8870DF",
        Distribution.PriceBand => "#CB6794",
        Distribution.Items => "#358FB3",
        _ => "#288FD9"
    };

    internal sealed record Bar(Distribution Kind, AnalysisRow? Data, double? AmountValue, double Total)
    {
        public int TypeId => Data?.TypeId ?? 0;
        public string Name => Data?.Name ?? T("Rest");
        public string Amount => Short(AmountValue);
        public string VolumeText => Compact(Data?.Volume);
        public string DensityText => Compact(Data?.Density);
        public string UnitText => Compact(Data?.Unit);
        public string ValueText => Compact(Data?.Value, 1_000_000_000);
        private static string Compact(double? n, double limit = 1_000_000) =>
            n >= limit ? Short(n) : Number(n);
        private static string Short(double? n) => n is > 0 and < 0.01 ? Number(n) :
            n.HasValue ? IskFormatHelper.Format(n.Value) : "—";
        public double Share => Total > 0 ? (AmountValue ?? 0) / Total * 100 : 0;
        public string Percent => PercentText(Total > 0 ? AmountValue / Total : null);
        public string Color => Data == null ? "#8998A8" : Accent(Kind);
        public string Hint => Data == null ? T("ShowAll") :
            F("RowHint", Name, Data.Types, Data.Quantity, Number(Data.Value), Number(Data.Volume), Number(Data.Density)) +
            (TypeId > 0 ? $"\n{LanguageService.Get("Assets.Unit")}  {Number(Data.Unit)} ISK" : "");
    }

    private sealed record Card(Distribution Kind, Bar[] Bars, int Count, bool TallBands)
    {
        public string Name => T(Kind.ToString());
        public string Accent => AssetAnalysisView.Accent(Kind);
        public string More => F("SeeAll", Count);
        public bool CanOpen => Count != 0;
        public int Row => Kind == Distribution.Items ? 2 : Kind is Distribution.ShipClass or Distribution.PriceBand ? 1 : 0;
        public int Column => Kind is Distribution.Region or Distribution.PriceBand ? 1 : 0;
        public int Span => Kind == Distribution.Items && !TallBands ? 2 : 1;
        public int RowSpan => Kind == Distribution.PriceBand && TallBands ? 2 : 1;
        public string EmptyText => Count > 0 ? "" : T(Kind == Distribution.ShipClass ? "NoShips" : "NeedsPrice");
    }

    public AssetAnalysisView() => InitializeComponent();

    internal void Clear()
    {
        if (_source == null && Visibility == Visibility.Collapsed) return;
        Cancel();
        Visibility = Visibility.Collapsed;
        _source = null;
        Current = null;
        Cards.ItemsSource = null;
        Body.Visibility = Visibility.Collapsed;
        Message.Text = "";
    }

    private void Cancel()
    {
        _work?.Cancel();
        _work?.Dispose();
        _work = null;
    }

    internal Task BindAsync(AssetResults source, bool reset, CancellationToken token)
    {
        _source = source;
        Current = null;
        if (reset) Overview.ScrollToTop();
        _switching = true;
        var hasValue = source.Value is > 0;
        ByValue.IsEnabled = hasValue;
        Basis.SelectedIndex = (int)(_preferred == AnalysisMetric.Value && !hasValue
            ? AnalysisMetric.Quantity : _preferred);
        _switching = false;
        return UpdateAsync(token);
    }

    internal static double Sum(IReadOnlyCollection<AnalysisRow> rows, AnalysisMetric metric) =>
        rows.Sum(r => r.Measure(metric) ?? 0);

    private static Card BuildCard(AssetAnalysis report, Distribution kind, AnalysisMetric metric)
    {
        var rows = report.Rows(kind);
        var total = Sum(rows, metric);
        var tallBands = report.Rows(Distribution.PriceBand).Count > 6;
        // 固定按单价从高到低排列，切换分布依据时区间不跳动，无报价排在最后。
        if (kind == Distribution.PriceBand)
        {
            var bands = rows.OrderByDescending(r => r.Key.Band)
                .Select(r => new Bar(kind, r, r.Measure(metric), total)).ToArray();
            return new(kind, bands, rows.Count, tallBands);
        }
        var combine = kind != Distribution.Items && rows.Count > 5;
        var entries = rows.OrderByDescending(r => r.Measure(metric)).ThenBy(r => r.Name)
            .Take(combine ? 4 : 5).Select(r => new Bar(kind, r, r.Measure(metric), total)).ToList();
        if (combine)
            entries.Add(new(kind, null, Math.Max(0, total - entries.Sum(b => b.AmountValue ?? 0)), total));
        return new(kind, entries.ToArray(), rows.Count, tallBands);
    }

    private async Task UpdateAsync(CancellationToken parent = default)
    {
        if (_source is not { } source) return;
        Cancel();
        if (source.Rows.Length == 0)
        {
            Message.Text = LanguageService.Get("Assets.Empty");
            Body.Visibility = Visibility.Collapsed;
            Cards.ItemsSource = null;
            return;
        }
        var token = (_work = CancellationTokenSource.CreateLinkedTokenSource(parent)).Token;
        var metric = Metric;
        var cached = Current;
        if (Body.Visibility != Visibility.Visible) Message.Text = T("Calculating");
        try
        {
            var (report, cards) = await Task.Run(() =>
            {
                var analysis = cached ?? new AssetAnalysis(source, token);
                var entries = Enum.GetValues<Distribution>().Select(k => BuildCard(analysis, k, metric)).ToArray();
                return (analysis, entries);
            }, token);
            token.ThrowIfCancellationRequested();
            Current = report;
            Cards.ItemsSource = cards;
            TotalVolume.Text = Number(report.Total.Volume);
            Concentration.Text = PercentText(report.TopFiveShare);
            VolumeInfo.ToolTip = T("VolumeHelp") + (report.Total.UnmeasuredTypes > 0
                ? Environment.NewLine + F("VolumeMissing", report.Total.UnmeasuredTypes) : "");
            Message.Text = "";
            Body.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Core.Log.Error(ex);
            if (token.IsCancellationRequested) return;
            Body.Visibility = Visibility.Collapsed;
            Message.Text = LanguageService.Get("Assets.LoadFailed");
        }
    }

    private void ChangeBasis(object sender, SelectionChangedEventArgs e)
    {
        if (_switching || _source == null || Basis.SelectedIndex < 0) return;
        _preferred = Metric;
        _ = UpdateAsync();
    }

    private void OpenCard(object sender, RoutedEventArgs e)
    {
        if (Current != null && sender is FrameworkElement { DataContext: Card { CanOpen: true } card })
            DetailRequested?.Invoke(Current, Metric, card.Kind, null);
    }

    private void SelectBar(object sender, RoutedEventArgs e)
    {
        if (Current == null || sender is not FrameworkElement { DataContext: Bar bar }) return;
        if (bar.TypeId > 0) ItemDetailWindow.ShowItem(bar.TypeId);
        else DetailRequested?.Invoke(Current, Metric, bar.Kind, bar.Data?.Key);
    }

    private void Resize(object sender, SizeChangedEventArgs e)
    {
        BasisGroup.Orientation = e.NewSize.Width < 530 ? Orientation.Vertical : Orientation.Horizontal;
        var panel = (ItemsPanelTemplate)FindResource(e.NewSize.Width < 770 ? "Narrow" : "Wide");
        if (Cards.ItemsPanel != panel) Cards.ItemsPanel = panel;
    }
}
