using System.Collections.Concurrent;
using TheGuideToTheNewEden.Core.Enums;
using TheGuideToTheNewEden.Core.Models.Market;
using TheGuideToTheNewEden.WPF.Services.Business;
using TheGuideToTheNewEden.WPF.Services.Settings;
using PriceType = TheGuideToTheNewEden.Core.Models.Market.ScalperSetting.PriceType;

namespace TheGuideToTheNewEden.WPF.Services.Assets;

/// <summary>一个市场的资产报价快照。不同资产页共享有效的物品行情，每次加载只补缺失部分。</summary>
internal sealed class AssetMarket
{
    private readonly record struct MarketKey(GameServerType Server, MarketLocationType Type, long Id,
        int Region, int System, int Version);

    private readonly record struct QuoteKey(PriceType Mode, double Percent, int HistoryDay, bool RemoveExtremum, long Amount);

    private sealed class Entry(MarketOrderService.OrderBook? book, List<Statistic>? history, DateTime? historyTime)
    {
        public MarketOrderService.OrderBook? Book => book;
        public List<Statistic>? History => history;
        public DateTime? HistoryTime => historyTime;
        private readonly Dictionary<QuoteKey, AssetQuote> _quotes = [];

        public AssetQuote Price(long quantity, AppraisalSetting settings)
        {
            var orders = Book?.Orders;
            var historical = orders is not { Count: > 0 };
            var key = new QuoteKey(settings.SellPriceType, settings.SellPercent, settings.HistoryDay,
                settings.RemoveExtremum, !historical && settings.SellPriceType == PriceType.SellAvailable ? quantity : 0);
            lock (_quotes)
            {
                if (_quotes.TryGetValue(key, out var quote)) return quote;
                var unit = AppraisalService.SellUnitPrice(orders, History, settings, quantity, sortedSellOrders: true);
                // 同一物品反复筛选时保留常用数量，限制长期打开页面时的内存占用。
                if (_quotes.Count >= 16) _quotes.Clear();
                return _quotes[key] = new(unit, historical, unit <= 0 && settings.SellPercent > 0);
            }
        }
    }

    // 工业和角色页并发打开时，后到的请求复查先到者的结果，避免重复拉取相同分页。
    private static readonly SemaphoreSlim LoadGate = new(1, 1);
    private static MarketKey? _recentKey;
    private static readonly Dictionary<int, Entry> Recent = [];
    private readonly Dictionary<int, Entry> _entries;
    private readonly MarketKey _key;
    private readonly DateTime? _oldestOrder, _oldestHistory;

    public int Failed { get; }
    public bool Expired => _key.Version != MarketOrderSettingService.CacheVersion ||
        (_oldestOrder is { } order && !MarketOrderService.IsRecent(order, MarketOrderService.OrderDuration)) ||
        (_oldestHistory is { } history && !MarketOrderService.IsRecent(history, MarketOrderService.HistoryDuration));

    private AssetMarket(MarketKey key, Dictionary<int, Entry> entries)
    {
        _key = key;
        _entries = entries;
        foreach (var item in entries.Values)
        {
            if (item.Book is not { } book) Failed++;
            else if (_oldestOrder == null || book.UpdatedUtc < _oldestOrder) _oldestOrder = book.UpdatedUtc;
            if (item.HistoryTime is { } time && (_oldestHistory == null || time < _oldestHistory)) _oldestHistory = time;
        }
    }

    internal static AppraisalSetting ReadSettings()
    {
        var setting = AppraisalSettingService.Load();
        if (setting.SellPriceType is not (PriceType.SellTop or PriceType.SellTop5 or PriceType.SellAvailable))
            setting.SellPriceType = PriceType.SellTop;
        return setting;
    }

    internal bool HasResponse(int typeId) => _entries.TryGetValue(typeId, out var entry) &&
        entry.Book != null && (entry.Book.Orders.Count > 0 || entry.HistoryTime.HasValue);

    public AssetQuote Price(int typeId, long quantity, AppraisalSetting settings) =>
        _entries.TryGetValue(typeId, out var entry) ? entry.Price(quantity, settings) : new(0, true, true);

