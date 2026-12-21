using System;
using System.Collections.Generic;
using System.Text;
using SqlSugar;

namespace TheGuideToTheNewEden.SDEBuilder.DBModels
{
    [SugarTable("types")]
    [SugarIndex("index_types_id", nameof(Id), OrderByType.Asc)]
    [SugarIndex("index_types_groupID", nameof(GroupID), OrderByType.Asc)]
    [SugarIndex("index_types_marketGroupID", nameof(MarketGroupID), OrderByType.Asc)]
    [SugarIndex("index_types_name", nameof(Name), OrderByType.Asc)]
    public class Types
    {
        [SugarColumn(IsPrimaryKey = true)]
        public int Id { get; set; }
        public string Name { get; set; }
        public int? TechLevel { get; set; }
        public bool? IsDynamicType { get; set; }
        public bool? IsRepackable { get; set; }
        public int? ShipTreeGroupID { get; set; }
        public int GroupID { get; set; }
        [SugarColumn(IsNullable = true)]
        public int? MarketGroupID { get; set; }
        public double Mass { get; set; }
        public double Volume { get; set; }
        public double PackagedVolume { get; set; }
        [SqlSugar.SugarColumn(IsNullable = true)]
        public string Description { get; set; }
        public int MetaGroupID { get; set; }
        public int PortionSize { get; set; }
        public int RaceID { get; set; }
        public int VariationParentTypeID { get; set; }
        public double BasePrice { get; set; }
        public int IconID { get; set; }
        public bool Published { get; set; }
        public double Capacity { get; set; }
        public int FactionID { get; set; }
        public int GraphicID { get; set; }
        public int MetaLevel { get; set; }
        public double Radius { get; set; }
        public int SoundID { get; set; }
        public Types() { }
        public Types(DeserializeModels.BaseModel model, LanguageEnum language)
        {
            var types = model as DeserializeModels.Types;
            Id = types.Id;
            Name = types.Names?.GetValue(language);
            TechLevel = types.TechLevel;
            IsDynamicType = types.IsDynamicType;
            IsRepackable = types.IsRepackable;
            ShipTreeGroupID = types.ShipTreeGroupID;
            GroupID = types.GroupID;
            MarketGroupID = types.MarketGroupID;
            Mass = types.Mass;
            Volume = types.Volume;
            // 打包体积：CCP SDE 4.0 起 types.jsonl 直接带 packagedVolume；
            // 少数没有该字段的类型（天体/抽象物品等）打包体积即等于体积，按 Volume 兜底。
            PackagedVolume = types.PackagedVolume > 0 ? types.PackagedVolume : types.Volume;
            Description = types.Descriptions?.GetValue(language);
            MetaGroupID = types.MetaGroupID;
            PortionSize = types.PortionSize;
            RaceID = types.RaceID;
            VariationParentTypeID = types.VariationParentTypeID;
            BasePrice = types.BasePrice;
            IconID = types.IconID;
            Published = types.Published;
            Capacity = types.Capacity;
            FactionID = types.FactionID;
            GraphicID = types.GraphicID;
            MetaLevel = types.MetaLevel;
            Radius = types.Radius;
            SoundID = types.SoundID;
        }
    }
}
