using TheGuideToTheNewEden.Core.Models.Market;
using MarketOrder = TheGuideToTheNewEden.Core.Models.Market.Order;
using Statistic = TheGuideToTheNewEden.Core.Models.Market.Statistic;

namespace TheGuideToTheNewEden.WPF.Services.Business;

/// <summary>
/// 倒货分析计算引擎：由源/目的市场订单与历史统计算出推荐度、回报率、净利润、波动、饱和度、热力值等。
/// </summary>
public static class ScalperCalculator
{
    private delegate double CalPrice(List<MarketOrder>? orders, List<Statistic>? statistics, long quantity, bool enforceMinimum, bool removeExtremum);

    public static bool IsSameMarket(MarketLocation source, MarketLocation destination)
        => source.Type == destination.Type && source.Id == destination.Id;

    /// <summary>
    /// 由源、目的市场订单按物品分组生成待分析项（卖单按价升序、买单按价降序）。
    /// </summary>
    public static List<ScalperItem> BuildItems(List<MarketOrder> sourceOrders, List<MarketOrder> destinationOrders, HashSet<int> typeIds)
        => BuildItems(sourceOrders, destinationOrders, typeIds, null);

    public static bool PreferDestinationOrders(MarketLocation source, MarketLocation destination)
        => source.Type == MarketLocationType.Region && destination.Type != MarketLocationType.Region
            || source.Type == MarketLocationType.SolarSystem && destination.Type == MarketLocationType.Structure;

    internal static bool HasEnoughTime(MarketOrder order, TimeSpan minimum)
        => order.RemainTimeSpan > TimeSpan.Zero && order.RemainTimeSpan >= minimum;

    /// <summary>
    /// 过滤已过期、剩余时间不足 <paramref name="staleOrderDays"/> 天或无余量的挂单，
    /// 再按物品和买卖方向分别过滤价格异常单（低于组内中位数的 1% 或高于 100 倍）。
    /// </summary>
    public static List<MarketOrder> SanitizeOrders(IEnumerable<MarketOrder>? orders, double staleOrderDays)
    {
        if (orders is null)
        {
            return [];
        }

        var staleLimit = staleOrderDays > 0 ? TimeSpan.FromDays(staleOrderDays) : TimeSpan.Zero;
        var groups = orders
            .Where(p => p.VolumeRemain > 0 && HasEnoughTime(p, staleLimit))
            .GroupBy(p => (p.TypeId, p.IsBuyOrder));
        var result = new List<MarketOrder>();
        foreach (var group in groups)
        {
            var prices = group.Select(p => p.Price).OrderBy(p => p).ToList();
            var middle = prices.Count / 2;
            var median = prices.Count % 2 == 1
                ? prices[middle]
                : (prices[middle - 1] + prices[middle]) / 2;

            var minPrice = median * 0.01;
            var maxPrice = median * 100;
            result.AddRange(group.Where(p => p.Price >= minPrice && p.Price <= maxPrice));
        }

        return result;
    }

    public static List<ScalperItem> BuildItems(List<MarketOrder> sourceOrders, List<MarketOrder> destinationOrders,
        HashSet<int> typeIds, double? staleOrderDays, bool preferDestinationOrders = false)
    {
        var stale = staleOrderDays ?? 2;
        // 总市场与下属市场重叠时，重复订单留在范围较小的一侧。
        var preferredOrders = preferDestinationOrders ? destinationOrders : sourceOrders;
        var preferredIds = preferredOrders.Where(p => p.OrderId > 0).Select(p => p.OrderId).ToHashSet();
        sourceOrders = SanitizeOrders(preferDestinationOrders
            ? sourceOrders.Where(p => !preferredIds.Contains(p.OrderId)) : sourceOrders, stale);
        destinationOrders = SanitizeOrders(preferDestinationOrders
            ? destinationOrders : destinationOrders.Where(p => !preferredIds.Contains(p.OrderId)), stale);
        var items = new List<ScalperItem>();
        foreach (var group in sourceOrders.GroupBy(p => p.TypeId))
        {
            var list = group.ToList();
            var invType = list[0].InvType;
            if (invType?.MarketGroupID is null || !typeIds.Contains(invType.TypeID))
            {
                continue;
            }

            items.Add(new ScalperItem
            {
                InvType = invType,
                SourceSellOrders = list.Where(p => !p.IsBuyOrder).OrderBy(p => p.Price).ToList(),
                SourceBuyOrders = list.Where(p => p.IsBuyOrder).OrderByDescending(p => p.Price).ToList(),
            });
        }

        var destinationGroups = destinationOrders.GroupBy(p => p.TypeId).ToDictionary(p => (int)p.Key);
        foreach (var item in items)
        {
            if (destinationGroups.TryGetValue(item.InvType.TypeID, out var group))
            {
                var list = group.ToList();
                item.DestinationSellOrders = list.Where(p => !p.IsBuyOrder).OrderBy(p => p.Price).ToList();
                item.DestinationBuyOrders = list.Where(p => p.IsBuyOrder).OrderByDescending(p => p.Price).ToList();
            }
        }

        return items;
    }

