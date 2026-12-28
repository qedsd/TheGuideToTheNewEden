using System.Collections.Concurrent;
using System.IO;
using TheGuideToTheNewEden.Core.Models.Market;
using TheGuideToTheNewEden.WPF.Services.Settings;
using MarketOrder = TheGuideToTheNewEden.Core.Models.Market.Order;

namespace TheGuideToTheNewEden.WPF.Services.Business;

public sealed partial class MarketOrderService
{
    internal sealed record OrderBook(List<MarketOrder> Orders, DateTime UpdatedUtc);

    private string TypeFile(long regionId, long typeId) =>
        Path.Combine(ServerFolder(MarketOrderSettingService.RegionOrderFolder), regionId.ToString(), $"{typeId}.json");

    private async Task<OrderBook?> FetchTypeOrdersAsync(long regionId, long typeId, CancellationToken token)
    {
        var list = await FetchOrderPagesAsync(page => ListRegionOrdersPageAsync(regionId, typeId, page), token);
        if (list == null || token.IsCancellationRequested) return null;

        // 成功的空列表也代表已查询。只保存全部分页完成的原始买卖单，不能用星系过滤结果覆盖星域。
        var updated = DateTime.UtcNow;
        await WriteJsonFileAsync(TypeFile(regionId, typeId), list);
        return new(list, updated);
    }

    /// <summary>商业估价与资产读同一份原始订单。返回字典中缺少的类型表示请求失败，空列表表示没有订单。</summary>
    internal async Task<Dictionary<int, OrderBook>> GetValuationOrdersAsync(MarketLocation market,
        IReadOnlyCollection<int> types, bool sellOnly, CancellationToken token, Action<int, int>? progress = null)
    {
        var result = new Dictionary<int, OrderBook>();
        if (types.Count == 0) return result;
        var done = 0;
        bool Matches(MarketOrder o) => (!sellOnly || !o.IsBuyOrder) &&
            (market.Type != MarketLocationType.SolarSystem || o.SystemId == market.SolarSystemId);

        void Split(OrderBook snapshot, HashSet<int> ids)
        {
            foreach (var id in ids) result[id] = new([], snapshot.UpdatedUtc);
            foreach (var order in snapshot.Orders)
            {
                token.ThrowIfCancellationRequested();
                if (ids.Contains((int)order.TypeId) && Matches(order))
                    result[(int)order.TypeId].Orders.Add(order);
            }
            done += ids.Count;
            progress?.Invoke(done, types.Count);
        }

        if (market.Type == MarketLocationType.Structure)
        {
            var building = await GetStructureBookAsync(market.Id, token, enrich: false);
            if (building != null) Split(building, types.ToHashSet());
            return result;
        }

        var ttl = OrderDuration;
        var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Clamp(MaxThread, 1, 8) };
        foreach (var group in types.GroupBy(id => NormalizeRegion(id, market.RegionId)))
        {
            token.ThrowIfCancellationRequested();
            var region = group.Key;
            var missing = group.ToHashSet();
            var regionTime = File.GetLastWriteTimeUtc(RegionFile(region));
            var hasRegion = IsRecent(regionTime, ttl);
            var hits = new ConcurrentDictionary<int, OrderBook>();

            // 较新的单物品订单优先。星域快照已覆盖所有类型，不在快照中的物品没有订单。
            async Task ReadTypesAsync(bool newerOnly)
            {
                await Parallel.ForEachAsync(missing, options, async (id, ct) =>
                {
                    var path = TypeFile(region, id);
                    var updated = File.GetLastWriteTimeUtc(path);
                    if ((newerOnly && updated <= regionTime) || !IsRecent(updated, ttl)) return;
                    var orders = await ReadJsonFileAsync<List<MarketOrder>>(path);
                    if (orders == null || orders.Any(o => o.TypeId != id)) return;
                    hits[id] = new(orders.Where(Matches).ToList(), updated);
                });
                foreach (var (id, book) in hits) result[id] = book;
                missing.ExceptWith(hits.Keys);
                done += hits.Count;
                if (hits.Count > 0) progress?.Invoke(done, types.Count);
                hits.Clear();
            }

            await ReadTypesAsync(hasRegion);
            if (missing.Count == 0) continue;
            if (hasRegion)
            {
                var cached = await ReadRegionCacheAsync(region, regionTime);
                if (cached != null)
                {
                    Split(cached, missing);
                    continue;
                }
                // 完整文件损坏或读取期间过期时仍可使用有效的单物品文件。
                await ReadTypesAsync(false);
            }

            // 即使清单很大也只补缺失类型。估价不主动下载其他物品的订单。
            await Parallel.ForEachAsync(missing, options, async (id, ct) =>
            {
                var book = await FetchTypeOrdersAsync(region, id, ct);
                if (book != null) hits[id] = new(book.Orders.Where(Matches).ToList(), book.UpdatedUtc);
                progress?.Invoke(Interlocked.Increment(ref done), types.Count);
            });
            foreach (var (id, book) in hits) result[id] = book;
        }
        token.ThrowIfCancellationRequested();
        return result;
    }

    internal async Task<(List<Statistic> History, DateTime UpdatedUtc)?> GetValuationHistoryAsync(int id, int regionId)
    {
        var result = await GetHistoryInternalAsync(id, regionId, forceRefresh: false, logErrors: false);
        if (result == null) return null;
        return (result.Value.History.Select(h => new Statistic(h, id)).ToList(), result.Value.UpdatedUtc);
    }
}
