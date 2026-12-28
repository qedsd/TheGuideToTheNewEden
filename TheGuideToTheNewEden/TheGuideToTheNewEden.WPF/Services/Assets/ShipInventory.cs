namespace TheGuideToTheNewEden.WPF.Services.Assets;

internal sealed record ShipCompartment(string Key, AssetLine[] Items)
{
    public bool IsFitting => Key is "HiSlot" or "MedSlot" or "LoSlot" or "RigSlot" or "SubSystemSlot" or "ServiceSlot";
    public string Label => Key switch
    {
        "RigSlot" => LanguageService.Get("Assets.Rigs"),
        "SubSystemSlot" => LanguageService.Get("Assets.Subsystems"),
        _ => AssetCatalog.FlagText(Key)
    };

    public int Order => Key switch
    {
        "RigSlot" => 0, "HiSlot" => 1, "MedSlot" => 2, "LoSlot" => 3, "SubSystemSlot" => 4, "ServiceSlot" => 5,
        "SpecializedFuelBay" => 6, "FleetHangar" => 7, "FighterBay" => 8, "FighterTube" => 9,
        "DroneBay" => 10, "Cargo" => 11, "ShipMaintenanceBay" => 12, _ => 13
    };
}

// 只在打开舰船视图时建立索引。归属按角色和物品实例确定，不能按舰名或舰型合并。
internal sealed record ShipInventory(AssetLine Hull, ShipCompartment[] Compartments)
{
    public static ShipInventory[] Build(List<AssetLine> lines, List<AssetLine> activeShips, CancellationToken token)
    {
        var children = new Dictionary<(long Owner, long Parent), List<AssetLine>>();
        var hulls = new List<AssetLine>();
        foreach (var line in lines)
        {
            token.ThrowIfCancellationRequested();
            if (line.Type.CategoryId == 6) hulls.Add(line);
            if (line.Item.Kind is "station" or "solar_system") continue;
            var key = (line.Owner.Id, line.Item.Parent);
            if (!children.TryGetValue(key, out var list)) children.Add(key, list = []);
            list.Add(line);
        }
        hulls.AddRange(activeShips);

        var ships = new List<ShipInventory>(hulls.Count);
        foreach (var hull in hulls)
        {
            token.ThrowIfCancellationRequested();
            var owner = hull.Owner.Id;
            if (!children.TryGetValue((owner, hull.Item.Id), out var onboard))
            {
                ships.Add(new(hull, []));
                continue;
            }

            var groups = new Dictionary<string, List<AssetLine>>();
            var visited = new HashSet<long> { hull.Item.Id };
            void Collect(AssetLine item, List<AssetLine> target, int depth)
            {
                token.ThrowIfCancellationRequested();
                if (depth > 64 || !visited.Add(item.Item.Id)) return;
                target.Add(item);
                if (children.TryGetValue((owner, item.Item.Id), out var contents))
                    foreach (var child in contents) Collect(child, target, depth + 1);
            }

            // 以直接挂在舰体上的位置分组。箱内物品和维护舱子船的装备都跟随其外层舱室。
            foreach (var item in onboard)
            {
                var key = AssetCatalog.FlagKey(item.Item.Flag) switch
                {
                    "" or "AutoFit" or "Unlocked" or "Locked" => "Other",
                    "FuelBay" => "SpecializedFuelBay",
                    var flag => flag
                };
                if (!groups.TryGetValue(key, out var target)) groups.Add(key, target = []);
                Collect(item, target, 1);
            }
            var compartments = groups.Select(g => new ShipCompartment(g.Key, g.Value.ToArray()))
                .OrderBy(c => c.Order).ThenBy(c => c.Key, StringComparer.Ordinal).ToArray();
            ships.Add(new(hull, compartments));
        }
        return ships.ToArray();
    }

