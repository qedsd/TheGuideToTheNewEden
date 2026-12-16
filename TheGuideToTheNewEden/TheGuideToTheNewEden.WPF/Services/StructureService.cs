using System.Collections.ObjectModel;
using System.IO;
using Newtonsoft.Json;
using TheGuideToTheNewEden.Core.Models.Universe;
using TheGuideToTheNewEden.Core.Services;
using TheGuideToTheNewEden.WPF.Services.Characters;

namespace TheGuideToTheNewEden.WPF.Services;

/// <summary>
/// 市场结构管理：本地列表读写 + **结构名称的 ESI 解析**。
/// 两个文件互不合并：
/// <list type="bullet">
///   <item><c>Configs/Structures.json</c>：ESI 解析过的结构缓存（自动回写，供订单/合同等复用）；</item>
///   <item><c>Configs/MarketStructures.json</c>：用户在设置页添加的"市场建筑"列表。</item>
/// </list>
/// </summary>
public static class StructureService
{
    private static readonly string MarketStructureFilePath = Path.Combine(
        SettingsService.DataPath, "Configs", "MarketStructures.json");

    private static readonly string AutoStructureFilePath = Path.Combine(
        SettingsService.DataPath, "Configs", "Structures.json");

    private static ObservableCollection<Structure>? _marketStructures;
    private static Dictionary<long, Structure>? _autoStructures;
    private static readonly object AutoStructureLock = new();

    public static void Init()
    {
        lock (AutoStructureLock)
        {
            _autoStructures = ReadList(AutoStructureFilePath)?.ToDictionary(p => p.Id)
                ?? new Dictionary<long, Structure>();
        }

        var list = ReadList(MarketStructureFilePath);
        _marketStructures = list is null
            ? []
            : new ObservableCollection<Structure>(list);
    }

    public static ObservableCollection<Structure> GetMarketStrutures()
    {
        return _marketStructures ??= [];
    }

    public static void SaveMarketStrutures()
    {
        WriteList(MarketStructureFilePath, GetMarketStrutures());
    }

    /// <summary>把一个已解析的结构加入市场建筑列表（已存在则忽略）。返回值表示是否新增。</summary>
    public static bool Add(Structure structure)
    {
        var structures = GetMarketStrutures();
        if (structures.Any(p => p.Id == structure.Id))
        {
            return false;
        }

        structures.Add(structure);
        SaveMarketStrutures();
        return true;
    }

    /// <summary>
    /// 批量添加市场建筑（已存在则跳过），并记录所选角色，供后续建筑订单鉴权使用。
    /// 返回实际新增数量。
    /// </summary>
    public static int AddRange(IEnumerable<Structure> structures, long characterId = 0)
    {
        var list = GetMarketStrutures();
        var added = 0;
        foreach (var structure in structures)
        {
            if (structure is null || list.Any(p => p.Id == structure.Id))
            {
                continue;
            }

            list.Add(characterId > 0
                ? new Structure
                {
                    Id = structure.Id,
                    Name = structure.Name,
                    SolarSystemId = structure.SolarSystemId,
                    SolarSystemName = structure.SolarSystemName,
                    RegionId = structure.RegionId,
                    RegionName = structure.RegionName,
                    CharacterId = (int)characterId,
                }
                : structure);
            added++;
        }

        if (added > 0)
        {
            SaveMarketStrutures();
        }

        return added;
    }

    /// <summary>按 ID 添加一个结构到市场结构列表（已存在则忽略）。返回值表示是否新增。</summary>
    public static bool Add(long id, string? name) =>
        Add(new Structure { Id = id, Name = name ?? id.ToString() });

    public static void Remove(IEnumerable<Structure> structures)
    {
        var list = GetMarketStrutures();
        foreach (var structure in structures.ToList())
        {
            list.Remove(structure);
        }

        SaveMarketStrutures();
    }

    public static Structure? GetStructure(long id)
    {
        lock (AutoStructureLock)
        {
            if (_autoStructures is not null && _autoStructures.TryGetValue(id, out var auto))
            {
                return auto;
            }
        }

        return GetMarketStrutures().FirstOrDefault(p => p.Id == id);
    }

