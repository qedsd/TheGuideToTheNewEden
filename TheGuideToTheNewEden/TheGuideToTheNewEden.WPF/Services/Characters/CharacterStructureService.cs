using TheGuideToTheNewEden.Core.Models.Character;
using TheGuideToTheNewEden.Core.Models.Universe;

namespace TheGuideToTheNewEden.WPF.Services.Characters;

/// <summary>按角色搜索可用建筑时选择的来源。</summary>
public sealed class StructureSearchOptions
{
    public bool IncludeAssets { get; init; } = true;

    public bool IncludeClones { get; init; } = true;
}

public enum StructureSearchStage
{
    /// <summary>正在读取角色资产 / 克隆位置。</summary>
    Collecting,

    /// <summary>正在把结构 ID 解析成名称与所在星系。</summary>
    Resolving,
}

public readonly record struct StructureSearchProgress(StructureSearchStage Stage, int Completed = 0, int Total = 0);

public sealed class StructureSearchResult
{
    public List<Structure> Structures { get; } = [];

    /// <summary>去重、排除已添加建筑后，实际需要解析的结构数量。</summary>
    public int TotalIds { get; set; }

    /// <summary>解析失败的结构数量（无权限、结构不可访问、网络错误等）。</summary>
    public int FailedCount { get; set; }

    /// <summary>其中因角色没有该建筑访问权限而失败的数量。</summary>
    public int AccessDeniedCount { get; set; }

    public bool TokenInvalid { get; set; }

    public bool AssetsScopeMissing { get; set; }

    public bool ClonesScopeMissing { get; set; }

    public bool ReadStructuresScopeMissing { get; set; }

    public bool AssetRequestFailed { get; set; }

    public bool CloneRequestFailed { get; set; }
}

/// <summary>
/// 按角色 ESI 获取可用的玩家建筑：只读取角色资产位置与克隆位置，不拉取公开建筑。
/// 结构 ID 先去重、排除已添加到市场建筑列表的项，再交给 <see cref="StructureService"/> 解析详情。
/// </summary>
public static class CharacterStructureService
{
    private const string AssetCacheKey = "structure_asset_ids";
    private const string CloneCacheKey = "structure_clone_ids";
    private const string AssetsScope = "esi-assets.read_assets.v1";
    private const string ClonesScope = "esi-clones.read_clones.v1";
    private const string ReadStructuresScope = "esi-universe.read_structures.v1";
    private const long StructureIdFloor = 1_000_000_000_000;

    private static readonly TimeSpan AssetCacheTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan CloneCacheTtl = TimeSpan.FromMinutes(30);

