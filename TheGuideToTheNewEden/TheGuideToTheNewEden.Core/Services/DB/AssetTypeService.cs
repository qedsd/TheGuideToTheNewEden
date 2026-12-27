using System.Collections.Generic;
using System.Linq;
using TheGuideToTheNewEden.Core.DBModels;

namespace TheGuideToTheNewEden.Core.Services.DB
{
    // 资产列表只读取名称和分组，避免把每种物品的长描述载入内存。
    public static class AssetTypeService
    {
        public sealed class Entry
        {
            public int Id { get; set; }
            public int GroupId { get; set; }
            public int CategoryId { get; set; }
            public string English { get; set; }
            public string Name { get; set; }
            public string Category { get; set; }
            public string GroupName { get; set; }
            public double UnitVolume { get; set; }
        }

        public static Dictionary<int, Entry> Query(IEnumerable<int> typeIds)
        {
            var result = new Dictionary<int, Entry>();
            if (!DBService.MainDbReady) return result;
            var groups = DBService.MainDb.Queryable<InvGroup>()
                .Select(g => new { g.GroupID, g.CategoryID, g.GroupName }).ToList().ToDictionary(g => g.GroupID);
            var shipGroups = groups.Values.Where(g => g.CategoryID == 6).ToDictionary(g => g.GroupID, g => g.GroupName);
            var categories = DBService.MainDb.Queryable<InvCategoryBase>().ToList()
                .ToDictionary(c => c.CategoryID, c => c.CategoryName);
            var local = DBService.NeedLocalization && DBService.LocalDbReady;
            if (local)
            {
                foreach (var c in LocalDbService.TranInvCategories(categories.Keys.ToList()))
                    if (!string.IsNullOrWhiteSpace(c.CategoryName)) categories[c.CategoryID] = c.CategoryName;
                foreach (var g in LocalDbService.TranInvGroups(shipGroups.Keys.ToList()))
                    if (!string.IsNullOrWhiteSpace(g.GroupName)) shipGroups[g.GroupID] = g.GroupName;
            }
            // 分批限制 SQL 长度。检索保留英文原名和本地名称。
            var batch = new List<int>(800);
            void ReadBatch()
            {
                var types = DBService.MainDb.Queryable<InvType>().Where(t => batch.Contains(t.TypeID))
                    .Select(t => new { t.TypeID, t.GroupID, t.TypeName, t.PackagedVolume, t.Volume }).ToList();
                foreach (var t in types)
                {
                    groups.TryGetValue(t.GroupID, out var group);
                    var category = group?.CategoryID ?? 0;
                    shipGroups.TryGetValue(t.GroupID, out var groupName);
                    categories.TryGetValue(category, out var categoryName);
                    result[t.TypeID] = new Entry { Id = t.TypeID, GroupId = t.GroupID, CategoryId = category,
                        Category = categoryName, English = t.TypeName, Name = t.TypeName, GroupName = groupName ?? group?.GroupName,
                        // 与商业估价一致，优先按打包体积统计。
                        UnitVolume = t.PackagedVolume > 0 ? t.PackagedVolume : t.Volume };
                }
                if (local)
                {
                    var names = DBService.LocalDb.Queryable<InvTypeBase>().Where(t => batch.Contains(t.TypeID))
                        .Select(t => new { t.TypeID, t.TypeName }).ToList();
                    foreach (var t in names)
                        if (result.TryGetValue(t.TypeID, out var item) && !string.IsNullOrWhiteSpace(t.TypeName))
                            item.Name = t.TypeName;
                }
                batch.Clear();
            }

            foreach (var id in typeIds.Distinct())
            {
                batch.Add(id);
                if (batch.Count == 800) ReadBatch();
            }
            if (batch.Count != 0) ReadBatch();
            return result;
        }
    }
}
