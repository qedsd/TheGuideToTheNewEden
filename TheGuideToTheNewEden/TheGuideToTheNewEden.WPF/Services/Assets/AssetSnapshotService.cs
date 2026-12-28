using System.Collections.Concurrent;
using System.IO;
using TheGuideToTheNewEden.Core;
using TheGuideToTheNewEden.Core.Models.Character;
using TheGuideToTheNewEden.Core.Services.DB;
using TheGuideToTheNewEden.WPF.Services.Characters;
using TheGuideToTheNewEden.WPF.Services.Settings;

namespace TheGuideToTheNewEden.WPF.Services.Assets;

internal sealed record AssetItem(long Id, int TypeId, long Quantity, long Parent, string Kind, string Flag,
    bool Singleton, bool? BlueprintCopy);

internal sealed record AssetSnapshot(DateTimeOffset Loaded, DateTimeOffset Expires, AssetItem[] Items);
internal sealed record AssetNames(Dictionary<long, string> Names, long ShipId = 0, int ShipType = 0,
    string? ShipName = null, long ShipLocation = 0);
internal sealed record CharacterAssets(CharacterContext Context, AssetSnapshot? Snapshot, string? Warning)
{
    public AssetNames Details { get; set; } = new([]);
}

internal readonly record struct AssetAccess(long Id, string? OwnerHash, bool Assets, bool Ship, bool Location, bool Structures)
{
    public static AssetAccess From(AuthorizedCharacterData character)
    {
        bool Can(string scope) => character.Scopes?.Contains(scope, StringComparison.OrdinalIgnoreCase) == true;
        return new(character.CharacterID, character.CharacterOwnerHash, Can("esi-assets.read_assets.v1"),
            Can("esi-location.read_ship_type.v1"), Can("esi-location.read_location.v1"), Can("esi-universe.read_structures.v1"));
    }
}

