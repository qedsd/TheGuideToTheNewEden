using TheGuideToTheNewEden.Core;
using TheGuideToTheNewEden.Core.Services.DB;
using TheGuideToTheNewEden.WPF.Helpers;
using Entry = TheGuideToTheNewEden.Core.Services.DB.AssetTypeService.Entry;

namespace TheGuideToTheNewEden.WPF.Services.Assets;

internal sealed record AssetOwner(long Id, string Name)
{
    public string? Image => GameImageHelper.BuildCharacterPortraitUrl(Id);
}

internal sealed record PathPart(string Label, string Name, long Id = 0)
{
    public string Identifier => Id > 0 ? $"ID {Id}" : "";
}

internal sealed record AssetPlace(long Id, string Region, string System, string Site, string Trail,
    bool Unknown, List<PathPart> Path)
{
    public string FullPath => string.Join("  ›  ", Path.Select(p => p.Id == 0 ? p.Name : $"{p.Name} ({p.Id})"));
}

internal sealed record AssetLine(AssetItem Item, Entry Type, string? Alias, AssetOwner Owner, AssetPlace Place);

// 位置补齐可能改变站点名称，用站点 ID 或星域匹配选项。
internal readonly record struct PlaceKey(string? Region = null, long? Id = null);
internal sealed record PlaceOption(string Label, PlaceKey Key);

// 同一角色相同父物品和舱位的记录共用一份路径。只在新快照或补齐名称后建索引。
internal sealed record AssetCatalog(List<AssetLine> Lines, PlaceOption[] Places, string[] Categories)
{
    private List<AssetLine> ActiveShips { get; init; } = [];
    private ShipInventory[]? _ships;

    public ShipInventory[] GetShips(CancellationToken token)
    {
        if (_ships != null) return _ships;
        var ships = ShipInventory.Build(Lines, ActiveShips, token);
        return Interlocked.CompareExchange(ref _ships, ships, null) ?? ships;
    }

    private sealed record Site(int SystemId, string? Name, string Label);
    private static string Text(string key) => LanguageService.Get("Assets." + key);

    public static Dictionary<int, Entry> ReadTypes(CharacterAssets[] sources)
    {
        var ids = sources.SelectMany(s => s.Snapshot!.Items).Select(a => a.TypeId).ToHashSet();
        Dictionary<int, Entry> types;
        try { types = AssetTypeService.Query(ids); }
        catch (Exception ex) { Log.Error(ex); types = []; }
        foreach (var id in ids)
            if (!types.ContainsKey(id)) types[id] = new Entry { Id = id, Name = $"Type ID {id}" };
        return types;
    }

