using TheGuideToTheNewEden.Core.Enums;
using TheGuideToTheNewEden.Core.Models.Market;
using TheGuideToTheNewEden.WPF.Services.Settings;
using MarketOrder = TheGuideToTheNewEden.Core.Models.Market.Order;

namespace TheGuideToTheNewEden.WPF.Services.Business;

/// <summary>一轮取数的原始订单及已拉取的历史。页面重算和助手使用相同的筛选与计算过程。</summary>
internal sealed class ScalperAnalysis
{
    internal readonly record struct Scope(GameServerType Server, bool SkipStructures,
        MarketLocationType FromType, long FromId, int FromRegion,
        MarketLocationType ToType, long ToId, int ToRegion, DateTime Day)
    {
        public static Scope Current(ScalperSetting setting)
        {
            var from = setting.SourceMarketLocation;
            var to = setting.DestinationMarketLocation;
            return new(GameServerSelectorService.Value, MarketOrderSettingService.ScalperSikpStructureValue,
                from.Type, from.Id, from.RegionId, to.Type, to.Id, to.RegionId, DateTime.UtcNow.Date);
        }
    }

    private readonly Scope _scope;
    private readonly HashSet<int> _types;
    private readonly List<MarketOrder> _source;
    private readonly List<MarketOrder> _destination;
    private readonly Dictionary<int, Dictionary<int, List<Statistic>>> _history = [];

    internal ScalperAnalysis(Scope scope, HashSet<int> types, List<MarketOrder> source, List<MarketOrder> destination)
    {
        _scope = scope;
        _types = new HashSet<int>(types);
        // 仅保留选中物品的订单，不在这里应用可变的排除列表、新鲜度或盈利预筛。
        _source = source.Where(p => types.Contains((int)p.TypeId)).ToList();
        _destination = destination.Where(p => types.Contains((int)p.TypeId)).ToList();
    }

    public bool Covers(Scope scope, HashSet<int> types) => scope == _scope && types.IsSubsetOf(_types);

    public static async Task<ScalperAnalysis> LoadAsync(Scope scope, HashSet<int> types,
        Action<string>? progress, CancellationToken token)
    {
        var service = MarketOrderService.Current;
        async Task<List<MarketOrder>> FetchAsync(MarketLocationType type, long id, string status, string error)
        {
            token.ThrowIfCancellationRequested();
            var label = LanguageService.Get(status);
            progress?.Invoke(label);
            void Report(int page, int total) => progress?.Invoke($"{label} ({page}/{total})");
            var orders = type switch
            {
                MarketLocationType.Region => await service.GetAllRegionOrdersAsync(id, scope.SkipStructures, token, Report),
                MarketLocationType.SolarSystem => await service.GetSolarSystemOrdersAsync((int)id, scope.SkipStructures, token, Report),
                MarketLocationType.Structure => await service.GetStructureOrdersAsync(id, token),
                _ => null,
            };
            token.ThrowIfCancellationRequested();
            return orders is { Count: > 0 } ? orders : throw new InvalidOperationException(LanguageService.Get(error));
        }

        var source = await FetchAsync(scope.FromType, scope.FromId,
            "BusinessPage_GettingSourceMarketOrder", "BusinessPage_GettingSourceMarketOrderFalied");
        var destination = await FetchAsync(scope.ToType, scope.ToId,
            "BusinessPage_GettingTargetMarketOrder", "BusinessPage_GettingTargetMarketOrderFalied");
        return await Task.Run(() => new ScalperAnalysis(scope, types, source, destination), token);
    }

    internal sealed record Result(List<ScalperItem> Items, int Candidates, int Matched, int MissingSource, int MissingDestination);
    internal delegate Task<Dictionary<int, List<Statistic>>> FetchHistory(IEnumerable<int> ids,
        int region, CancellationToken token, Action<int, int> progress);

    public async Task<Result> CalculateAsync(ScalperSetting setting, HashSet<int> types,
        FetchHistory fetchHistory, Action<string>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var selected = new HashSet<int>(types);
        selected.ExceptWith(BusinessService.Current.GetFilterTypes().Select(p => p.TypeID));
        progress?.Invoke(LanguageService.Get("BusinessPage_Prescreening"));
        var candidates = await Task.Run(() =>
        {
            var items = ScalperCalculator.BuildItems(_source, _destination, selected, setting.StaleOrderDays,
                ScalperCalculator.PreferDestinationOrders(setting.SourceMarketLocation, setting.DestinationMarketLocation));
            return ScalperCalculator.Prescreen(items, setting) ?? items;
        }, token);

        var ids = candidates.Select(p => p.InvType.TypeID).ToList();
        async Task<Dictionary<int, List<Statistic>>> HistoryAsync(int region, string status)
        {
            token.ThrowIfCancellationRequested();
            if (!_history.TryGetValue(region, out var history))
            {
                _history[region] = history = [];
            }

            var missing = ids.Where(id => !history.ContainsKey(id)).ToList();
            if (missing.Count > 0)
            {
                var label = LanguageService.Get(status);
                progress?.Invoke(label);
                var batch = await fetchHistory(missing, region, token,
                    (done, total) => progress?.Invoke($"{label} ({done}/{total})"));
                token.ThrowIfCancellationRequested();
                foreach (var (id, data) in batch)
                {
                    if (data.Count > 0) history[id] = data;
                }
            }

            return history;
        }

        var from = await HistoryAsync(_scope.FromRegion, "BusinessPage_GettingSourceMarketHistyory");
        var to = _scope.FromRegion == _scope.ToRegion
            ? from : await HistoryAsync(_scope.ToRegion, "BusinessPage_GettingTargetMarketHistyory");
        progress?.Invoke(LanguageService.Get("BusinessPage_Analyzing"));
        return await Task.Run(() =>
        {
            ScalperCalculator.SetHistory(candidates, from, to);
            var ready = candidates.Where(p => p.SourceStatistics is { Count: > 0 }
                && p.DestinationStatistics is { Count: > 0 }).ToList();
            var results = ScalperCalculator.Calculate(ready, setting);
            token.ThrowIfCancellationRequested();
            return new Result(results, candidates.Count, ready.Count, ids.Count(id => !from.ContainsKey(id)),
                ids.Count(id => !to.ContainsKey(id)));
        }, token);
    }
}
