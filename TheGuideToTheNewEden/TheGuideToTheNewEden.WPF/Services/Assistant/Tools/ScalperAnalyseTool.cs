using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TheGuideToTheNewEden.Core.Models.Market;
using TheGuideToTheNewEden.WPF.Services.Business;

namespace TheGuideToTheNewEden.WPF.Services.Assistant.Tools;

/// <summary>
/// 倒货分析（重型：全量取数 + 计算，需用户确认后执行）：返回按推荐度排序的 top-N 结果，供 AI 给出买入建议。
/// 与倒货页共用订单预筛、历史匹配和成交模拟。
/// </summary>
public sealed class ScalperAnalyseTool : ITool
{
    public string Name => "scalper_analyse";

    public string DisplayNameKey => "AssistantTool_scalper_analyse";

    public string Description =>
        "运行倒货分析（只读），按推荐度列出买入候选：税后整单利润、税后回报率、可成交数量、星域日销量、热力。" +
        "取数分钟级、大量 ESI 调用，需用户确认后执行；" +
        "返回的利润率、净利润、销量一律以工具数据为准，禁止自行计算。" +
        "适合「这价还能不能倒」。";

    public JsonObject? Parameters => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["top"] = new JsonObject { ["type"] = "integer", ["description"] = "返回条数（默认 15，上限 30）" },
            ["minProfitIsk"] = new JsonObject { ["type"] = "number", ["description"] = "最低税后整单利润（ISK，仅返回可成交且盈利的候选）" },
            ["minRoi"] = new JsonObject { ["type"] = "number", ["description"] = "最低税后回报率（百分数，可选）" },
        },
    };

    public bool RequiresConfirmation => true;

    public bool IsAction => false;

    public async Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement args, CancellationToken ct)
    {
        var top = Math.Clamp(ToolArgs.ReadInt(args, "top", 15), 1, 30);
        var minProfit = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("minProfitIsk", out var profitNode)
            ? profitNode.GetDouble()
            : 0;
        var minRoi = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("minRoi", out var roiNode)
            ? roiNode.GetDouble()
            : 0;

        var setting = ScalperSettingService.Load();
        var source = setting.SourceMarketLocation;
        var destination = setting.DestinationMarketLocation;
        var marketTypes = (setting.MarketTypes ?? []).Where(t => t > 0).Distinct().ToHashSet();
        if (source is null || destination is null || marketTypes.Count == 0)
        {
            return new ToolResult("倒货设置不完整：请先在「商业 → 倒货」页配置源/目的市场与目标物品。");
        }

        if (ScalperCalculator.IsSameMarket(source, destination))
        {
            return new ToolResult("倒货的源市场和目的市场必须不同。");
        }

        var scope = ScalperAnalysis.Scope.Current(setting);
        ScalperAnalysis analysis;
        try
        {
            analysis = await ScalperAnalysis.LoadAsync(scope, marketTypes, ctx.Progress, ct);
        }
        catch (InvalidOperationException ex)
        {
            return new ToolResult(ex.Message);
        }

        var result = await analysis.CalculateAsync(setting, marketTypes,
            MarketOrderService.Current.GetHistoryBatchAsync, ctx.Progress, ct);
        ct.ThrowIfCancellationRequested();
        if (scope != ScalperAnalysis.Scope.Current(setting))
        {
            return new ToolResult("市场数据范围已变化，请重新分析。");
        }

        if (result.NoticeKey is { } noticeKey)
        {
            return new ToolResult(LanguageService.Get(noticeKey));
        }

        var filtered = SelectProfitable(result.Items, minProfit, minRoi);
        if (filtered.Count == 0)
        {
            return new ToolResult($"没有符合条件的可成交盈利候选（税后整单利润 ≥ {ToolArgs.FormatIsk(minProfit)}、税后回报率 ≥ {minRoi}%）。");
        }

        var builder = new StringBuilder();
        builder.AppendLine($"倒货分析（{source.Name} → {destination.Name}）· 命中 {result.Items.Count} / 过滤后 {filtered.Count}，前 {top} 条");
        builder.AppendLine("日销量覆盖整个星域，星系或建筑的实际销量可能更低。");
        foreach (var item in filtered.Take(top))
        {
            builder.AppendLine(
                $"{item.InvType.TypeName} | 买入均价 {ToolArgs.FormatIsk(item.BuyAvgPrice)} | 卖出均价 {ToolArgs.FormatIsk(item.SellAvgPrice)} | " +
                $"可成交量 {item.ExecutableQuantity:N0} / 目标 {item.TargetSales:N0} | 税后整单利润 {ToolArgs.FormatIsk(item.TargetNetProfitAfterFees)} | 税后回报率 {item.ROIAfterFees:F1}% | " +
                $"源星域日销量 {item.SourceSales:N0} | 目的星域日销量 {item.DestinationSales:N0} | 热力 {item.HeatRatio:P0} | 推荐度 {item.Suggestion:F1}");
        }

        return new ToolResult(builder.ToString().TrimEnd(), ParamSummary: $"{source.Name} → {destination.Name} · {filtered.Count} 条");
    }

    internal static List<ScalperItem> SelectProfitable(IEnumerable<ScalperItem> items, double minProfit, double minRoi)
        => items.Where(p => p.ExecutableQuantity > 0 && p.TargetNetProfitAfterFees > 0
                && p.TargetNetProfitAfterFees >= minProfit && p.ROIAfterFees >= minRoi)
            .OrderByDescending(p => p.Score).ToList();
}
