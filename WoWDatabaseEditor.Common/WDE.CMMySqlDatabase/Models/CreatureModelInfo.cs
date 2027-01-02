using LinqToDB.Mapping;
using WDE.Common.Database;

namespace WDE.CMMySqlDatabase.Models
{
    /// <summary>
    /// Creature System (Model related info)
    /// </summary>
    [Table("creature_model_info")]
    public class CreatureModelInfoWoTLK : ICreatureModelInfo
    {
        [Column("modelid", IsPrimaryKey = true)] public uint DisplayId { get; set; } // mediumint(8) unsigned
        [Column("gender")] public uint Gender { get; set; } // tinyint(3) unsigned

        /// <summary>Newer databases have it in creature_model_data, by the model of the client, and don't tell which display id has which model.</summary>
        [OptionalColumn("bounding_radius")] public float? Radius { get; set; }

        /// <summary>As the radius.</summary>
        [OptionalColumn("combat_reach")] public float? Reach { get; set; }

        public float BoundingRadius => Radius ?? 0;
        public float CombatReach => Reach ?? 0;
        public bool IsSizeKnown => Radius != null && Reach != null;
    }
}