    /// <summary>取下单物品的历史统计挂到分析项上（缺历史的一侧保持为空，随后被过滤掉）。</summary>
    public static void SetHistory(List<ScalperItem> items, Dictionary<int, List<Statistic>> sourceHistory, Dictionary<int, List<Statistic>> destinationHistory)
    {
        foreach (var item in items)
        {
            if (sourceHistory.TryGetValue(item.InvType.TypeID, out var source))
            {
                item.SourceStatistics = source;
            }

            if (destinationHistory.TryGetValue(item.InvType.TypeID, out var destination))
            {
                item.DestinationStatistics = destination;
            }
        }
    }

    /// <summary>
    /// 执行完整分析流程，返回按推荐度降序排列的结果（已剔除目的市场无销量或无历史的物品）。
    /// </summary>
    public static List<ScalperItem> Calculate(List<ScalperItem> source, ScalperSetting setting)
    {
        if (setting.SourceMarketLocation is { } from && setting.DestinationMarketLocation is { } to
            && IsSameMarket(from, to))
        {
            return [];
        }

        foreach (var item in source)
        {
            item.Suggestion = 0;
            item.SourceSales = 0;
            item.DestinationSales = 0;
            item.SellPrice = 0;
            item.BuyPrice = 0;
            item.TargetSales = 0;
            item.ExecutableQuantity = 0;
            item.NetProfit = 0;
            item.TargetNetProfit = 0;
            item.Principal = 0;
            item.IskPerVolume = 0;
            item.ROI = 0;
            item.HistoryPriceFluctuation = 0;
            item.NowPriceFluctuation = 0;
            item.Saturation = 0;
            item.Jumps = 0;
            item.IskPerJump = 0;
            item.HeatValue = 0;
            item.HeatRatio = 0;
            item.PriceTrend = 0;
            item.PriceCushion = 0;
            item.SalesCV = 0;
            item.Confidence = 0;
            item.Score = 0;
            item.ScoreDetail = string.Empty;
            item.BuyAvgPrice = 0;
            item.SellAvgPrice = 0;
            item.FillRatio = 0;
            item.CompetitionShare = 0;
            item.DaysToSell = 0;
            item.NetProfitAfterFees = 0;
            item.TargetNetProfitAfterFees = 0;
            item.ROIAfterFees = 0;
            item.ProfitPerHour = 0;
            item.RiskAdjustedProfit = 0;
            item.ProfitPerVolumeAfterFees = 0;
        }

        var today = DateTime.UtcNow.Date;
        CalSales(source, setting, today);
        var items = source.Where(p => p.DestinationSales > 0).ToList();
        CalTargetSales(items, setting);
        CalSellPrice(items, setting, today);
        CalBuyPrice(items, setting, today);
        CalNetProfit(items);
        CalROI(items);
        CalPrincipal(items);
        CalHistoryPriceFluctuation(items, setting, today);
        CalNowPriceFluctuation(items, setting, today);
        CalSaturation(items, setting);
        CalHeatValue(items, setting, today);
        CalIskPerJump(items, setting);
        CalIskPerVolume(items);
        CalExecutionMetrics(items, setting);
        CalQualityMetrics(items, setting, today);
        CalScore(items.Where(p => p.TargetNetProfitAfterFees > 0).ToList(), setting);
        return items.OrderByDescending(p => p.Score).ToList();
    }

    // ESI 历史记录按日期汇总。整批使用同一个 UTC 日界，缺失的日期不以更早的数据补齐。
    private static List<Statistic> RecentDays(List<Statistic>? history, int days, DateTime today)
    {
        var start = today.AddDays(-Math.Clamp(days, 1, (today - DateTime.MinValue).Days));
        return history?.Where(p => p.Date >= start && p.Date < today).ToList() ?? [];
    }

    /// <summary>市场日销量（源/目的各自按天数、去极值方式与最低/最高/平均口径取）。</summary>
    private static void CalSales(List<ScalperItem> items, ScalperSetting setting, DateTime today)
    {
        foreach (var item in items)
        {
            var history = RecentDays(item.SourceStatistics, setting.SourceSalesDay, today);
            if (history is { Count: > 0 })
            {
                history = history.OrderBy(p => p.Volume).ToList();
                if (history.Count > 3 && setting.SourceRemoveExtremum)
                {
                    history.RemoveAt(0);
                    history.RemoveAt(history.Count - 1);
                }

                item.SourceSales = setting.SourceSalesType switch
                {
                    ScalperSetting.SalesType.HistoryLowest => history[0].Volume,
                    ScalperSetting.SalesType.HistoryHighest => history[^1].Volume,
                    _ => (long)Math.Ceiling(history.Sum(p => p.Volume) / (decimal)history.Count),
                };
            }

            history = RecentDays(item.DestinationStatistics, setting.DestinationSalesDay, today);
            if (history is { Count: > 0 })
            {
                history = history.OrderBy(p => p.Volume).ToList();
                if (history.Count > 3 && setting.DestinationRemoveExtremum)
                {
                    history.RemoveAt(0);
                    history.RemoveAt(history.Count - 1);
                }

                item.DestinationSales = setting.DestinationSalesType switch
                {
                    ScalperSetting.SalesType.HistoryLowest => history[0].Volume,
                    ScalperSetting.SalesType.HistoryHighest => history[^1].Volume,
                    _ => (long)Math.Ceiling(history.Sum(p => p.Volume) / (decimal)history.Count),
                };
            }
        }
    }