/// <summary>按服务器和角色保存完整清单。缓存中不包含令牌。只有完整、同一版本的分页结果才能覆盖上次快照。</summary>
internal static class AssetSnapshotService
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new();
    private static readonly SemaphoreSlim RefreshGate = new(1);
    private static string Key => $"assets_v1_{GameServerSelectorService.Value}";

    internal static async Task<bool> AuthenticateAsync(CharacterContext context, CancellationToken token)
    {
        if (context.Character.IsTokenValid()) return true;
        // 多个过期角色同时刷新会并发写同一份授权文件。
        await RefreshGate.WaitAsync(token);
        try { return await context.EnsureTokenValidAsync(); }
        finally { RefreshGate.Release(); }
    }

    public static async Task<CharacterAssets> LoadAsync(CharacterContext context, bool force, CancellationToken token)
    {
        var id = context.CharacterId;
        var key = Key;
        if (!AssetAccess.From(context.Character).Assets)
            return new(context, null, "Assets.NoScope");

        var gate = Gates.GetOrAdd($"{key}_{id}", _ => new(1));
        await gate.WaitAsync(token);
        AssetSnapshot? previous = null;
        try
        {
            CharacterCache.TryGet(id, key, out previous);
            if (!force && previous?.Expires > DateTimeOffset.UtcNow) return new(context, previous, null);
            if (!await AuthenticateAsync(context, token)) return new(context, previous, "Assets.Login");
            var items = new Dictionary<long, AssetItem>();
            var pages = 1;
            DateTimeOffset? stamp = null;
            var expires = DateTimeOffset.UtcNow.AddHours(1);
            for (var page = 1; page <= pages; page++)
            {
                token.ThrowIfCancellationRequested();
                var response = await context.Api.Assets.GetCharacterAssetsAsync(context.Auth, page, null);
                if (response?.Model is null) throw new InvalidDataException($"Empty assets response, page {page}");
                var count = Math.Max(1, response.MaxPages);
                if (page == 1)
                {
                    stamp = response.LastModified;
                    pages = count;
                    expires = DateTimeOffset.UtcNow.Add(response.CacheControlMaxAge ?? TimeSpan.FromHours(1));
                }
                else if (pages != count || response.LastModified != stamp)
                    throw new InvalidDataException("Assets changed during pagination");

                foreach (var a in response.Model)
                {
                    if (a.TypeId <= 0 || a.Quantity <= 0) continue;
                    var item = new AssetItem(a.ItemId, checked((int)a.TypeId), a.Quantity, a.LocationId,
                        a.LocationType, a.LocationFlag, a.IsSingleton, a.IsBlueprintCopy);
                    if (!items.TryAdd(item.Id, item) && items[item.Id] != item)
                        throw new InvalidDataException("Conflicting asset records");
                }
            }
            token.ThrowIfCancellationRequested();
            var snapshot = new AssetSnapshot(DateTimeOffset.UtcNow, expires, items.Values.ToArray());
            CharacterCache.Set(id, key, snapshot, TimeSpan.FromDays(7));
            return new(context, snapshot, null);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            Log.Error(ex);
            return new(context, previous, "Assets.LoadFailed");
        }
        finally { gate.Release(); }
    }

    public static async Task EnrichAsync(CharacterAssets source, Dictionary<int, AssetTypeService.Entry> types,
        bool force, CancellationToken token)
    {
        var context = source.Context;
        var access = AssetAccess.From(context.Character);
        var key = Key + "_names";
        AssetNames? cached = null;
        if (!force && CharacterCache.TryGet(context.CharacterId, key, out cached) && cached != null)
        {
            source.Details = cached;
        }
        var items = source.Snapshot!.Items;
        var ids = items.Select(a => a.Id).ToHashSet();
        var parents = items.Select(a => a.Parent).ToHashSet();
        var structures = items.Where(a => a.Parent >= 1_000_000_000_000 && !ids.Contains(a.Parent)
                && a.Flag != "AssetSafety").Select(a => a.Parent).Distinct()
            .Where(id => StructureService.GetStructure(id) is null).ToHashSet();
        var namesNeeded = force || cached is null;
        if (!namesNeeded && structures.Count == 0) return;
        if (source.Warning != null || !await AuthenticateAsync(context, token)) return;

        if (namesNeeded)
        {
            var names = new Dictionary<long, string>();
            var complete = true;
            var named = items.Where(a => a.Singleton && (parents.Contains(a.Id) ||
                types.TryGetValue(a.TypeId, out var t) && (t.CategoryId == 6 || t.GroupId is 12 or 340 or 448 or 649)))
                .Select(a => a.Id);
            foreach (var batch in named.Chunk(1000))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var response = await context.Api.Assets.GetCharacterAssetNamesAsync(context.Auth, batch.ToList());
                    if (response?.Model == null) { complete = false; continue; }
                    foreach (var entry in response.Model)
                        if (!string.IsNullOrWhiteSpace(entry.Name) && entry.Name != "None") names[entry.ItemId] = entry.Name;
                }
                catch (Exception ex) when (!token.IsCancellationRequested) { Log.Error(ex); complete = false; }
            }
            source.Details = new(names);
            // 在太空中的当前舰船可能只有子记录。只按实例 ID 补路径，不额外计入资产。
            if (structures.Count > 0 && access.Ship)
            {
                try
                {
                    var ship = (await context.Api.Location.GetCurrentShipAsync(context.Auth, null))?.Model;
                    if (ship != null && structures.Contains(ship.ShipItemId))
                    {
                        var location = access.Location
                            ? (await context.Api.Location.GetCharacterLocationAsync(context.Auth, null))?.Model : null;
                        source.Details = new(names, ship.ShipItemId, (int)ship.ShipTypeId, ship.ShipName,
                            location?.StationId ?? location?.StructureId ?? location?.SolarSystemId ?? 0);
                    }
                }
                catch (Exception ex) when (!token.IsCancellationRequested) { Log.Error(ex); }
            }
            token.ThrowIfCancellationRequested();
            if (complete) CharacterCache.Set(context.CharacterId, key, source.Details, TimeSpan.FromHours(1));
        }
        structures.Remove(source.Details.ShipId);
        if (source.Details.ShipLocation >= 1_000_000_000_000) structures.Add(source.Details.ShipLocation);
        if (structures.Count > 0 && access.Structures)
            await StructureService.ResolveStructuresAsync(structures, context, true, cancellationToken: token);
    }
}