    public static List<Structure>? GetStructuresOfRegion(long regionId)
    {
        var result = new List<Structure>();

        List<Structure> autoStructures;
        lock (AutoStructureLock)
        {
            autoStructures = _autoStructures is null
                ? []
                : _autoStructures.Values.Where(p => p.RegionId == regionId).ToList();
        }

        if (autoStructures.Count > 0)
        {
            result.AddRange(autoStructures);
        }

        foreach (var structure in GetMarketStrutures().Where(p => p.RegionId == regionId))
        {
            if (result.All(p => p.Id != structure.Id))
            {
                result.Add(structure);
            }
        }

        return result.Count == 0 ? null : result;
    }

    // ---------- 结构名称的 ESI 解析 ----------

    /// <summary>
    /// 按结构 ID 解析结构名称（含所在星系/星域）。
    /// 命中本地缓存直接返回；否则用**默认角色**的授权调 ESI 解析并回写 <c>Structures.json</c>。
    /// 注意：结构 ID 约 1e12，绝不能走 <c>IDNameService</c>（int，会静默截断）。
    /// </summary>
    public static async Task<Structure?> QueryStructureAsync(long id)
    {
        var local = GetStructure(id);
        if (local is not null)
        {
            return local;
        }

        var character = await CharacterStore.GetDefaultAsync();
        return character is null ? null : await QueryStructureAsync(id, character.CharacterID);
    }

    /// <summary>
    /// 按结构 ID 解析结构名称，用指定角色的授权调 ESI。
    /// <paramref name="characterId"/> &lt;= 0 时只查本地缓存、不发 ESI（与 WinUI 版 <c>-1</c> 的语义一致）；
    /// 需要 <c>esi-universe.read_structures.v1</c> 权限。
    /// </summary>
    public static async Task<Structure?> QueryStructureAsync(long id, long characterId)
    {
        var local = GetStructure(id);
        if (local is not null)
        {
            return local;
        }

        if (characterId <= 0)
        {
            return null;
        }

        try
        {
            var character = CharacterStore.Get(characterId);
            if (character is null || !await CharacterStore.EnsureTokenValidAsync(character))
            {
                return null;
            }

            var context = new CharacterContext(character);
            var structure = await FetchStructureAsync(id, context);
            if (structure is null)
            {
                return null;
            }

            await EnrichAsync([structure]);
            CacheAutoStructures([structure]);
            return structure;
        }
        catch (Exception ex)
        {
            // 结构未公开 / 无 market 权限 / 角色无 read_structures 权限时会失败，属预期情况
            Core.Log.Error(ex);
            return null;
        }
    }

    /// <summary>
    /// 批量解析结构 ID：本地缓存命中直接复用，未命中按最多 4 个并发调用 ESI；
    /// 解析成功后统一补全 SDE 星系/星域并回写 <c>Structures.json</c>。
    /// </summary>
    public static async Task<StructureResolutionResult> ResolveStructuresAsync(
        IReadOnlyCollection<long> ids,
        CharacterContext context,
        bool allowRemoteLookup,
        IProgress<StructureSearchProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var result = new StructureResolutionResult();
        if (ids.Count == 0)
        {
            return result;
        }

        var resolved = new List<Structure>();
        var remoteIds = new List<long>();
        var failed = 0;
        var accessDenied = 0;
        foreach (var id in ids)
        {
            var local = GetStructure(id);
            if (local is not null)
            {
                resolved.Add(local);
                continue;
            }

            if (!allowRemoteLookup)
            {
                failed++;
                continue;
            }

            remoteIds.Add(id);
        }

        var fetched = new List<Structure>();
        if (remoteIds.Count > 0)
        {
            var total = remoteIds.Count;
            var completed = 0;
            using var gate = new SemaphoreSlim(4);
            var tasks = remoteIds.Select(async id =>
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var structure = await FetchStructureAsync(id, context).ConfigureAwait(false);
                    if (structure is null)
                    {
                        Interlocked.Increment(ref failed);
                    }
                    else
                    {
                        lock (fetched)
                        {
                            fetched.Add(structure);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Core.Log.Error(ex);
                    Interlocked.Increment(ref failed);
                    if (IsAccessDenied(ex))
                    {
                        Interlocked.Increment(ref accessDenied);
                    }
                }
                finally
                {
                    gate.Release();
                    var done = Interlocked.Increment(ref completed);
                    progress?.Report(new StructureSearchProgress(StructureSearchStage.Resolving, done, total));
                }
            }).ToList();

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        if (fetched.Count > 0)
        {
            await EnrichAsync(fetched).ConfigureAwait(false);
            CacheAutoStructures(fetched);
        }

        resolved.AddRange(fetched);
        result.Structures.AddRange(resolved.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase));
        result.FailedCount = failed;
        result.AccessDeniedCount = accessDenied;
        return result;
    }

