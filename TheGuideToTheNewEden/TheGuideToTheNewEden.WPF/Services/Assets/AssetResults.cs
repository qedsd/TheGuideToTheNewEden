using TheGuideToTheNewEden.WPF.Helpers;
using TheGuideToTheNewEden.WPF.Services.Business;
using Entry = TheGuideToTheNewEden.Core.Services.DB.AssetTypeService.Entry;

namespace TheGuideToTheNewEden.WPF.Services.Assets;

internal sealed record AssetFilter(HashSet<long>? Owners, string Search, HashSet<string> Categories, HashSet<PlaceKey> Places)
{
    public bool Matches(AssetLine row) =>
        (Owners == null || Owners.Contains(row.Owner.Id)) &&
        (Categories.Count == 0 || Categories.Contains(row.Type.Category)) &&
        (Places.Count == 0 || Places.Contains(new(Id: row.Place.Id)) || Places.Contains(new(Region: row.Place.Region))) &&
        (Search.Length == 0 || row.Type.Name.Contains(Search, StringComparison.OrdinalIgnoreCase) ||
            row.Type.English?.Contains(Search, StringComparison.OrdinalIgnoreCase) == true ||
            row.Alias?.Contains(Search, StringComparison.OrdinalIgnoreCase) == true ||
            int.TryParse(Search, out var id) && row.Item.TypeId == id);
}

internal sealed record AssetPricing(AssetMarket Market, AppraisalSetting Settings);

internal enum AssetView { Summary, Ships, Detail, Records, Contents, Analysis }

// 明细和汇总共享同一个类型报价，按当前筛选下该类型的总量计算按量加权价。
internal sealed class AssetRow(Entry type, long quantity, AssetQuote? quote, AssetLine? line,
    AssetOwner[] owners, int count, int sites, ShipValue? ship = null, long copy = 1, bool allBlueprintCopies = false)
{
    public Entry Type => type;
    public string Icon => GameImageHelper.BuildCategorizedTypeImageUrl(type.Id, type.CategoryId, IsBlueprintCopy);
    public bool IsBlueprintCopy => line?.Item.BlueprintCopy ?? allBlueprintCopies;
    public long Quantity => quantity;
    public AssetLine? Line => line;
    public string? Alias => line?.Alias;
    public int AliasTypeId => Alias == null || Copies > 1 ? 0 : type.Id;
    public string? Subtitle => ship == null ? Alias :
        Copies > 1 ? LanguageService.Format("Assets.Packaged", copy, Copies) : Alias ?? $"ID {line!.Item.Id}";
    public double? Unit => quote?.Unit;
    public AssetQuote? Quote => quote;
    public ShipValue? Ship => ship;
    public string? Compartment { get; init; }
    public long Copies => ship == null ? 1 : line!.Item.Quantity;
    public long Copy => copy;
    public AssetRow ForCopy(long number) => number == copy ? this :
        new(type, quantity, quote, line, owners, count, sites, ship, number, allBlueprintCopies);
    public double? Value => ship == null ? Unit * Quantity : Unit + ship.Fitted + ship.Cargo;
    public AssetOwner[] Owners => owners;
    public AssetOwner[] Portraits => owners.Length <= 3 ? owners : owners[..3];
    public string ExtraOwners => owners.Length > 3 ? $"+{owners.Length - 3}" : "";
    public string OwnerList => string.Join(", ", owners.Select(o => o.Name));
    public int Count => count;
    public int Sites => sites;
    public string? CompactPlace => line == null ? null :
        line.Place.Unknown || line.Place.Region == line.Place.Site ? line.Place.Site :
        line.Place.Site.StartsWith(line.Place.System, StringComparison.OrdinalIgnoreCase)
            ? $"{line.Place.Region} › {line.Place.Site}" : $"{line.Place.Region} › {line.Place.System} › {line.Place.Site}";
}

