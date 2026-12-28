using TheGuideToTheNewEden.Core.DBModels;
using TheGuideToTheNewEden.Core.Enums;
using TheGuideToTheNewEden.Core.Models.Market;
using TheGuideToTheNewEden.WPF.Services.Assistant.Tools;
using TheGuideToTheNewEden.WPF.Services.Business;
using TheGuideToTheNewEden.WPF.ViewModels.Business;
using Price = TheGuideToTheNewEden.Core.Models.Market.ScalperSetting.PriceType;

// Offline regression checks: no ESI client, game account, SDE or user settings required.
var checks = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException(name);
    checks++;
}
void Equal(double actual, double expected, string name)
    => Check(Math.Abs(actual - expected) < 1e-8, $"{name}: {actual} != {expected}");

var today = DateTime.UtcNow.Date;
InvType Type(int id) => new() { TypeID = id, TypeName = $"Type{id}", MarketGroupID = 1, PackagedVolume = 2 };
Order OrderAt(int qty, double price, bool bid = false, int min = 1, int id = 1, int days = 10)
    => new() { InvType = Type(id), TypeId = id, IsBuyOrder = bid, VolumeRemain = qty,
        Price = price, MinVolume = min, RemainTimeSpan = TimeSpan.FromDays(days) };
Statistic Day(int age, int volume = 100, double price = 150)
    => new() { Date = today.AddDays(-age), Volume = volume, Average = price, Highest = price, Lowest = price };
ScalperSetting Settings() => new()
{
    SourceMarketLocation = new MarketLocation { Id = 10, RegionId = 10, Type = MarketLocationType.Region },
    DestinationMarketLocation = new MarketLocation { Id = 20, RegionId = 20, Type = MarketLocationType.Region },
    BuyPrice = Price.SellTop, SellPrice = Price.BuyTop, SalesPercent = 20, SalesTaxRate = 0, BrokerFeeRate = 0,
};
ScalperItem Item(int supply = 100, int volume = 100, double sell = 150) => new()
{
    InvType = Type(1), SourceSellOrders = [OrderAt(supply, 100)], DestinationBuyOrders = [OrderAt(100, sell, true)],
    SourceStatistics = [Day(1)], DestinationStatistics = [Day(1, volume)]
};

var s = Settings();
for (var n = 1; n <= 200; ++n)
{
    var row = Item(volume: n);
    ScalperCalculator.Calculate([row], s);
    Equal(row.TargetSales, (n + 4) / 5, $"20% target, n={n}");
}

var item = Item();
s.BuyPrice = Price.SellAvailable;
s.SellPrice = Price.BuyAvailable;
item.SourceSellOrders = [OrderAt(20, 100), OrderAt(80, 200)];
item.DestinationBuyOrders = [OrderAt(30, 500, true, 25), OrderAt(20, 150, true), OrderAt(80, 50, true)];
ScalperCalculator.Calculate([item], s);
Equal(item.BuyPrice, 100, "buy at target depth");
Equal(item.SellPrice, 150, "sell at target depth with minimum volume");
Equal(item.Principal, 2000, "principal");
Equal(item.TargetNetProfit, 1000, "reference profit");
Equal(item.TargetNetProfitAfterFees, 1000, "executed profit");

s = Settings();
s.DestinationSalesDay = s.SourceSalesDay = s.SellHistoryDay = s.BuyHistoryDay = 1;
s.HistoryPriceFluctuationDay = s.NowPriceFluctuationDay = s.HeatValueDay = 1;
s.SellPirceRemoveExtremum = s.BuyPirceRemoveExtremum = false;
s.HeatThresholdMode = ScalperSetting.HeatThresholdKind.Absolute;
s.HeatValueThreshold = 200;
item = Item();
item.DestinationStatistics = [Day(2, 300, 450), Day(1, 100, 1.01), Day(0, 1, 999)];
item.SourceStatistics = [Day(1, 75, 1.4), Day(2, 50, 35)];
foreach (var price in new[] { Price.HistoryAverage, Price.HistoryHighest, Price.HistoryLowest, Price.HistoryMedian })
{
    s.SellPrice = s.BuyPrice = price;
    Check(ScalperCalculator.Calculate([item], s).Count == 1, "yesterday included");
    Equal(item.SellPrice, 1.01, $"fractional sell {price}");
    Equal(item.BuyPrice, 1.4, $"fractional buy {price}");
    Equal(item.TargetNetProfitAfterFees, -7.8, "no artificial profit");
}
Equal(item.DestinationSales, 100, "destination window");
Equal(item.SourceSales, 75, "source window");
Equal(item.HeatRatio, 0, "heat window");
Equal(item.HistoryPriceFluctuation, 0, "volatility window");
Equal(item.NowPriceFluctuation, 0, "current price window");
item.SourceStatistics = [Day(2)];
ScalperCalculator.Calculate([item], s);
Equal(item.BuyPrice, 0, "no fallback outside explicit history window");
s = Settings();
item.DestinationStatistics = [Day(1), Day(8), Day(9), Day(10), Day(11), Day(12), Day(13)];
ScalperCalculator.Calculate([item], s);
Equal(item.Confidence, 1d / 7, "only recent dates contribute to confidence");

