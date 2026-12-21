using System;
using System.Collections.Generic;
using System.Text;

namespace TheGuideToTheNewEden.SDEBuilder.DeserializeModels
{
    public class TypeMaterials : BaseModel
    {
        public List<RandomMaterial> RandomizedMaterials { get; set; }
        public List<MaterialItem> Materials { get; set; }
    }

    public class RandomMaterial
    {
        public int MaterialTypeID { get; set; }
        public int QuantityMin { get; set; }
        public int QuantityMax { get; set; }
    }

    public class MaterialItem
    {
        public int MaterialTypeID { get; set; }
        public int Quantity { get; set; }
    }
}