    public static AssetResults Compute(AssetCatalog catalog, AssetFilter filter, AssetPricing? prices, CancellationToken token)
    {
        var selected = new List<ShipInventory>();
        var lines = new List<AssetLine>();
        var seen = new HashSet<(long Owner, long Item)>();
        void Include(AssetLine item)
        {
            if (seen.Add((item.Owner.Id, item.Item.Id))) lines.Add(item);
        }

        foreach (var ship in catalog.GetShips(token))
        {
            token.ThrowIfCancellationRequested();
            // 搜索舰名、舰型或船上的物品均可命中。计价始终覆盖整艘船。
            if (!filter.Matches(ship.Hull) && !ship.Compartments.Any(c => c.Items.Any(filter.Matches))) continue;
            selected.Add(ship);
            Include(ship.Hull);
            foreach (var compartment in ship.Compartments)
                foreach (var item in compartment.Items) Include(item);
        }

        // 同一资产在母船和子船的单船估值中都可见，顶部总计和按量加权报价只统计一次。
        var stats = AssetResults.Compute(lines, new(filter.Owners, "", [], []), true, prices, token);
        var quotes = stats.Rows.ToDictionary(r => r.Type.Id, r => (r.Quantity, r.Quote));
        var rows = new AssetRow[selected.Count];
        for (var i = 0; i < rows.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            rows[i] = selected[i].ToRow(quotes);
        }
        return stats with
        {
            Ships = rows,
            Quantity = selected.Sum(s => s.Hull.Item.Quantity),
            Types = selected.Select(s => s.Hull.Type.Id).Distinct().Count()
        };
    }

    public AssetRow ToRow(Dictionary<int, (long Quantity, AssetQuote? Quote)> quotes)
    {
        var hullPrice = quotes[Hull.Type.Id].Quote;
        double? fitted = hullPrice == null ? null : 0, cargo = fitted;
        if (hullPrice != null)
        {
            foreach (var compartment in Compartments)
            {
                var subtotal = compartment.Items.Sum(l => (quotes[l.Type.Id].Quote?.Unit ?? 0) * l.Item.Quantity);
                if (compartment.IsFitting) fitted += subtotal;
                else cargo += subtotal;
            }
        }
        return new(Hull.Type, 1, hullPrice, Hull, [], 1, 1, new ShipValue(this, quotes, fitted, cargo));
    }
}

internal sealed record ShipValue(ShipInventory Inventory, Dictionary<int, (long Quantity, AssetQuote? Quote)> Quotes,
    double? Fitted, double? Cargo)
{
    // 主表已切走时只重算这艘船，按量加权仍使用打开明细时选中舰队的各类型总量。
    public AssetRow? Refresh(AssetCatalog catalog, AssetPricing? prices, CancellationToken token)
    {
        var ship = catalog.GetShips(token).FirstOrDefault(s => s.Hull.Owner.Id == Inventory.Hull.Owner.Id &&
            s.Hull.Item.Id == Inventory.Hull.Item.Id);
        if (ship == null) return null;
        var quotes = new Dictionary<int, (long, AssetQuote?)>();
        foreach (var line in ship.Compartments.SelectMany(c => c.Items).Prepend(ship.Hull))
        {
            token.ThrowIfCancellationRequested();
            var id = line.Type.Id;
            if (quotes.ContainsKey(id)) continue;
            var quantity = Quotes.TryGetValue(id, out var original) ? original.Quantity : line.Item.Quantity;
            quotes[id] = (quantity, prices?.Market.Price(id, quantity, prices.Settings));
        }
        return ship.ToRow(quotes);
    }

    public AssetRow ItemRow(AssetLine item) =>
        new(item.Type, item.Item.Quantity, Quotes[item.Type.Id].Quote, item, [], 1, 1)
        {
            Compartment = string.Join(" › ", item.Place.Path.SkipWhile(p => p.Id != Inventory.Hull.Item.Id)
                .Skip(1).Select(p => p.Name))
        };
}