    private static void CalSellPrice(List<ScalperItem> items, ScalperSetting setting, DateTime today)
    {
        var (calPrice, isBuyOrders) = ResolvePriceFunc(setting.SellPrice);
        var fallbackAllowed = !setting.IsHistorySellPrice && !isBuyOrders;
        foreach (var item in items)
        {
            try
            {
                item.SellPrice = calPrice(
                    isBuyOrders ? item.DestinationBuyOrders : item.DestinationSellOrders,
                    setting.IsHistorySellPrice ? RecentDays(item.DestinationStatistics, setting.SellHistoryDay, today) : null,
                    item.TargetSales,
                    enforceMinimum: isBuyOrders,
                    removeExtremum: setting.SellPirceRemoveExtremum);
                if (item.SellPrice <= 0)
                {
                    item.SellPrice = fallbackAllowed ? GetDefaultPrice(item.DestinationStatistics, today) : 0;
                }
            }
            catch (Exception ex)
            {
                Core.Log.Error(ex);
                item.SellPrice = fallbackAllowed ? GetDefaultPrice(item.DestinationStatistics, today) : 0;
            }

            item.SellPrice *= setting.SellPriceScale;
        }
    }

    private static void CalBuyPrice(List<ScalperItem> items, ScalperSetting setting, DateTime today)
    {
        var (calPrice, isBuyOrders) = ResolvePriceFunc(setting.BuyPrice);
        var fallbackAllowed = !setting.IsHistoryBuyPrice && isBuyOrders;
        foreach (var item in items)
        {
            try
            {
                item.BuyPrice = calPrice(
                    isBuyOrders ? item.SourceBuyOrders : item.SourceSellOrders,
                    setting.IsHistoryBuyPrice ? RecentDays(item.SourceStatistics, setting.BuyHistoryDay, today) : null,
                    item.TargetSales,
                    enforceMinimum: false,
                    removeExtremum: setting.BuyPirceRemoveExtremum);
                if (item.BuyPrice <= 0)
                {
                    item.BuyPrice = fallbackAllowed ? GetDefaultPrice(item.SourceStatistics, today) : 0;
                }
            }
            catch (Exception ex)
            {
                Core.Log.Error(ex);
                item.BuyPrice = fallbackAllowed ? GetDefaultPrice(item.SourceStatistics, today) : 0;
            }

            item.BuyPrice *= setting.BuyPriceScale;
        }
    }

    private static (CalPrice Fun, bool IsBuyOrders) ResolvePriceFunc(ScalperSetting.PriceType type) => type switch
    {
        ScalperSetting.PriceType.SellTop5 => (CalPriceTop5, false),
        ScalperSetting.PriceType.SellAvailable => (CalPriceAvailable, false),
        ScalperSetting.PriceType.SellTop => (CalPriceTop, false),
        ScalperSetting.PriceType.BuyTop5 => (CalPriceTop5, true),
        ScalperSetting.PriceType.BuyAvailable => (CalPriceAvailable, true),
        ScalperSetting.PriceType.BuyTop => (CalPriceTop, true),
        ScalperSetting.PriceType.HistoryHighest => (CalPriceHistoryHighest, true),
        ScalperSetting.PriceType.HistoryAverage => (CalPriceHistoryAverage, true),
        ScalperSetting.PriceType.HistoryLowest => (CalPriceHistoryLowest, true),
        ScalperSetting.PriceType.HistoryMedian => (CalPriceHistoryMedian, true),
        _ => (CalPriceTop5, true),
    };

    /// <summary>
    /// 阶段 299：前 5% 改为按<b>成交量</b>加权——累计挂单量达到总量 5% 为止的 VWAP，
    /// 避免 1 件小单/1 ISK 墙按"订单条数"稀释均价。
    /// </summary>
    private static double CalPriceTop5(List<MarketOrder>? orders, List<Statistic>? statistics, long quantity, bool enforceMinimum, bool removeExtremum)
    {
        if (orders is not { Count: > 0 })
        {
            return -1;
        }

        var totalVolume = orders.Sum(p => (double)p.VolumeRemain);
        var targetVolume = totalVolume * 0.05;
        double value = 0;
        double filled = 0;
        foreach (var order in orders)
        {
            var volume = Math.Min(order.VolumeRemain, targetVolume - filled);
            value += volume * order.Price;
            filled += volume;
            if (filled >= targetVolume)
            {
                break;
            }
        }

        return filled > 0 ? value / filled : -1;
    }