    public static async Task<StructureSearchResult> SearchAsync(
        AuthorizedCharacterData character,
        StructureSearchOptions options,
        IProgress<StructureSearchProgress>? progress = null,
        CancellationToken cancellationToken = default,
        IReadOnlySet<long>? excludedIds = null,
        bool forceRefresh = false)
    {
        var result = new StructureSearchResult();
        if (!await CharacterStore.EnsureTokenValidAsync(character))
        {
            result.TokenInvalid = true;
            return result;
        }

        var context = new CharacterContext(character);
        var ids = new HashSet<long>();

        progress?.Report(new StructureSearchProgress(StructureSearchStage.Collecting));

        if (options.IncludeAssets)
        {
            if (!HasScope(character, AssetsScope))
            {
                result.AssetsScopeMissing = true;
            }
            else
            {
                try
                {
                    var assetIds = await GetAssetStructureIdsAsync(context, forceRefresh, cancellationToken);
                    if (assetIds is null)
                    {
                        result.AssetRequestFailed = true;
                    }
                    else
                    {
                        ids.UnionWith(assetIds);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Core.Log.Error(ex);
                    result.AssetRequestFailed = true;
                }
            }
        }

        if (options.IncludeClones)
        {
            if (!HasScope(character, ClonesScope))
            {
                result.ClonesScopeMissing = true;
            }
            else
            {
                try
                {
                    var cloneIds = await GetCloneStructureIdsAsync(context, forceRefresh, cancellationToken);
                    if (cloneIds is null)
                    {
                        result.CloneRequestFailed = true;
                    }
                    else
                    {
                        ids.UnionWith(cloneIds);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Core.Log.Error(ex);
                    result.CloneRequestFailed = true;
                }
            }
        }

        if (excludedIds is not null)
        {
            ids.ExceptWith(excludedIds);
        }

        result.TotalIds = ids.Count;
        if (ids.Count == 0)
        {
            return result;
        }

        result.ReadStructuresScopeMissing = !HasScope(character, ReadStructuresScope);
        var resolution = await StructureService.ResolveStructuresAsync(
            ids,
            context,
            allowRemoteLookup: !result.ReadStructuresScopeMissing,
            progress,
            cancellationToken);
        result.Structures.AddRange(resolution.Structures);
        result.FailedCount = resolution.FailedCount;
        result.AccessDeniedCount = resolution.AccessDeniedCount;
        return result;
    }

    private static async Task<List<long>?> GetAssetStructureIdsAsync(
        CharacterContext context,
        bool forceRefresh,
        CancellationToken cancellationToken)
    {
        if (!forceRefresh
            && CharacterCache.TryGet<List<long>>(context.CharacterId, AssetCacheKey, out var cached)
            && cached is not null)
        {
            return cached;
        }

        var ids = new HashSet<long>();
        var page = 1;
        var maxPages = 1;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = await context.Api.Assets.GetCharacterAssetsAsync(context.Auth, page, null);
            if (response?.Model is null)
            {
                return null;
            }

            foreach (var asset in response.Model)
            {
                if (asset.LocationId > 0 && IsStructureLocation(asset.LocationType, asset.LocationId))
                {
                    ids.Add(asset.LocationId);
                }
            }

            maxPages = response.MaxPages > 0 ? response.MaxPages : 1;
            page++;
        }
        while (page <= maxPages);

        var list = ids.ToList();
        CharacterCache.Set(context.CharacterId, AssetCacheKey, list, AssetCacheTtl);
        return list;
    }

    private static async Task<List<long>?> GetCloneStructureIdsAsync(
        CharacterContext context,
        bool forceRefresh,
        CancellationToken cancellationToken)
    {
        if (!forceRefresh
            && CharacterCache.TryGet<List<long>>(context.CharacterId, CloneCacheKey, out var cached)
            && cached is not null)
        {
            return cached;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var clones = (await context.Api.Clones.GetClonesAsync(context.Auth)).Model;
        if (clones is null)
        {
            return null;
        }

        var ids = new HashSet<long>();
        if (clones.HomeLocation?.LocationId is { } homeId
            && homeId > 0
            && IsStructureLocation(clones.HomeLocation.LocationType, homeId))
        {
            ids.Add(homeId);
        }

        foreach (var clone in clones.JumpClones ?? [])
        {
            if (clone.LocationId > 0 && IsStructureLocation(clone.LocationType, clone.LocationId))
            {
                ids.Add(clone.LocationId);
            }
        }

        var list = ids.ToList();
        CharacterCache.Set(context.CharacterId, CloneCacheKey, list, CloneCacheTtl);
        return list;
    }

    /// <summary>优先按 ESI 的 location_type 判断；模型没有该字段时按玩家结构 ID 范围兜底。</summary>
    private static bool IsStructureLocation(string? locationType, long locationId) =>
        string.IsNullOrWhiteSpace(locationType)
            ? locationId >= StructureIdFloor
            : string.Equals(locationType, "structure", StringComparison.OrdinalIgnoreCase);

    private static bool HasScope(AuthorizedCharacterData character, string scope) =>
        character.Scopes?.Contains(scope, StringComparison.OrdinalIgnoreCase) == true;
}
