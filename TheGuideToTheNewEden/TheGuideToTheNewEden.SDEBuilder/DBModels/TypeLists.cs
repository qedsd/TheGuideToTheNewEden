using Newtonsoft.Json;
using SqlSugar;

namespace TheGuideToTheNewEden.SDEBuilder.DBModels
{
    [SugarTable("typeLists")]
    [SugarIndex("index_typeLists_id", nameof(Id), OrderByType.Asc)]
    public class TypeLists
    {
        [SugarColumn(IsPrimaryKey = true)]
        public int Id { get; set; }
        [SugarColumn(IsNullable = true)]
        public string Name { get; set; }
        [SugarColumn(IsNullable = true)]
        public string IncludedTypeIDs { get; set; }
        [SugarColumn(IsNullable = true)]
        public string IncludedGroupIDs { get; set; }
        [SugarColumn(IsNullable = true)]
        public string IncludedCategoryIDs { get; set; }
        [SugarColumn(IsNullable = true)]
        public string ExcludedTypeIDs { get; set; }
        [SugarColumn(IsNullable = true)]
        public string ExcludedGroupIDs { get; set; }
        [SugarColumn(IsNullable = true)]
        public string ExcludedCategoryIDs { get; set; }
        [SugarColumn(IsNullable = true)]
        public string ResolvedTypeIDs { get; set; }
        public TypeLists() { }
        public TypeLists(DeserializeModels.BaseModel model)
        {
            var data = model as DeserializeModels.TypeLists;
            Id = data.Id;
            Name = data.Name ?? data.Names;
            IncludedGroupIDs = data.IncludedGroupIDs == null ? null : JsonConvert.SerializeObject(data.IncludedGroupIDs);
            IncludedCategoryIDs = data.IncludedCategoryIDs == null ? null : JsonConvert.SerializeObject(data.IncludedCategoryIDs);
            ExcludedTypeIDs = data.ExcludedTypeIDs == null ? null : JsonConvert.SerializeObject(data.ExcludedTypeIDs);
            ExcludedGroupIDs = data.ExcludedGroupIDs == null ? null : JsonConvert.SerializeObject(data.ExcludedGroupIDs);
            ExcludedCategoryIDs = data.ExcludedCategoryIDs == null ? null : JsonConvert.SerializeObject(data.ExcludedCategoryIDs);
            IncludedTypeIDs = data.IncludedTypeIDs == null ? null : JsonConvert.SerializeObject(data.IncludedTypeIDs);
        }
    }
}