    /// <summary>按目标销量逐档吃单得到的均价。</summary>
    private static double CalPriceAvailable(List<MarketOrder>? orders, List<Statistic>? statistics, long quantity, bool enforceMinimum, bool removeExtremum)
    {
        if (orders is not { Count: > 0 })
        {
            return -1;
        }

        var (filled, value) = WalkBook(orders, quantity, enforceMinimum);
        return filled > 0 ? value / filled : -1;
    }

    /// <summary>最低/最高价（订单已排序，取首条）。</summary>
    private static double CalPriceTop(List<MarketOrder>? orders, List<Statistic>? statistics, long quantity, bool enforceMinimum, bool removeExtremum)
        => orders is { Count: > 0 } ? orders[0].Price : -1;

    private static double CalPriceHistoryHighest(List<MarketOrder>? orders, List<Statistic>? history, long quantity, bool enforceMinimum, bool removeExtremum)
    {
        if (history is not { Count: > 0 })
        {
            return 0;
        }

        return removeExtremum && history.Count > 1
            ? (history.Sum(p => p.Highest) - history.Max(p => p.Highest)) / (history.Count - 1)
            : history.Sum(p => p.Highest) / history.Count;
    }

    private static double CalPriceHistoryAverage(List<MarketOrder>? orders, List<Statistic>? history, long quantity, bool enforceMinimum, bool removeExtremum)
    {
        if (history is not { Count: > 0 })
        {
            return 0;
        }

        return removeExtremum && history.Count > 1
            ? (history.Sum(p => p.Average) - history.Max(p => p.Average)) / (history.Count - 1)
            : history.Sum(p => p.Average) / history.Count;
    }

    private static double CalPriceHistoryLowest(List<MarketOrder>? orders, List<Statistic>? history, long quantity, bool enforceMinimum, bool removeExtremum)
    {
        if (history is not { Count: > 0 })
        {
            return 0;
        }

        return removeExtremum && history.Count > 1
            ? (history.Sum(p => p.Lowest) - history.Min(p => p.Lowest)) / (history.Count - 1)
            : history.Sum(p => p.Lowest) / history.Count;
    }

    /// <summary>历史中位数：把区间内每日的 Lowest 与 Highest 合并排序后取中位。</summary>
    private static double CalPriceHistoryMedian(List<MarketOrder>? orders, List<Statistic>? history, long quantity, bool enforceMinimum, bool removeExtremum)
    {
        if (history is not { Count: > 0 })
        {
            return 0;
        }

        var values = history.Select(p => p.Lowest).ToList();
        values.AddRange(history.Select(p => p.Highest));
        values = values.OrderBy(p => p).ToList();
        return (values[values.Count / 2 - 1] + values[values.Count / 2]) / 2;
    }

    /// <summary>挂单侧缺少报价时使用最近一个已结束交易日的均价。显式选择历史价时只取指定窗口。</summary>
    private static double GetDefaultPrice(List<Statistic>? statistics, DateTime today)
        => statistics?.Where(p => p.Date < today).MaxBy(p => p.Date)?.Average ?? 0;

    /// <summary>目标销量 = 目的市场日销量 × 拟卖出百分比。</summary>
    private static void CalTargetSales(List<ScalperItem> items, ScalperSetting setting)
    {
        foreach (var item in items)
        {
            item.TargetSales = (long)Math.Ceiling(item.DestinationSales * (decimal)setting.SalesPercent / 100m);
        }
    }

    private static void CalNetProfit(List<ScalperItem> items)
    {
        foreach (var item in items)
        {
            item.NetProfit = item.BuyPrice > 0 && item.SellPrice > 0 ? item.SellPrice - item.BuyPrice : 0;
            item.TargetNetProfit = item.NetProfit * item.TargetSales;
        }
    }

    private static void CalROI(List<ScalperItem> items)
    {
        foreach (var item in items)
        {
            item.ROI = item.BuyPrice == 0 ? 0 : item.NetProfit / item.BuyPrice * 100;
        }
    }

    private static void CalPrincipal(List<ScalperItem> items)
    {
        foreach (var item in items)
        {
            item.Principal = item.BuyPrice * item.TargetSales;
        }
    }

    /// <summary>历史价格波动 = 标准差 / 平均值。</summary>
    private static void CalHistoryPriceFluctuation(List<ScalperItem> items, ScalperSetting setting, DateTime today)
    {
        foreach (var item in items)
        {
            var history = RecentDays(item.DestinationStatistics, setting.HistoryPriceFluctuationDay, today);
            if (history is not { Count: > 0 })
            {
                continue;
            }

            var avg = history.Average(p => p.Average);
            var sum = history.Sum(p => Math.Pow(p.Average - avg, 2));
            var std = Math.Sqrt(sum / history.Count);
            item.HistoryPriceFluctuation = avg == 0 ? 0 : std / avg;
        }
    }