    /// <summary>ESI 返回 403 / Forbidden 或缺少角色权限时，归为“无权访问该建筑”。</summary>
    private static bool IsAccessDenied(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            var message = current.Message;
            if (!string.IsNullOrEmpty(message)
                && (message.Contains("Forbidden", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("required role", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<Structure?> FetchStructureAsync(long id, CharacterContext context)
    {
        var resp = await context.Api.Universe.GetStructureInfoAsync(context.Auth, id);
        if (resp?.Model is null)
        {
            return null;
        }

        return new Structure
        {
            Id = id,
            Name = resp.Model.Name,
            SolarSystemId = (int)resp.Model.SolarSystemId,
            CharacterId = (int)context.CharacterId,
        };
    }

    /// <summary>用本地 SDE 补全结构所在星系与星域（ESI 只给 SolarSystemId）。</summary>
    private static async Task EnrichAsync(List<Structure> structures)
    {
        if (structures.Count == 0)
        {
            return;
        }

        try
        {
            var systemIds = structures.Select(p => p.SolarSystemId).Where(p => p > 0).Distinct().ToList();
            if (systemIds.Count > 0)
            {
                var systems = await Core.Services.DB.MapSolarSystemService.QueryAsync(systemIds);
                if (systems is not null)
                {
                    var dic = systems.ToDictionary(p => p.SolarSystemID);
                    foreach (var structure in structures)
                    {
                        if (dic.TryGetValue(structure.SolarSystemId, out var system))
                        {
                            structure.SolarSystemName = system.SolarSystemName;
                            structure.RegionId = system.RegionID;
                        }
                    }
                }
            }

            var regionIds = structures.Select(p => p.RegionId).Where(p => p > 0).Distinct().ToList();
            if (regionIds.Count > 0)
            {
                var regions = await Core.Services.DB.MapRegionService.QueryAsync(regionIds);
                if (regions is not null)
                {
                    var dic = regions.ToDictionary(p => p.RegionID);
                    foreach (var structure in structures)
                    {
                        if (dic.TryGetValue(structure.RegionId, out var region))
                        {
                            structure.RegionName = region.RegionName;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Core.Log.Error(ex);
        }
    }

    private static void CacheAutoStructures(IEnumerable<Structure> structures)
    {
        lock (AutoStructureLock)
        {
            _autoStructures ??= new Dictionary<long, Structure>();
            foreach (var structure in structures)
            {
                _autoStructures[structure.Id] = structure;
            }
        }

        SaveAutoStructures();
    }

    private static void SaveAutoStructures()
    {
        lock (AutoStructureLock)
        {
            if (_autoStructures is not null)
            {
                WriteList(AutoStructureFilePath, _autoStructures.Values.ToList());
            }
        }
    }

    private static List<Structure>? ReadList(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var list = JsonConvert.DeserializeObject<List<Structure>>(File.ReadAllText(path));
            return list?.Where(p => p is not null).ToList();
        }
        catch (Exception ex)
        {
            Core.Log.Error(ex);
            return null;
        }
    }

    private static void WriteList(string path, IEnumerable<Structure> structures)
    {
        var folder = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        File.WriteAllText(path, JsonConvert.SerializeObject(structures));
    }
}

public sealed class StructureResolutionResult
{
    public List<Structure> Structures { get; } = [];

    public int FailedCount { get; set; }

    public int AccessDeniedCount { get; set; }
}
