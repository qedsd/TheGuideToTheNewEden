using TheGuideToTheNewEden.WPF.Helpers;

namespace TheGuideToTheNewEden.WPF.Services.Assets;

internal enum Distribution { Category, Region, ShipClass, PriceBand, Items }
internal enum AnalysisMetric { Value, Quantity, Volume }

internal readonly record struct AnalysisKey(string Name, int TypeId = 0, long SiteId = 0, int? Band = null);

// 汇总行的单价只由原筛选范围的商业估价决定，向下查看某一站点时不再重新算按量加权价。
internal sealed class AnalysisRow(AnalysisKey key)
{
    private HashSet<int>? _types;
    private double _pricedVolume, _pricedValue;
    public AnalysisKey Key => key;
    public string Name => key.Name;
    public int TypeId => key.TypeId;
    public int Types => _types?.Count ?? 1;
    public long Quantity { get; private set; }
    public double? Value { get; private set; }
    public double? Volume { get; private set; }
    public double? Unit { get; private set; }
    public double? UnitVolume { get; private set; }
    public double? Density => _pricedVolume > 0 ? _pricedValue / _pricedVolume : null;
    public int UnmeasuredTypes { get; private set; }

    public void Add(AssetRow row, long quantity)
    {
        var size = row.Type.UnitVolume;
        if (TypeId != 0)
        {
            Unit = row.Quote is { Missing: false } ? row.Unit : null;
            UnitVolume = size > 0 ? size : null;
        }
        else if ((_types ??= []).Add(row.Type.Id) && !(size > 0)) UnmeasuredTypes++;

        Quantity += quantity;
        if (row.Unit is { } price) Value = (Value ?? 0) + price * quantity;
        if (!(size > 0)) return;
        Volume = (Volume ?? 0) + size * quantity;
        if (row.Quote is { Missing: false, Unit: > 0 } quote)
        {
            _pricedVolume += size * quantity;
            _pricedValue += quote.Unit * quantity;
        }
    }

    public double? Measure(AnalysisMetric metric) => metric switch
    {
        AnalysisMetric.Quantity => Quantity,
        AnalysisMetric.Volume => Volume,
        _ => Value
    };
}

internal sealed class AssetAnalysis
{
    private sealed record Item(AssetRow Row, AnalysisKey Category, AnalysisKey? ShipClass, AnalysisKey Band)
    {
        public AnalysisKey Type => new(Row.Type.Name, Row.Type.Id);
    }

    private readonly AssetResults _source;
    private readonly Dictionary<int, Item> _items = [];
    private readonly Dictionary<Distribution, Dictionary<AnalysisKey, AnalysisRow>> _groups = [];

    public AnalysisRow Total { get; } = new(new(""));
    public double? TopFiveShare { get; }
    public AssetFilter Filter => _source.Filter;

    // 区间左闭右开，标签和归档使用同一组 ISK 分界值。
    private static readonly double[] PriceLimits =
    [
        1_000, 100_000, 10_000_000, 100_000_000, 500_000_000,
        1_000_000_000, 5_000_000_000, 10_000_000_000, 50_000_000_000
    ];

    private static int PriceBand(AssetQuote? quote)
    {
        if (quote is not { Missing: false, Unit: > 0 } q) return PriceLimits.Length + 1;
        for (var i = 0; i < PriceLimits.Length; i++)
            if (q.Unit < PriceLimits[i]) return i;
        return PriceLimits.Length;
    }

    private static AnalysisKey[] CreateBands()
    {
        var labels = PriceLimits.Select(IskFormatHelper.Format).ToArray();
        var bands = new AnalysisKey[labels.Length + 2];
        bands[0] = new(LanguageService.Format("Assets.Analysis.BandBelow", labels[0]), Band: 0);
        for (var i = 1; i < labels.Length; i++)
            bands[i] = new($"{labels[i - 1]} – {labels[i]}", Band: i);
        bands[^2] = new(LanguageService.Format("Assets.Analysis.BandAbove", labels[^1]), Band: labels.Length);
        bands[^1] = new(LanguageService.Get("Assets.Analysis.BandMissing"));
        return bands;
    }