    /// <summary>当前价格波动 = |卖出价 - 历史均价| / 历史均价。</summary>
    private static void CalNowPriceFluctuation(List<ScalperItem> items, ScalperSetting setting, DateTime today)
    {
        foreach (var item in items)
        {
            var history = RecentDays(item.DestinationStatistics, setting.NowPriceFluctuationDay, today);
            if (history is not { Count: > 0 })
            {
                continue;
            }

            var avg = history.Average(p => p.Average);
            item.NowPriceFluctuation = avg == 0 ? 0 : Math.Abs(item.SellPrice - avg) / avg;
        }
    }

    private static long VolumeInBand(List<MarketOrder>? orders, double price, double percent)
    {
        var delta = price * Math.Clamp(percent, 0, 100) / 100;
        return orders?.Where(p => p.Price >= price - delta && p.Price <= price + delta)
            .Sum(p => (long)p.VolumeRemain) ?? 0;
    }

    /// <summary>订单饱和度 = 有效价格范围内的挂单量 / 日销量。</summary>
    private static void CalSaturation(List<ScalperItem> items, ScalperSetting setting)
    {
        foreach (var item in items)
        {
            if (item.DestinationSales > 0 && item.DestinationSellOrders is { Count: > 0 })
            {
                var validVolume = VolumeInBand(item.DestinationSellOrders, item.SellPrice, setting.SaturationFluctuation);
                item.Saturation = (double)validVolume / item.DestinationSales;
            }
        }
    }

    /// <summary>
    /// 加热度（阶段 298）：按阈值模式判定“热天”，强度加权后归一到 0~100%。
    /// 绝对模式：销量 ≥ HeatValueThreshold；相对模式：销量 ≥ 物品日均销量 × HeatRelativeFactor。
    /// 每个热天强度 = min(销量/阈值, 3)，冷天 0；有数据天数不足窗口一半时按比例打折（数据置信度）。
    /// </summary>
    private static void CalHeatValue(List<ScalperItem> items, ScalperSetting setting, DateTime today)
    {
        foreach (var item in items)
        {
            var history = RecentDays(item.DestinationStatistics, setting.HeatValueDay, today);
            if (history is not { Count: > 0 })
            {
                continue;
            }

            double averageVolume = 0;
            if (setting.HeatThresholdMode == ScalperSetting.HeatThresholdKind.RelativeToAverage)
            {
                averageVolume = history.Average(p => (double)p.Volume);
            }

            var threshold = setting.HeatThresholdMode == ScalperSetting.HeatThresholdKind.RelativeToAverage
                ? averageVolume * Math.Max(setting.HeatRelativeFactor, 0.01)
                : (double)Math.Max(setting.HeatValueThreshold, 1);

            // 窗口期望天数：ESI 数据可能不满窗口，这里以“设置的天数”为分母，同时用数据天数做置信度。
            var expectedDays = Math.Max(setting.HeatValueDay, 1);
            var weighted = 0.0;
            foreach (var day in history)
            {
                if (threshold > 0 && day.Volume >= threshold)
                {
                    weighted += Math.Min(day.Volume / threshold, 3);
                }
            }

            var confidence = Math.Clamp(history.Count / (double)expectedDays, 0.25, 1);
            item.HeatRatio = Math.Clamp(weighted / expectedDays * confidence, 0, 1);
            item.HeatValue = (int)Math.Round(item.HeatRatio * 100);
        }
    }

    /// <summary>源市场与目的市场的最短星门跳数，及其上平摊的目标净利润。</summary>
    private static void CalIskPerJump(List<ScalperItem> items, ScalperSetting setting)
    {
        var source = setting.SourceMarketLocation;
        var destination = setting.DestinationMarketLocation;
        if (source is null || destination is null
            || source.Type == MarketLocationType.Region || destination.Type == MarketLocationType.Region
            || source.SolarSystemId <= 0 || destination.SolarSystemId <= 0
            || source.SolarSystemId == destination.SolarSystemId)
        {
            return;
        }

        var path = Core.EVEHelpers.ShortestPathHelper.CalStargatePath(source.SolarSystemId, destination.SolarSystemId, null, null);
        if (path is { Count: > 1 })
        {
            var jump = path.Count - 1;
            foreach (var item in items)
            {
                item.Jumps = jump;
                item.IskPerJump = item.TargetNetProfit / jump;
            }
        }
        else
        {
            Core.Log.Warn($"Can not found path between {source.Name} and {destination.Name}");
        }
    }

    private static void CalIskPerVolume(List<ScalperItem> items)
    {
        foreach (var item in items)
        {
            var volume = item.TargetVolume;
            item.IskPerVolume = volume == 0 ? 0 : item.TargetNetProfit / volume;
        }
    }
    // 历史估价按挂单计划处理。只有主动吃单的一侧免经纪费。
    private static (double Buy, double Sell) GetFeeFactors(ScalperSetting setting)
    {
        var (_, buyIsBuyOrders) = ResolvePriceFunc(setting.BuyPrice);
        var (_, sellIsBuyOrders) = ResolvePriceFunc(setting.SellPrice);
        var tax = Math.Clamp(setting.SalesTaxRate, 0, 100) / 100;
        var broker = Math.Clamp(setting.BrokerFeeRate, 0, 100) / 100;
        return (1 + (buyIsBuyOrders ? broker : 0),
            Math.Max(0, 1 - tax - (sellIsBuyOrders && !setting.IsHistorySellPrice ? 0 : broker)));
    }