internal sealed record AssetResults(AssetRow[] Rows, long Quantity, int Types, double? Value, int Unknown,
    int Historical, int Missing, AssetFilter Filter, List<AssetLine> Lines)
{
    public AssetRow[]? Ships { get; init; }

    public static AssetResults Compute(List<AssetLine> lines, AssetFilter filter, bool grouped,
        AssetPricing? prices, CancellationToken token)
    {
        var buckets = new Dictionary<int, List<AssetLine>>();
        long total = 0;
        int unresolved = 0, matched = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            if ((i & 2047) == 0) token.ThrowIfCancellationRequested();
            var line = lines[i];
            if (!filter.Matches(line)) continue;
            if (!buckets.TryGetValue(line.Item.TypeId, out var bucket))
                buckets.Add(line.Item.TypeId, bucket = []);
            bucket.Add(line);
            total += line.Item.Quantity;
            matched++;
            if (line.Place.Unknown) unresolved++;
        }
        var rows = new AssetRow[grouped ? buckets.Count : matched];
        int historical = 0, missing = 0;
        int index = 0;
        double? value = prices == null && matched > 0 ? null : 0;
        foreach (var (typeId, members) in buckets)
        {
            token.ThrowIfCancellationRequested();
            var quantity = members.Sum(m => m.Item.Quantity);
            var quote = prices?.Market.Price(typeId, quantity, prices.Settings);
            if (quote is { } q)
            {
                if (q.Missing) missing++;
                else if (q.Historical) historical++;
                value += quantity * q.Unit;
            }
            if (grouped)
            {
                rows[index++] = Summary(members, quantity, quote);
            }
            else
            {
                foreach (var member in members)
                    rows[index++] = Detail(member, quote);
            }
        }
        return new(rows, total, buckets.Count, value, unresolved, historical, missing, filter, lines);
    }

    private static AssetRow Summary(List<AssetLine> members, long quantity, AssetQuote? quote) =>
        new(members[0].Type, quantity, quote, null, members.Select(m => m.Owner).DistinctBy(o => o.Id).ToArray(),
            members.Count, members.Select(m => m.Place.Id).Distinct().Count(),
            allBlueprintCopies: members[0].Type.CategoryId == GameImageHelper.BlueprintCategoryId &&
                members.All(m => m.Item.BlueprintCopy == true));

    private static AssetRow Detail(AssetLine line, AssetQuote? quote) =>
        new(line.Type, line.Item.Quantity, quote, line, [], 1, 1);

    // 统计弹窗沿用本次筛选的单价，只为需要展示的记录创建行。
    public AssetRow[] UnknownRows(CancellationToken token)
    {
        if (Unknown == 0) return [];
        if (Rows[0].Line != null) return Rows.Where(r => r.Line!.Place.Unknown).ToArray();
        var quotes = Rows.ToDictionary(r => r.Type.Id, r => r.Quote);
        var result = new List<AssetRow>(Unknown);
        foreach (var line in Lines)
        {
            token.ThrowIfCancellationRequested();
            if (line.Place.Unknown && Filter.Matches(line))
                result.Add(Detail(line, quotes[line.Type.Id]));
        }
        return result.ToArray();
    }

    public AssetRow[] PricingRows(bool historical, CancellationToken token)
    {
        var matches = Rows.Where(r => historical
            ? r.Quote is { Historical: true, Missing: false } : r.Quote is { Missing: true });
        if (Rows.Length == 0 || Rows[0].Line == null) return matches.ToArray();
        return matches.GroupBy(r => r.Type.Id).Select(group =>
        {
            token.ThrowIfCancellationRequested();
            return Summary(group.Select(r => r.Line!).ToList(), group.Sum(r => r.Quantity), group.First().Quote);
        }).ToArray();
    }

    public static AssetRow[] Sort(AssetRow[] rows, string column, bool descending)
    {
        IEnumerable<AssetRow> SortBy<T>(Func<AssetRow, T> key) =>
            descending ? rows.OrderByDescending(key) : rows.OrderBy(key);
        return (column switch
        {
            "Type" => SortBy(r => r.Type.Name),
            "Value" => SortBy(r => r.Value),
            "Unit" => SortBy(r => r.Unit),
            "Fitted" => SortBy(r => r.Ship?.Fitted),
            "Cargo" => SortBy(r => r.Ship?.Cargo),
            "Compartment" => SortBy(r => r.Compartment),
            "Owners" => SortBy(r => r.Owners.Length),
            "Owner" => SortBy(r => r.Line?.Owner.Name),
            "System" => SortBy(r => r.Line?.Place.System),
            "Site" => SortBy(r => r.Line?.Place.Site),
            "Count" => SortBy(r => r.Count),
            "Sites" => SortBy(r => r.Sites),
            _ => SortBy(r => r.Quantity)
        }).ToArray();
    }
}
