using TheGuideToTheNewEden.Core.Enums;
using TheGuideToTheNewEden.Core.Models.Market;
using TheGuideToTheNewEden.WPF.Services.Settings;
using Rejection = TheGuideToTheNewEden.WPF.Services.Business.ScalperCalculator.Rejection;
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
            return orders ?? throw new InvalidOperationException(LanguageService.Get(error));
        }

        var source = await FetchAsync(scope.FromType, scope.FromId,
            "BusinessPage_GettingSourceMarketOrder", "BusinessPage_GettingSourceMarketOrderFalied");
        if (source.Count == 0)
            throw new InvalidOperationException(LanguageService.Get("BusinessPage_ScalperNoSourceMatch"));

        var destination = await FetchAsync(scope.ToType, scope.ToId,
            "BusinessPage_GettingTargetMarketOrder", "BusinessPage_GettingTargetMarketOrderFalied");
        if (destination.Count == 0)
            throw new InvalidOperationException(LanguageService.Get("BusinessPage_ScalperNoDestinationMatch"));

        return await Task.Run(() => new ScalperAnalysis(scope, types, source, destination), token);
    }

    internal sealed record Result(List<ScalperItem> Items, int Matched, int MissingSource, int MissingDestination,
        string? NoticeKey);

    private (List<ScalperItem> Candidates, string? NoticeKey) Screen(ScalperSetting setting, HashSet<int> types)
    {
        var selected = new HashSet<int>(types);
        selected.ExceptWith(BusinessService.Current.GetFilterTypes().Select(p => p.TypeID));
        var items = ScalperCalculator.BuildItems(_source, _destination, selected, setting.StaleOrderDays,
            ScalperCalculator.PreferDestinationOrders(setting.SourceMarketLocation, setting.DestinationMarketLocation));
        if (items.Count == 0)
        {
            // 快照可能包含上次选中的其他物品，按本次目标回查过滤前的订单。
            if (!_source.Any(p => types.Contains((int)p.TypeId))) return ([], "BusinessPage_ScalperNoSourceMatch");
            if (!_source.Any(p => selected.Contains((int)p.TypeId))) return ([], "BusinessPage_ScalperExcluded");
            return ([], FilterReason(_source.Where(p => selected.Contains((int)p.TypeId)), setting));
        }

        var kept = ScalperCalculator.Prescreen(items, setting, out var rejected) ?? items;
        if (kept.Count > 0) return (kept, null);
        if (rejected == Rejection.NoProfit) return ([], "BusinessPage_ScalperNoProfit");
        if (rejected.HasFlag(Rejection.NoProfit)) return ([], "BusinessPage_ScalperMixedRejections");

        var matched = items.Select(p => p.InvType.TypeID).ToHashSet();
        if (rejected == Rejection.MissingDestinationBuy)
        {
            if (!_destination.Any(p => matched.Contains((int)p.TypeId)))
                return ([], "BusinessPage_ScalperNoDestinationMatch");
            var bids = _destination.Where(p => p.IsBuyOrder && matched.Contains((int)p.TypeId));
            return ([], bids.Any() ? FilterReason(bids, setting) : "BusinessPage_ScalperNoDestinationBuy");
        }
        if (rejected == Rejection.MissingSourceSell)
        {
            var asks = _source.Where(p => !p.IsBuyOrder && matched.Contains((int)p.TypeId));
            return ([], asks.Any() ? FilterReason(asks, setting) : "BusinessPage_ScalperNoSourceSell");
        }
        return ([], "BusinessPage_ScalperMissingOrders");
    }

    private static string FilterReason(IEnumerable<MarketOrder> orders, ScalperSetting setting)
    {
        var remaining = orders.Where(p => p.VolumeRemain > 0);
        if (!remaining.Any()) return "BusinessPage_ScalperNoVolume";
        var limit = TimeSpan.FromDays(Math.Max(setting.StaleOrderDays, 0));
        return remaining.Any(p => ScalperCalculator.HasEnoughTime(p, limit))
            ? "BusinessPage_ScalperOrdersFiltered" : "BusinessPage_ScalperExpiredOrders";
    }

    internal delegate Task<Dictionary<int, List<Statistic>>> FetchHistory(IEnumerable<int> ids,
        int region, CancellationToken token, Action<int, int> progress);

    public async Task<Result> CalculateAsync(ScalperSetting setting, HashSet<int> types,
        FetchHistory fetchHistory, Action<string>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        progress?.Invoke(LanguageService.Get("BusinessPage_Prescreening"));
        var (candidates, notice) = await Task.Run(() => Screen(setting, types), token);
        token.ThrowIfCancellationRequested();
        if (notice is not null) return new Result([], 0, 0, 0, notice);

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
            // 保留可查看的明细，只有整批没有盈利机会时才给出原因。
            var noticeKey = results switch
            {
                { Count: 0 } when ready.Count == 0 => "BusinessPage_ScalperMissingHistory",
                { Count: 0 } => "BusinessPage_ScalperNoSales",
                _ when results.All(p => p.ExecutableQuantity == 0) => "BusinessPage_ScalperNoFill",
                _ when results.All(p => p.TargetNetProfitAfterFees <= 0) => "BusinessPage_ScalperNoProfit",
                _ => null,
            };
            return new Result(results, ready.Count, ids.Count(id => !from.ContainsKey(id)),
                ids.Count(id => !to.ContainsKey(id)), noticeKey);
        }, token);
    }
}