    private static void CalExecutionMetrics(List<ScalperItem> items, ScalperSetting setting)
    {
        var (_, buyIsBuyOrders) = ResolvePriceFunc(setting.BuyPrice);
        var (_, sellIsBuyOrders) = ResolvePriceFunc(setting.SellPrice);
        var buyImmediately = !setting.IsHistoryBuyPrice && !buyIsBuyOrders;
        var sellImmediately = !setting.IsHistorySellPrice && sellIsBuyOrders;
        var fees = GetFeeFactors(setting);
        var maxSellDays = Math.Clamp(setting.MaxSellDays, 1, 3650);

        foreach (var item in items)
        {
            var target = item.TargetSales;
            if (target <= 0 || (!buyImmediately && item.BuyPrice <= 0)
                || (!sellImmediately && item.SellPrice <= 0))
            {
                continue;
            }

            var competing = VolumeInBand(item.DestinationSellOrders, item.SellPrice, setting.CompetitionBandPercent);
            item.CompetitionShare = target / (target + (double)competing);
            var dailyShare = item.DestinationSales * item.CompetitionShare;
            var quantity = sellImmediately
                ? target
                : (long)Math.Floor(Math.Min(target, dailyShare * maxSellDays));
            item.DaysToSell = sellImmediately ? 0 : 3650;

            // 一侧不足时，以共同数量重新走两边的订单簿。
            while (quantity > 0)
            {
                var buy = buyImmediately
                    ? WalkBook(item.SourceSellOrders, quantity)
                    : (quantity, item.BuyPrice * quantity);
                var sell = sellImmediately
                    ? WalkBook(item.DestinationBuyOrders, quantity)
                    : (quantity, item.SellPrice * quantity);
                var filled = Math.Min(buy.Item1, sell.Item1);
                if (filled < quantity)
                {
                    quantity = filled;
                    continue;
                }

                item.BuyAvgPrice = buy.Item2 / quantity * (buyImmediately ? setting.BuyPriceScale : 1);
                item.SellAvgPrice = sell.Item2 / quantity * (sellImmediately ? setting.SellPriceScale : 1);
                break;
            }

            if (quantity == 0)
            {
                continue;
            }

            item.ExecutableQuantity = quantity;
            item.FillRatio = (double)quantity / target;
            var buyUnit = item.BuyAvgPrice * fees.Buy;
            var sellUnit = item.SellAvgPrice * fees.Sell;
            item.NetProfitAfterFees = sellUnit - buyUnit;
            item.TargetNetProfitAfterFees = item.NetProfitAfterFees * quantity;
            item.ROIAfterFees = buyUnit > 0 ? item.NetProfitAfterFees / buyUnit * 100 : 0;
            item.DaysToSell = sellImmediately ? 0 : quantity / dailyShare;
            item.ProfitPerHour = item.TargetNetProfitAfterFees / Math.Max(item.DaysToSell * 24, 1);
            item.RiskAdjustedProfit = item.TargetNetProfitAfterFees
                - Math.Abs(item.HistoryPriceFluctuation) * buyUnit * quantity * Math.Clamp(setting.RiskAversion, 0, 100);
            var executedVolume = item.InvType.PackagedVolume * quantity;
            item.ProfitPerVolumeAfterFees = executedVolume > 0 ? item.TargetNetProfitAfterFees / executedVolume : 0;
        }
    }

    [Flags]
    internal enum Rejection
    {
        None = 0,
        MissingSourceSell = 1,
        MissingDestinationBuy = 2,
        NoProfit = 4,
    }

    /// <summary>主动成交必须有对手单，且最有利报价扣费后仍有利润。</summary>
    public static List<ScalperItem>? Prescreen(List<ScalperItem> items, ScalperSetting setting)
        => Prescreen(items, setting, out _);