s.CompetitionBandPercent = s.SaturationFluctuation = 5;
s.SellPrice = Price.HistoryAverage;
item.DestinationSellOrders = [OrderAt(500, 80), OrderAt(5, 142.5), OrderAt(15, 157.5), OrderAt(500, 158)];
ScalperCalculator.Calculate([item], s);
Equal(item.CompetitionShare, 0.5, "both edges included");
Equal(item.Saturation, 0.2, "symmetric saturation");
s.MaxSellDays = 1;
item.DestinationSellOrders = [OrderAt(180, 150)];
ScalperCalculator.Calculate([item], s);
Equal(item.ExecutableQuantity, 10, "max sell days");

s = Settings();
foreach (var prop in typeof(ScalperSetting).GetProperties().Where(p => p.Name.StartsWith("Suggestion")))
    prop.SetValue(s, 0d);
s.SuggestionNetProfitAfterFees = 100;
var small = Item(1, sell: 200);
var large = Item();
var ranked = ScalperCalculator.Calculate([small, large], s);
Check(ranked.First() == large && large.Score > small.Score, "total after-fee profit beats unit profit");
item = Item();
item.DestinationBuyOrders = [OrderAt(30, 200, true, 25), OrderAt(50, 90, true)];
ScalperCalculator.Calculate([item], s);
Equal(item.TargetNetProfitAfterFees, -200, "unfillable high bid");
Check(ScalperAnalyseTool.SelectProfitable([item, small, large], 0, 0).SequenceEqual(new[] { large, small }), "AI drops losses");
Check(ScalperAnalyseTool.SelectProfitable([small, large], 500, 50).Single() == large, "AI total and ROI thresholds");
s.SalesTaxRate = 10;
ScalperCalculator.Calculate([large], s);
Check(ScalperAnalyseTool.SelectProfitable([large], 0, 40).Count == 0, "AI ROI after tax");
s = Settings();
item = Item(3);
item.SourceSellOrders = [OrderAt(1, 100), OrderAt(2, 130)];
ScalperCalculator.Calculate([item], s);
var partial = ScalperPageViewModel.ToShoppingItems([item, new()]).Single();
var target = ScalperPageViewModel.ToShoppingItems([item], false).Single();
Equal(partial.BuyPrice, 120, "weighted cart price");
Equal(partial.Quantity, 3, "executable cart quantity");
Equal(target.BuyPrice, 100, "target reference price");
Equal(target.Quantity, 20, "target quantity");
Equal(partial.IskPerJump, 0, "zero jumps");
Equal(partial.IskPerVolume, 15, "per volume");
partial.Jumps = 5;
Equal(partial.IskPerJump, 18, "per jump");
var cart = new ScalperShoppingCartViewModel();
cart.Items.Add(partial);
cart.Items.Add(target);
cart.Recalculate();
Equal(cart.IskPerVolume, 1090d / 46, "weighted cart total");
cart.Items.Clear();
partial.BuyPrice = 0;
Equal(partial.NetProfit, 0, "price cleared");

var scope = new ScalperAnalysis.Scope(GameServerType.Tranquility, true,
    MarketLocationType.Region, 10, 10, MarketLocationType.Region, 20, 20, today);
var session = new ScalperAnalysis(scope, [1, 2, 3, 4],
    [OrderAt(100, 100), OrderAt(100, 100, id: 2), OrderAt(100, 100, id: 3, days: 1), OrderAt(100, 100, id: 4)],
    [OrderAt(100, 150, true), OrderAt(100, 150, true, id: 2), OrderAt(100, 110, true, id: 3), OrderAt(100, 160, true, id: 4)]);
Check(!session.Covers(scope with { ToId = 21 }, [1]), "market change invalidates snapshot");
Check(!session.Covers(scope with { SkipStructures = false }, [1]), "structure switch invalidates snapshot");
Check(!session.Covers(scope, [5]) && session.Covers(scope, [1]), "target scope");
var fetched = new List<(int, int)>();
Task<Dictionary<int, List<Statistic>>> Fetch(IEnumerable<int> ids, int region, CancellationToken token, Action<int, int> report)
{
    var result = new Dictionary<int, List<Statistic>>();
    foreach (var id in ids)
    {
        fetched.Add((region, id));
        if (id == 4 && region == 10) continue;
        result[id] = [Day(id == 2 ? 5 : 1)];
    }
    return Task.FromResult(result);
}
async Task<int[]> Analyze(params int[] ids)
    => (await session.CalculateAsync(s, ids.ToHashSet(), Fetch, null, default)).Items
        .Select(p => p.InvType.TypeID).Order().ToArray();