    public static async Task<AssetCatalog> CreateAsync(CharacterAssets[] sources, Dictionary<int, Entry> types,
        CancellationToken token)
    {
        var roots = new HashSet<long>();
        var stations = new HashSet<long>();
        foreach (var source in sources)
        {
            var items = source.Snapshot!.Items;
            var ids = items.Select(a => a.Id).ToHashSet();
            foreach (var item in items)
            {
                if (ids.Contains(item.Parent)) continue;
                roots.Add(item.Parent);
                if (item.Kind == "station") stations.Add(item.Parent);
            }
            if (source.Details.ShipLocation > 0) roots.Add(source.Details.ShipLocation);
        }
        var sites = new Dictionary<long, Site>();
        var systems = new Dictionary<int, (string Name, int Region)>();
        var regions = new Dictionary<int, string>();
        try
        {
            foreach (var id in roots)
            {
                if (id is >= 60_000_000 and < 70_000_000) stations.Add(id);
                else if (id is >= 30_000_000 and < 40_000_000)
                    sites[id] = new((int)id, null, Text("System"));
                else if (id >= 1_000_000_000_000 && StructureService.GetStructure(id) is { } structure)
                    sites[id] = new(structure.SolarSystemId, structure.Name, Text("Structure"));
            }
            if (DBService.MainDbReady)
            {
                foreach (var batch in stations.Chunk(800))
                {
                    token.ThrowIfCancellationRequested();
                    foreach (var station in await StaStationService.QueryAsync(batch.ToList()))
                        sites[station.StationID] = new(station.SolarSystemID, station.StationName, Text("Station"));
                }
                foreach (var batch in sites.Values.Select(v => v.SystemId).Distinct().Chunk(800))
                    foreach (var system in MapSolarSystemService.Query(batch.ToList()))
                        systems[system.SolarSystemID] = (system.SolarSystemName, system.RegionID);
                foreach (var batch in systems.Values.Select(v => v.Region).Distinct().Chunk(800))
                    foreach (var region in MapRegionService.Query(batch.ToList()))
                        regions[region.RegionID] = region.RegionName;
            }
        }
        catch (Exception ex) when (!token.IsCancellationRequested) { Log.Error(ex); }

        var activeTypes = sources.Select(s => s.Details.ShipType).Where(id => id > 0 && !types.ContainsKey(id)).ToHashSet();
        if (activeTypes.Count > 0)
        {
            try
            {
                foreach (var (id, entry) in AssetTypeService.Query(activeTypes)) types.TryAdd(id, entry);
            }
            catch (Exception ex) { Log.Error(ex); }
            foreach (var id in activeTypes) types.TryAdd(id, new Entry { Id = id, Name = $"Type ID {id}", CategoryId = 6 });
        }
        var activeShips = new List<AssetLine>();
        var lines = new List<AssetLine>(sources.Sum(s => s.Snapshot!.Items.Length));
        var unknown = Text("Unknown");
        var safety = Text("Safety");
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            var owner = new AssetOwner(source.Context.CharacterId, source.Context.Name);
            var byId = source.Snapshot!.Items.ToDictionary(a => a.Id);
            var paths = new Dictionary<(long, string), AssetPlace>();
            var info = source.Details;

            AssetPlace Locate(AssetItem item)
            {
                var path = new List<PathPart>();
                var seen = new HashSet<long>();
                long root;
                bool safe;
                while (true)
                {
                    root = item.Parent;
                    safe = item.Flag == "AssetSafety" || root == 2004;
                    if (safe) break;
                    if (item.Flag is not ("" or "AutoFit" or "Unlocked" or "Locked"))
                        path.Add(new(Text("Slot"), FlagText(item.Flag)));
                    if (root == info.ShipId && root != 0 && item.Id != root && !byId.ContainsKey(root))
                    {
                        var name = types.TryGetValue(info.ShipType, out var active)
                            ? Named(active, info.ShipName) : $"Type ID {info.ShipType}";
                        path.Add(new(Text("CurrentShip"), name, root));
                        if (info.ShipLocation != 0) root = info.ShipLocation;
                        break;
                    }
                    if (!seen.Add(root) || seen.Count > 64 || !byId.TryGetValue(root, out var parent)) break;
                    var type = types[parent.TypeId];
                    path.Add(new(Text(type.CategoryId == 6 ? "Ship" : "Container"),
                        Named(type, info.Names.GetValueOrDefault(root)), root));
                    item = parent;
                }
                path.Reverse();
                var outer = new List<PathPart>();
                var region = safe ? safety : unknown;
                var system = region;
                var nameOfSite = safe ? safety : $"{Text("PlaceId")} {root}";
                var unresolved = !safe;
                if (!safe && sites.TryGetValue(root, out var site))
                {
                    if (systems.TryGetValue(site.SystemId, out var map))
                    {
                        system = map.Name;
                        region = regions.GetValueOrDefault(map.Region, unknown);
                        outer.Add(new(Text("Region"), region, map.Region));
                        outer.Add(new(Text("System"), system, site.SystemId));
                        unresolved = false;
                    }
                    nameOfSite = site.Name ?? system;
                    if (site.Name != null) outer.Add(new(site.Label, site.Name, root));
                }
                if (outer.Count == 0) outer.Add(new(Text("Location"), nameOfSite, root));
                outer.AddRange(path);
                return new(root, region, system, nameOfSite, string.Join(" › ", path.Select(p => p.Name)), unresolved, outer);
            }

            foreach (var item in source.Snapshot.Items)
            {
                if ((lines.Count & 2047) == 0) token.ThrowIfCancellationRequested();
                var key = (item.Parent, item.Flag);
                if (!paths.TryGetValue(key, out var place)) paths[key] = place = Locate(item);
                var type = types[item.TypeId];
                lines.Add(new(item, type, CustomName(type, info.Names.GetValueOrDefault(item.Id)), owner, place));
            }
            // 有些在太空中的舰船只返回子物品。仅在当前舰船接口确认父 ID 时补入舰船视图。
            if (info.ShipId > 0 && info.ShipType > 0 && !byId.ContainsKey(info.ShipId) &&
                source.Snapshot.Items.Any(i => i.Parent == info.ShipId))
            {
                var hull = new AssetItem(info.ShipId, info.ShipType, 1,
                    info.ShipLocation > 0 ? info.ShipLocation : info.ShipId, "item", "", true, null);
                var type = types[info.ShipType];
                activeShips.Add(new(hull, type, CustomName(type, info.ShipName), owner, Locate(hull)));
            }
        }
        var places = new List<PlaceOption>();
        foreach (var group in lines.Select(l => l.Place).DistinctBy(p => p.Id)
                     .GroupBy(p => p.Region).OrderBy(g => g.Key))
        {
            places.Add(new(group.Key, new(Region: group.Key)));
            foreach (var place in group.OrderBy(p => p.System).ThenBy(p => p.Site))
            {
                var label = place.Unknown || place.Site.StartsWith(place.System, StringComparison.OrdinalIgnoreCase)
                    ? place.Site : $"{place.System} · {place.Site}";
                places.Add(new(label, new(Id: place.Id)));
            }
        }
        return new(lines, places.ToArray(),
            types.Values.Select(t => t.Category).Where(c => !string.IsNullOrEmpty(c)).Distinct().Order().ToArray())
            { ActiveShips = activeShips };
    }

    private static string? CustomName(Entry type, string? name) =>
        string.IsNullOrWhiteSpace(name) || name == type.Name || name == type.English ? null : name;

    private static string Named(Entry type, string? alias) =>
        CustomName(type, alias) is { } custom ? $"{type.Name} · {custom}" : type.Name;

    internal static string FlagKey(string flag) => flag.TrimEnd('0','1','2','3','4','5','6','7','8','9');

    internal static string FlagText(string flag)
    {
        var key = FlagKey(flag);
        var value = Text("Flag." + key);
        if (value.StartsWith("Assets.", StringComparison.Ordinal)) return flag;
        return int.TryParse(flag.AsSpan(key.Length), out var n) ? $"{value} {n + 1}" : value;
    }
}
