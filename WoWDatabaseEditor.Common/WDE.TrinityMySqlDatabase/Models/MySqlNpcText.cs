using LinqToDB.Mapping;
using WDE.Common.Database;

namespace WDE.TrinityMySqlDatabase.Models
{
    [Table(Name = "npc_text")]
    public class MySqlNpcText : INpcText
    {
        [PrimaryKey]
        [Column(Name = "ID")]
        public uint Id { get; set; }

        public uint BroadcastTextId { get; set; }

        [Column(Name = "text0_0")]
        public string? Text0_0 { get; set; }
        
        [Column(Name = "text0_1")]
        public string? Text0_1 { get; set; }
    }

    /// <summary>Only the broadcast texts are there</summary>
    [Table(Name = "npc_text")]
    public class MySqlNpcTextMaster : INpcText
    {
        [PrimaryKey]
        [Column(Name = "ID")]
        public uint Id { get; set; }

        [Column(Name = "BroadcastTextID0")]
        public uint BroadcastTextId { get; set; }

        public string? Text0_0 => null;
        public string? Text0_1 => null;
    }
}