s.DestinationSalesDay = 3;
Check((await Analyze(1, 2, 3, 4)).SequenceEqual(new[] { 1 }), "narrow window, stale and missing source history");
s.DestinationSalesDay = 7;
Check((await Analyze(1, 2)).SequenceEqual(new[] { 1, 2 }), "recover filtered item after widening window");
Check(fetched.Count == 6, "reuse known history");
s.StaleOrderDays = 0;
s.SalesTaxRate = 20;
Check((await Analyze(3)).Length == 0 && fetched.Count == 6, "tax prescreen before history");
s.SalesTaxRate = 0;
Check((await Analyze(3)).Single() == 3 && fetched.Count == 8, "fetch newly eligible history");
BusinessService.Current.AddToFilter([Type(1)]);
Check((await Analyze(1, 2)).Single() == 2, "exclusion");
BusinessService.Current.RemoveFromFilter([Type(1)]);
Check((await Analyze(1)).Single() == 1, "remove exclusion after empty result");
// Diagnose empty results without changing the pricing, filtering or history fallback rules.
async Task Diagnose(string? expected, List<Order> source, List<Order> destination, int[]? selection = null, int rows = 0)
{
    var snapshot = new ScalperAnalysis(scope, [1, 2, 3, 4], source, destination);
    var result = await snapshot.CalculateAsync(s, (selection ?? [1]).ToHashSet(), Fetch, null, default);
    var key = expected == null ? null : "BusinessPage_Scalper" + expected;
    Check(result.NoticeKey == key && result.Items.Count == rows,
        $"Expected {key} ({rows} rows), got {result.NoticeKey} ({result.Items.Count} rows)");
}

s = Settings();
var ask = OrderAt(100, 100);
var bid = OrderAt(100, 150, true);
var beforeScreen = fetched.Count;
await Diagnose("NoSourceMatch", [ask], [bid], [2]);
await Diagnose("NoDestinationMatch", [ask], [OrderAt(100, 150, true, id: 2)]);
BusinessService.Current.AddToFilter([Type(1)]);
await Diagnose("Excluded", [ask], [bid]);
BusinessService.Current.RemoveFromFilter([Type(1)]);
await Diagnose("NoVolume", [OrderAt(0, 100)], [bid]);
await Diagnose("ExpiredOrders", [OrderAt(100, 100, days: 1)], [bid]);
await Diagnose("ExpiredOrders", [ask], [OrderAt(100, 150, true, days: 1)]);
var shared = OrderAt(100, 150, true);
shared.OrderId = 42;
await Diagnose("OrdersFiltered", [ask, shared], [shared]);
await Diagnose("NoSourceSell", [bid], [bid]);
await Diagnose("NoDestinationBuy", [ask], [ask]);
await Diagnose("MissingOrders", [bid], [ask]);
await Diagnose("NoProfit", [ask], [OrderAt(100, 100, true)]);
s.SalesTaxRate = 10;
await Diagnose("NoProfit", [ask], [OrderAt(100, 105, true)]);
await Diagnose("MixedRejections", [ask, OrderAt(100, 100, id: 2)], [OrderAt(100, 90, true)], [1, 2]);
Check(fetched.Count == beforeScreen, "empty prescreen should skip history");
s = Settings();
await Diagnose("MissingHistory", [OrderAt(100, 100, id: 4)], [OrderAt(100, 150, true, id: 4)], [4]);
s.DestinationSalesDay = 3;
await Diagnose("NoSales", [OrderAt(100, 100, id: 2)], [OrderAt(100, 150, true, id: 2)], [2]);
await Diagnose("NoFill", [ask], [OrderAt(100, 150, true, 50)], rows: 1);
await Diagnose("NoProfit", [ask], [OrderAt(1, 150, true), OrderAt(99, 80, true)], rows: 1);
await Diagnose(null, [ask], [bid], rows: 1);
s.SellPrice = Price.SellTop;
await Diagnose(null, [ask], [], rows: 1);
s = Settings();

var localScope = scope with { FromType = MarketLocationType.SolarSystem, FromId = 30,
    ToType = MarketLocationType.Structure, ToId = 40, ToRegion = 10 };
s.SourceMarketLocation = new() { Type = localScope.FromType, Id = localScope.FromId, RegionId = 10 };
s.DestinationMarketLocation = new() { Type = localScope.ToType, Id = localScope.ToId, RegionId = 10 };
var local = new ScalperAnalysis(localScope, [1], [OrderAt(100, 100)], [OrderAt(100, 150, true)]);
fetched.Clear();
var localItem = (await local.CalculateAsync(s, [1], Fetch, null, default)).Items.Single();
Check(fetched.Single() == (10, 1), "same region reuses history");
Equal(localItem.SourceSales, 100, "system keeps regional sales");
Equal(localItem.DestinationSales, 100, "structure keeps regional sales");
Equal(localItem.TargetSales, 20, "no regional volume correction");
using var cancelled = new CancellationTokenSource();
cancelled.Cancel();
try
{
    await local.CalculateAsync(s, [1], Fetch, null, cancelled.Token);
    throw new InvalidOperationException("Pre-cancelled analysis completed");
}
catch (OperationCanceledException ex)
{
    Check(ex.CancellationToken == cancelled.Token, "cancellation propagated");
}
Console.WriteLine($"ScalperProbe: {checks} checks passed.");
