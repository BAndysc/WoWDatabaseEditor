using System.Collections.Generic;
using LinqToDB.Mapping;
using WDE.Common.Database;

namespace WDE.TrinityMySqlDatabase.Models
{
    /// <summary>What a quest wants.</summary>
    [Table(Name = "quest_template")]
    public class MySqlQuestRequirements
    {
        [Column("ID", IsPrimaryKey = true)] public uint Entry { get; set; }
        [Column("RequiredNpcOrGo1")] public int Object1 { get; set; }
        [Column("RequiredNpcOrGoCount1")] public int ObjectCount1 { get; set; }
        [Column("ObjectiveText1")] public string? Text1 { get; set; }
        [Column("RequiredNpcOrGo2")] public int Object2 { get; set; }
        [Column("RequiredNpcOrGoCount2")] public int ObjectCount2 { get; set; }
        [Column("ObjectiveText2")] public string? Text2 { get; set; }
        [Column("RequiredNpcOrGo3")] public int Object3 { get; set; }
        [Column("RequiredNpcOrGoCount3")] public int ObjectCount3 { get; set; }
        [Column("ObjectiveText3")] public string? Text3 { get; set; }
        [Column("RequiredNpcOrGo4")] public int Object4 { get; set; }
        [Column("RequiredNpcOrGoCount4")] public int ObjectCount4 { get; set; }
        [Column("ObjectiveText4")] public string? Text4 { get; set; }
        [Column("RequiredItemId1")] public uint Item1 { get; set; }
        [Column("RequiredItemCount1")] public int ItemCount1 { get; set; }
        [Column("RequiredItemId2")] public uint Item2 { get; set; }
        [Column("RequiredItemCount2")] public int ItemCount2 { get; set; }
        [Column("RequiredItemId3")] public uint Item3 { get; set; }
        [Column("RequiredItemCount3")] public int ItemCount3 { get; set; }
        [Column("RequiredItemId4")] public uint Item4 { get; set; }
        [Column("RequiredItemCount4")] public int ItemCount4 { get; set; }
        [Column("RequiredItemId5")] public uint Item5 { get; set; }
        [Column("RequiredItemCount5")] public int ItemCount5 { get; set; }
        [Column("RequiredItemId6")] public uint Item6 { get; set; }
        [Column("RequiredItemCount6")] public int ItemCount6 { get; set; }

        public IReadOnlyList<IQuestObjective> ToObjectives() => QuestRequirements.ToObjectives(Entry,
            [new(Object1, ObjectCount1, Text1), new(Object2, ObjectCount2, Text2), new(Object3, ObjectCount3, Text3), new(Object4, ObjectCount4, Text4)],
            [new(Item1, ItemCount1), new(Item2, ItemCount2), new(Item3, ItemCount3), new(Item4, ItemCount4), new(Item5, ItemCount5), new(Item6, ItemCount6)]);
    }
}