    internal static List<ScalperItem>? Prescreen(List<ScalperItem> items, ScalperSetting setting, out Rejection rejected)
    {
        rejected = Rejection.None;
        if (setting.IsHistoryBuyPrice || setting.IsHistorySellPrice)
        {
            return null;
        }

        var (_, buyIsBuyOrders) = ResolvePriceFunc(setting.BuyPrice);
        var (_, sellIsBuyOrders) = ResolvePriceFunc(setting.SellPrice);
        var fees = GetFeeFactors(setting);
        var kept = new List<ScalperItem>();
        foreach (var item in items)
        {
            var buyOrders = buyIsBuyOrders ? item.SourceBuyOrders : item.SourceSellOrders;
            var sellOrders = sellIsBuyOrders ? item.DestinationBuyOrders : item.DestinationSellOrders;
            if (buyOrders is not { Count: > 0 } || sellOrders is not { Count: > 0 })
            {
                // 挂单估价允许用历史兜底，主动吃单则必须有对手单。
                var missing = Rejection.None;
                if (!buyIsBuyOrders && buyOrders is not { Count: > 0 }) missing |= Rejection.MissingSourceSell;
                if (sellIsBuyOrders && sellOrders is not { Count: > 0 }) missing |= Rejection.MissingDestinationBuy;
                if (missing == Rejection.None) kept.Add(item);
                rejected |= missing;
                continue;
            }

            var buy = setting.BuyPrice == ScalperSetting.PriceType.BuyTop
                ? buyOrders[0].Price : buyOrders.Min(p => p.Price);
            var sell = setting.SellPrice == ScalperSetting.PriceType.SellTop
                ? sellOrders[0].Price : sellOrders.Max(p => p.Price);
            if (sell * setting.SellPriceScale * fees.Sell > buy * setting.BuyPriceScale * fees.Buy)
            {
                kept.Add(item);
            }
            else
            {
                rejected |= Rejection.NoProfit;
            }
        }

        return kept;
    }

    /// <summary>按已排序的订单簿逐档成交，主动吃单时遵守买单最小成交量。</summary>
    private static (long Filled, double Value) WalkBook(List<MarketOrder>? orders, long quantity, bool enforceMinimum = true)
    {
        if (orders is null || quantity <= 0)
        {
            return (0, 0);
        }

        long filled = 0;
        double value = 0;
        foreach (var order in orders)
        {
            var remain = (long)order.VolumeRemain;
            var take = Math.Min(remain, quantity - filled);
            if (take <= 0 || (enforceMinimum && order.IsBuyOrder && take < Math.Min(remain, order.MinVolume)))
            {
                continue;
            }

            filled += take;
            value += take * order.Price;
            if (filled == quantity)
            {
                break;
            }
        }

        return (filled, value);
    }

    /// <summary>
    /// 阶段 299：数据质量与风险质量指标——趋势（目的市场历史均价线性回归）、
    /// 当前卖价相对历史均价的安全垫、目的市场日销量变异系数、数据置信度。
    /// </summary>
    private static void CalQualityMetrics(List<ScalperItem> items, ScalperSetting setting, DateTime today)
    {
        var window = setting.HistoryPriceFluctuationDay;
        var salesWindow = Math.Max(setting.DestinationSalesDay, 1);
        foreach (var item in items)
        {
            var history = RecentDays(item.DestinationStatistics, window, today)
                .OrderBy(p => p.Date)
                .ToList();
            if (history is { Count: > 0 })
            {
                // 线性回归斜率：x=距首条记录的天数，y=均价 → 每日变化 / 均值
                var n = history.Count;
                var firstDay = history[0].Date.Date;
                var meanX = history.Average(p => (p.Date.Date - firstDay).TotalDays);
                var meanY = history.Average(p => (double)p.Average);
                double sxy = 0, sxx = 0;
                for (var i = 0; i < n; i++)
                {
                    var dx = (history[i].Date.Date - firstDay).TotalDays - meanX;
                    sxy += dx * (history[i].Average - meanY);
                    sxx += dx * dx;
                }

                item.PriceTrend = meanY > 0 && sxx > 0 ? sxy / sxx / meanY * 100 : 0;

                // 当前卖价相对该窗口均价的带方向偏离（正 = 高于历史均价）
                item.PriceCushion = meanY > 0 && item.SellAvgPrice > 0
                    ? (item.SellAvgPrice - meanY) / meanY * 100
                    : 0;
            }

            var salesHistory = RecentDays(item.DestinationStatistics, salesWindow, today);
            if (salesHistory is { Count: > 0 })
            {
                var mean = salesHistory.Average(p => (double)p.Volume);
                var variance = salesHistory.Average(p => Math.Pow(p.Volume - mean, 2));
                item.SalesCV = mean > 0 ? Math.Sqrt(variance) / mean : 0;
            }

            var confidenceDays = salesHistory.Select(p => p.Date.Date).Distinct().Count();
            item.Confidence = Math.Clamp(confidenceDays / (double)salesWindow, 0, 1);
        }
    }

