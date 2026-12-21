using System.Collections.Generic;
using Newtonsoft.Json;

namespace TheGuideToTheNewEden.SDEBuilder.DeserializeModels
{
    public class TypeLists : BaseModel
    {
        [JsonProperty("name")]
        public string Name { get; set; }
        public new string Names { get; set; }
        public List<int> IncludedGroupIDs { get; set; }
        public List<int> IncludedCategoryIDs { get; set; }
        public List<int> ExcludedTypeIDs { get; set; }
        public List<int> ExcludedGroupIDs { get; set; }
        public List<int> ExcludedCategoryIDs { get; set; }
        public List<int> IncludedTypeIDs { get; set; }
    }
}
