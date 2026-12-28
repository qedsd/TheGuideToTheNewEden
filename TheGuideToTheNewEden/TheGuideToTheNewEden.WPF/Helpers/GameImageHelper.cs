using TheGuideToTheNewEden.Core.DBModels;
using TheGuideToTheNewEden.Core.Enums;
using TheGuideToTheNewEden.Core.Services.DB;
using TheGuideToTheNewEden.WPF.Services.Settings;

namespace TheGuideToTheNewEden.WPF.Helpers;

/// <summary>
/// 物品/实体图片地址（与 WinUI 版 <c>GameImageConverter</c> 规则一致）：
/// 国际服走 images.evetech.net（舰船与无人机用 render、其余用 icon），国服走 image.evepc.163.com。
/// </summary>
public static class GameImageHelper
{
    internal const int BlueprintCategoryId = 9;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(long TypeId, int Size, GameServerType Server), string> TypeUrlCache = new();

    /// <summary>按物品类型选择图片。只有物品类型 ID 时，蓝图使用原件图。</summary>
    public static string? BuildTypeImageUrl(long typeId, int size = 64)
    {
        if (typeId <= 0) return null;

        var server = GameServerSelectorService.Value;
        if (!DBService.MainDbReady) return FormatTypeImageUrl(typeId, 0, false, size, server);

        var key = (typeId, size, server);
        if (TypeUrlCache.TryGetValue(key, out var cached)) return cached;

        try
        {
            var type = InvTypeService.QueryType(typeId, local: false);
            if (type == null) return FormatTypeImageUrl(typeId, 0, false, size, server);

            var categoryId = DBService.MainDb.Queryable<InvGroup>()
                .Where(group => group.GroupID == type.GroupID)
                .Select(group => group.CategoryID)
                .First();
            return TypeUrlCache.GetOrAdd(key, FormatTypeImageUrl(typeId, categoryId, false, size, server));
        }
        catch (Exception ex)
        {
            Core.Log.Error(ex);
            return FormatTypeImageUrl(typeId, 0, false, size, server);
        }
    }

    /// <summary>调用方已有物品类别时，直接选择图片，无需查库。</summary>
    internal static string BuildCategorizedTypeImageUrl(long typeId, int categoryId, bool blueprintCopy, int size = 64) =>
        FormatTypeImageUrl(typeId, categoryId, blueprintCopy, size, GameServerSelectorService.Value);

    private static string FormatTypeImageUrl(long typeId, int categoryId, bool blueprintCopy, int size, GameServerType server)
    {
        if (categoryId == BlueprintCategoryId)
        {
            var variation = blueprintCopy ? "bpc" : "bp";
            return $"https://images.evetech.net/types/{typeId}/{variation}?size={size}";
        }

        if (server == GameServerType.Serenity)
            return $"https://image.evepc.163.com/types/{typeId}_{size}.png";

        var kind = categoryId is 6 or 18 ? "render" : "icon";
        return $"https://images.evetech.net/types/{typeId}/{kind}?size={size}";
    }

    /// <summary>角色头像地址（国服走 evepc 的 characters，其余走 evetech 的 portrait）。</summary>
    public static string? BuildCharacterPortraitUrl(long characterId, int size = 64)
    {
        if (characterId <= 0)
        {
            return null;
        }

        return GameServerSelectorService.Value == GameServerType.Serenity
            ? $"https://image.evepc.163.com/characters/{characterId}_{size}.jpg"
            : $"https://images.evetech.net/characters/{characterId}/portrait?size={size}";
    }

    /// <summary>军团徽标地址。</summary>
    public static string? BuildCorporationLogoUrl(long corporationId, int size = 64)
    {
        if (corporationId <= 0)
        {
            return null;
        }

        return GameServerSelectorService.Value == GameServerType.Serenity
            ? $"https://image.evepc.163.com/corporations/{corporationId}_{size}.png"
            : $"https://images.evetech.net/corporations/{corporationId}/logo?size={size}";
    }

    /// <summary>联盟徽标地址。</summary>
    public static string? BuildAllianceLogoUrl(long allianceId, int size = 64)
    {
        if (allianceId <= 0)
        {
            return null;
        }

        return GameServerSelectorService.Value == GameServerType.Serenity
            ? $"https://image.evepc.163.com/alliances/{allianceId}_{size}.png"
            : $"https://images.evetech.net/alliances/{allianceId}/logo?size={size}";
    }

    /// <summary>
    /// 按实体类别分派的统一入口：角色→头像，军团/联盟→徽标，物品→物品图标；
    /// 其余类别（星系/星座/星域/结构等）没有公开图片，返回 null。
    /// </summary>
    public static string? BuildEntityImageUrl(IdName.CategoryEnum category, long id, int size = 64) => category switch
    {
        IdName.CategoryEnum.Character => BuildCharacterPortraitUrl(id, size),
        IdName.CategoryEnum.Corporation => BuildCorporationLogoUrl(id, size),
        IdName.CategoryEnum.Alliance => BuildAllianceLogoUrl(id, size),
        IdName.CategoryEnum.InventoryType => BuildTypeImageUrl(id, size),
        _ => null,
    };
}