    /// <summary>
    /// 同批盈利候选的推荐度（0~100），按加权指标计算。
    /// 每个有权重的指标做稳健归一（中位数/MAD 的 z 分，截断 ±3），按方向加权平均；
    /// <c>ScoreDetail</c> 给出正/负贡献最大的几项，供悬浮提示。
    /// </summary>
    private static void CalScore(List<ScalperItem> items, ScalperSetting setting)
    {
        if (items.Count == 0)
        {
            return;
        }

        var metrics = new (Func<ScalperItem, double> Value, double Weight, int Sign, string LabelKey)[]
        {
            (p => p.ROI,                             setting.SuggestionROI,                             1, "BusinessPage_ROIPercent"),
            (p => p.TargetNetProfit,                 setting.SuggestionNetProfit,                       1, "BusinessPage_TargetSalesNetProfit"),
            (p => p.Principal,                       setting.SuggestionPrincipal,                      -1, "BusinessPage_Principal"),
            (p => p.DestinationSales,                setting.SuggestionSales,                           1, "BusinessPage_DaySales"),
            (p => p.HistoryPriceFluctuation,         setting.SuggestionHistoryPriceFluctuation,        -1, "BusinessPage_DestinationHistoryPriceFluctuation"),
            (p => p.NowPriceFluctuation,             setting.SuggestionNowPriceFluctuation,            -1, "BusinessPage_DestinationNowPriceFluctuationDay"),
            (p => p.Saturation,                      setting.SuggestionSaturation,                     -1, "BusinessPage_SellOrderSaturation"),
            (p => p.HeatRatio,                       setting.SuggestionHeatValue,                       1, "BusinessPage_HeatValue"),
            (p => p.IskPerVolume,                    setting.SuggestionIskPerVolume,                    1, "BusinessPage_IskPerVolume"),
            (p => p.TargetNetProfitAfterFees,        setting.SuggestionNetProfitAfterFees,              1, "BusinessPage_TargetNetProfitAfterFees"),
            (p => p.ROIAfterFees,                    setting.SuggestionROIAfterFees,                    1, "BusinessPage_ROIAfterFees"),
            (p => p.FillRatio * 100,                 setting.SuggestionFillRatio,                       1, "BusinessPage_FillRatio"),
            (p => p.CompetitionShare * 100,          setting.SuggestionCompetitionShare,                1, "BusinessPage_CompetitionShare"),
            (p => p.DaysToSell,                      setting.SuggestionDaysToSell,                     -1, "BusinessPage_DaysToSell"),
            (p => p.ProfitPerHour,                   setting.SuggestionProfitPerHour,                   1, "BusinessPage_ProfitPerHour"),
            (p => p.RiskAdjustedProfit,              setting.SuggestionRiskAdjustedProfit,              1, "BusinessPage_RiskAdjustedProfit"),
            (p => p.ProfitPerVolumeAfterFees,        setting.SuggestionProfitPerVolumeAfterFees,        1, "BusinessPage_ProfitPerVolumeAfterFees"),
            (p => p.PriceTrend,                      setting.SuggestionPriceTrend,                      1, "BusinessPage_PriceTrend"),
            (p => Math.Max(0, p.PriceCushion),       setting.SuggestionPriceCushion,                    1, "BusinessPage_PriceCushion"),
            (p => p.SalesCV * 100,                   setting.SuggestionSalesStability,                 -1, "BusinessPage_SalesStability"),
            (p => p.Confidence * 100,                setting.SuggestionConfidence,                      1, "BusinessPage_Confidence"),
        };

        var active = metrics.Where(p => p.Weight > 0).ToArray();
        if (active.Length == 0)
        {
            return;
        }

        var totalWeight = active.Sum(p => p.Weight);
        var contributions = new double[items.Count, active.Length];
        var details = new string[items.Count];

        for (var m = 0; m < active.Length; m++)
        {
            var values = items.Select(active[m].Value).ToArray();
            var sorted = values.OrderBy(p => p).ToArray();
            var median = sorted.Length % 2 == 1
                ? sorted[sorted.Length / 2]
                : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;
            var abs = sorted.Select(p => Math.Abs(p - median)).OrderBy(p => p).ToArray();
            var mad = abs.Length % 2 == 1 ? abs[abs.Length / 2] : (abs[abs.Length / 2 - 1] + abs[abs.Length / 2]) / 2;
            var scale = mad * 1.4826;
            if (scale <= 0)
            {
                var range = sorted[^1] - sorted[0];
                scale = range > 0 ? range / 4 : 1;
            }

            for (var i = 0; i < items.Count; i++)
            {
                var z = (values[i] - median) / scale;
                contributions[i, m] = Math.Clamp((z * active[m].Sign) / 3, -1, 1);
            }
        }

        for (var i = 0; i < items.Count; i++)
        {
            double score = 0, best = 0, worst = 0;
            string? worstKey = null;
            string? bestKey = null;
            for (var m = 0; m < active.Length; m++)
            {
                var c = contributions[i, m] * active[m].Weight;
                score += c;
                if (c > best)
                {
                    best = c;
                    bestKey = active[m].LabelKey;
                }

                if (c < worst)
                {
                    worst = c;
                    worstKey = active[m].LabelKey;
                }
            }

            items[i].Score = Math.Clamp(score / totalWeight * 50 + 50, 0, 100);
            items[i].Suggestion = items[i].Score;
            var positive = bestKey is null ? null : $"{LanguageService.Get(bestKey)} {best / totalWeight * 50:+0.#}";
            var negative = worstKey is null ? null : $"{LanguageService.Get(worstKey)} {worst / totalWeight * 50:-0.#}";
            details[i] = string.Join(" / ", new[] { positive, negative }.OfType<string>());
        }

        for (var i = 0; i < items.Count; i++)
        {
            items[i].ScoreDetail = details[i];
        }
    }
}
