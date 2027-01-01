using System.Collections.Generic;
using LinqToDB.Mapping;
using WDE.Common.Database;

namespace WDE.CMMySqlDatabase.Models
{
    /// <summary>What a quest wants.</summary>
    [Table(Name = "quest_template")]
    public class MySqlQuestRequirementsWoTLK
    {
        [Column("entry", IsPrimaryKey = true)] public uint Entry { get; set; }
        [Column("ReqCreatureOrGOId1")] public int Object1 { get; set; }
        [Column("ReqCreatureOrGOCount1")] public int ObjectCount1 { get; set; }
        [Column("ObjectiveText1")] public string? Text1 { get; set; }
        [Column("ReqCreatureOrGOId2")] public int Object2 { get; set; }
        [Column("ReqCreatureOrGOCount2")] public int ObjectCount2 { get; set; }
        [Column("ObjectiveText2")] public string? Text2 { get; set; }
        [Column("ReqCreatureOrGOId3")] public int Object3 { get; set; }
        [Column("ReqCreatureOrGOCount3")] public int ObjectCount3 { get; set; }
        [Column("ObjectiveText3")] public string? Text3 { get; set; }
        [Column("ReqCreatureOrGOId4")] public int Object4 { get; set; }
        [Column("ReqCreatureOrGOCount4")] public int ObjectCount4 { get; set; }
        [Column("ObjectiveText4")] public string? Text4 { get; set; }
        [Column("ReqItemId1")] public uint Item1 { get; set; }
        [Column("ReqItemCount1")] public int ItemCount1 { get; set; }
        [Column("ReqItemId2")] public uint Item2 { get; set; }
        [Column("ReqItemCount2")] public int ItemCount2 { get; set; }
        [Column("ReqItemId3")] public uint Item3 { get; set; }
        [Column("ReqItemCount3")] public int ItemCount3 { get; set; }
        [Column("ReqItemId4")] public uint Item4 { get; set; }
        [Column("ReqItemCount4")] public int ItemCount4 { get; set; }
        [Column("ReqItemId5")] public uint Item5 { get; set; }
        [Column("ReqItemCount5")] public int ItemCount5 { get; set; }
        [Column("ReqItemId6")] public uint Item6 { get; set; }
        [Column("ReqItemCount6")] public int ItemCount6 { get; set; }

        public IReadOnlyList<IQuestObjective> ToObjectives() => QuestRequirements.ToObjectives(Entry,
            [new(Object1, ObjectCount1, Text1), new(Object2, ObjectCount2, Text2), new(Object3, ObjectCount3, Text3), new(Object4, ObjectCount4, Text4)],
            [new(Item1, ItemCount1), new(Item2, ItemCount2), new(Item3, ItemCount3), new(Item4, ItemCount4), new(Item5, ItemCount5), new(Item6, ItemCount6)]);
    }
}