    private static void Add(Dictionary<AnalysisKey, AnalysisRow> groups, AnalysisKey key, AssetRow row, long quantity)
    {
        if (!groups.TryGetValue(key, out var total)) groups.Add(key, total = new(key));
        total.Add(row, quantity);
    }

    public AssetAnalysis(AssetResults source, CancellationToken token)
    {
        _source = source;
        foreach (var kind in Enum.GetValues<Distribution>()) _groups.Add(kind, []);
        var unknown = LanguageService.Get("Assets.Unknown");
        var bands = CreateBands();

        foreach (var row in source.Rows)
        {
            token.ThrowIfCancellationRequested();
            var type = row.Type;
            var item = new Item(row,
                new(string.IsNullOrWhiteSpace(type.Category) ? unknown : type.Category),
                type.CategoryId == 6 ? new(string.IsNullOrWhiteSpace(type.GroupName) ? unknown : type.GroupName) : null,
                bands[PriceBand(row.Quote)]);
            _items.Add(type.Id, item);
            Total.Add(row, row.Quantity);
            Add(_groups[Distribution.Category], item.Category, row, row.Quantity);
            if (item.ShipClass is { } group) Add(_groups[Distribution.ShipClass], group, row, row.Quantity);
            if (source.Value.HasValue) Add(_groups[Distribution.PriceBand], item.Band, row, row.Quantity);
            Add(_groups[Distribution.Items], item.Type, row, row.Quantity);
        }

        // 同一物品类型可能分散在多个星域，按每条记录的实际位置归集。
        foreach (var line in source.Lines)
        {
            token.ThrowIfCancellationRequested();
            if (!_items.TryGetValue(line.Type.Id, out var item) || !source.Filter.Matches(line)) continue;
            Add(_groups[Distribution.Region], new(line.Place.Region), item.Row, line.Item.Quantity);
        }
        if (source.Value is > 0)
            TopFiveShare = source.Rows.OrderByDescending(r => r.Value).Take(5).Sum(r => r.Value ?? 0) / source.Value;
    }

    public IReadOnlyCollection<AnalysisRow> Rows(Distribution kind) => _groups[kind].Values;

    public IReadOnlyCollection<AnalysisRow> Children(Distribution kind, AnalysisKey group, AnalysisKey? site,
        CancellationToken token)
    {
        var rows = new Dictionary<AnalysisKey, AnalysisRow>();
        if (kind != Distribution.Region)
        {
            foreach (var item in _items.Values)
            {
                token.ThrowIfCancellationRequested();
                var match = kind switch
                {
                    Distribution.Category => item.Category == group,
                    Distribution.ShipClass => item.ShipClass == group,
                    Distribution.PriceBand => item.Band == group,
                    _ => false
                };
                if (match) Add(rows, item.Type, item.Row, item.Row.Quantity);
            }
            return rows.Values;
        }
        foreach (var line in _source.Lines)
        {
            token.ThrowIfCancellationRequested();
            if (!_items.TryGetValue(line.Type.Id, out var item) || !_source.Filter.Matches(line)) continue;
            if (line.Place.Region != group.Name) continue;
            if (site is { } s && line.Place.Id != s.SiteId) continue;
            var key = item.Type;
            if (site == null)
            {
                var place = line.Place;
                var name = place.Unknown || place.Site.StartsWith(place.System, StringComparison.OrdinalIgnoreCase)
                    ? place.Site : $"{place.System} · {place.Site}";
                key = new(name, SiteId: place.Id);
            }
            Add(rows, key, item.Row, line.Item.Quantity);
        }
        return rows.Values;
    }
}