    public static async Task<AssetMarket> LoadAsync(IEnumerable<int> types, AppraisalSetting settings,
        Action<string, int, int> progress, CancellationToken token, AssetMarket? previous = null)
    {
        var location = settings.Location ?? throw new InvalidOperationException("Missing market");
        await AppraisalService.ResolveRegionAsync(location);
        if (location.RegionId <= 0) throw new InvalidOperationException("Missing market region");
        await LoadGate.WaitAsync(token);
        try
        {
            var key = new MarketKey(GameServerSelectorService.Value, location.Type, location.Id, location.RegionId,
                location.Type == MarketLocationType.SolarSystem ? location.SolarSystemId : 0, MarketOrderSettingService.CacheVersion);
            if (key != _recentKey)
            {
                Recent.Clear();
                _recentKey = key;
            }
            if (previous?._key == key)
                foreach (var pair in previous._entries) Recent.TryAdd(pair.Key, pair.Value);

            var service = MarketOrderService.Current;
            var orderDuration = MarketOrderService.OrderDuration;
            var historyDuration = MarketOrderService.HistoryDuration;
            var ids = types.ToHashSet();
            var entries = new Dictionary<int, Entry>(ids.Count);
            var missing = new HashSet<int>();
            foreach (var id in ids)
            {
                token.ThrowIfCancellationRequested();
                if (!Recent.TryGetValue(id, out var item) || item.Book == null ||
                    !MarketOrderService.IsRecent(item.Book.UpdatedUtc, orderDuration))
                    missing.Add(id);
                else
                    entries[id] = item;
            }

            if (missing.Count > 0)
            {
                var books = await service.GetValuationOrdersAsync(location, missing, sellOnly: true, token,
                    (done, total) => progress("Assets.Orders", done, total));
                token.ThrowIfCancellationRequested();
                if (books.Count == 0 && location.Type == MarketLocationType.Structure)
                    throw new InvalidOperationException("Market orders unavailable");
                foreach (var id in missing)
                {
                    books.TryGetValue(id, out var book);
                    // 行情更新时只排序一次，之后所有筛选数量共用同一份卖单。
                    book?.Orders.Sort((a, b) => a.Price.CompareTo(b.Price));
                    Recent.TryGetValue(id, out var old);
                    entries[id] = book?.Orders.Count > 0
                        ? new(book, null, null) : new(book, old?.History, old?.HistoryTime);
                }
            }

            // 订单与历史有效期独立，读取文件时保留原始更新时间，不能因命中缓存而续期。
            var historyIds = entries.Where(p => p.Value.Book?.Orders.Count is not > 0 &&
                (p.Value.HistoryTime is not { } time || !MarketOrderService.IsRecent(time, historyDuration)))
                .Select(p => p.Key).ToArray();
            if (historyIds.Length > 0)
            {
                var results = new ConcurrentDictionary<int, Entry>();
                int done = 0;
                progress("Assets.History", 0, historyIds.Length);
                var options = new ParallelOptions
                {
                    CancellationToken = token, MaxDegreeOfParallelism = Math.Clamp(MarketOrderSettingService.ThreadValue, 1, 8)
                };
                await Parallel.ForEachAsync(historyIds, options, async (id, ct) =>
                {
                    var data = await service.GetValuationHistoryAsync(id, location.RegionId);
                    results[id] = new(entries[id].Book, data?.History, data?.UpdatedUtc);
                    progress("Assets.History", Interlocked.Increment(ref done), historyIds.Length);
                });
                foreach (var pair in results) entries[pair.Key] = pair.Value;
            }

            token.ThrowIfCancellationRequested();
            var market = new AssetMarket(key, entries);
            if (market.Failed == ids.Count && ids.Count > 0 && entries.Values.All(e => e.History is not { Count: > 0 }))
                throw new InvalidOperationException("Sell orders unavailable");
            foreach (var pair in entries) Recent[pair.Key] = pair.Value;
            return market;
        }
        finally
        {
            LoadGate.Release();
        }
    }
}

internal readonly record struct AssetQuote(double Unit, bool Historical, bool Missing);
