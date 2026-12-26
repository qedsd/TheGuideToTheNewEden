using TheGuideToTheNewEden.Core.Models.Market;
using TheGuideToTheNewEden.WPF.Services.Business;
using TheGuideToTheNewEden.WPF.Services.Settings;
using PriceType = TheGuideToTheNewEden.Core.Models.Market.ScalperSetting.PriceType;

namespace TheGuideToTheNewEden.WPF.Services.Assets;

/// <summary>当前资产快照的卖单簿。筛选时只需要重新计算数量相关的单价，翻页、排序不取行情。</summary>
internal sealed class AssetMarket
{
    // 只保留最近一份完整行情。由多角色切到其中一个角色时，可直接用相同市场的报价。
    private sealed record CacheEntry((Core.Enums.GameServerType Server, MarketLocationType Type, long Id) Key,
        HashSet<int> Types, AssetMarket Market, DateTimeOffset Expires);
    private static CacheEntry? _recent;
    private readonly Dictionary<int, List<Order>> _orders;
    private readonly Dictionary<int, List<Statistic>> _history;
    public int Failed { get; }

    internal AssetMarket(Dictionary<int, List<Order>> orders, Dictionary<int, List<Statistic>> history, int failed)
        => (_orders, _history, Failed) = (orders, history, failed);

    internal static AppraisalSetting ReadSettings()
    {
        var setting = AppraisalSettingService.Load();
        if (setting.SellPriceType is not (PriceType.SellTop or PriceType.SellTop5 or PriceType.SellAvailable))
            setting.SellPriceType = PriceType.SellTop;
        return setting;
    }

    public AssetQuote Price(int typeId, long quantity, AppraisalSetting settings)
    {
        _orders.TryGetValue(typeId, out var orders);
        _history.TryGetValue(typeId, out var history);
        var price = AppraisalService.SellUnitPrice(orders, history, settings, quantity);
        return new(price, orders is not { Count: > 0 }, price <= 0 && settings.SellPercent > 0);
    }

    // 位置补齐后可能发现当前驾驶的舰型。只补查新增类型，保留已取得的卖单和历史价。
    public async Task<AssetMarket> AddTypesAsync(int[] ids, AppraisalSetting settings,
        Action<string, int, int> progress, CancellationToken token, bool force)
    {
        try
        {
            var extra = await LoadAsync(ids, settings, progress, token, force, cacheResult: false);
            var orders = new Dictionary<int, List<Order>>(_orders);
            var history = new Dictionary<int, List<Statistic>>(_history);
            foreach (var id in ids)
            {
                if (extra._orders.TryGetValue(id, out var values)) orders[id] = values;
                if (extra._history.TryGetValue(id, out var prices)) history[id] = prices;
            }
            return new(orders, history, Failed + extra.Failed);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            Core.Log.Error(ex);
            return new(_orders, _history, Failed + ids.Length);
        }
    }

    public static async Task<AssetMarket> LoadAsync(IEnumerable<int> types, AppraisalSetting setting,
        Action<string, int, int> progress, CancellationToken token, bool force, bool cacheResult = true)
    {
        var location = setting.Location ?? throw new InvalidOperationException("Missing market");
        await AppraisalService.ResolveRegionAsync(location);
        if (location.RegionId <= 0) throw new InvalidOperationException("Missing market region");
        token.ThrowIfCancellationRequested();
        var ids = types.ToHashSet();
        var key = (GameServerSelectorService.Value, location.Type, location.Id);
        if (!force && Volatile.Read(ref _recent) is { } cached && cached.Key == key &&
            cached.Expires > DateTimeOffset.UtcNow && ids.IsSubsetOf(cached.Types))
            return cached.Market;
        var service = new MarketOrderService(Core.Services.ESIService.GetDefaultESI());
        var orders = new Dictionary<int, List<Order>>();
        var failed = 0;
        if (location.Type == MarketLocationType.Structure)
        {
            var all = await service.GetStructureOrdersAsync(location.Id, token, enrich: false);
            token.ThrowIfCancellationRequested();
            if (all == null) throw new InvalidOperationException("Structure market unavailable");
            orders = all.Where(o => !o.IsBuyOrder && ids.Contains((int)o.TypeId))
                .GroupBy(o => (int)o.TypeId).ToDictionary(g => g.Key, g => g.ToList());
        }
        else
        {
            // 大清单走一次整星域分页，避免几千次逐类型调用。全球市场物品单独查询。
            var individual = ids.ToList();
            if (ids.Count >= 300)
            {
                var all = await service.GetSellOrdersAsync(location, null, ids, token,
                    (done, total) => progress("Assets.OrderPages", done, total));
                token.ThrowIfCancellationRequested();
                if (all == null) throw new InvalidOperationException("Region market unavailable");
                orders = all.Where(o => o.TypeId != MarketOrderService.PlexTypeId)
                    .GroupBy(o => (int)o.TypeId).ToDictionary(g => g.Key, g => g.ToList());
                individual = ids.Contains(MarketOrderService.PlexTypeId) ? [MarketOrderService.PlexTypeId] : [];
            }
            var completed = 0;
            await Parallel.ForEachAsync(individual, new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Clamp(MarketOrderSettingService.ThreadValue, 1, 8),
                CancellationToken = token,
            }, async (id, ct) =>
            {
                var list = await service.GetSellOrdersAsync(location, id, ids, ct);
                if (list == null) Interlocked.Increment(ref failed);
                else if (list.Count > 0) lock (orders) orders[id] = list;
                progress("Assets.Orders", Interlocked.Increment(ref completed), individual.Count);
            });
        }
        token.ThrowIfCancellationRequested();
        // 有卖单的物品不需要历史行情。沿用商业估价的历史缓存和价格回退逻辑。
        var missing = ids.Except(orders.Keys).ToList();
        if (missing.Count > 0) progress("Assets.History", 0, missing.Count);
        var history = await service.GetHistoryBatchAsync(missing, location.RegionId, token,
            (done, total) => progress("Assets.History", done, total));
        token.ThrowIfCancellationRequested();
        if (failed == ids.Count && history.Count == 0)
            throw new InvalidOperationException("Sell orders unavailable");
        var market = new AssetMarket(orders, history, failed);
        if (failed == 0 && cacheResult)
        {
            var minutes = Math.Max(1, MarketOrderSettingService.OrderDurationValue);
            Volatile.Write(ref _recent, new CacheEntry(key, ids, market, DateTimeOffset.UtcNow.AddMinutes(minutes)));
        }
        return market;
    }
}

internal readonly record struct AssetQuote(double Unit, bool Historical, bool Missing);
