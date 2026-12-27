using System.Diagnostics.CodeAnalysis;
using System.Linq;
using LinqToDB.Mapping;
using WDE.Common.Database;
using WDE.Common.Utils;

namespace WDE.TrinityMySqlDatabase.Models
{
    [ExcludeFromCodeCoverage]
    public abstract class BaseSqlSmartScriptLine : ISmartScriptLine
    {
        public uint? CreatureEntry => null;
        
        [Column(Name = "entryorguid")]
        [PrimaryKey]
        public int EntryOrGuid { get; set; }

        [Column(Name = "source_type")]
        [PrimaryKey]
        public int ScriptSourceType { get; set; }

        [Column(Name = "id")]
        [PrimaryKey]
        public int Id { get; set; }

        [Column(Name = "link")]
        public int Link { get; set; }

        public abstract SmallReadOnlyList<uint>? Difficulties { get; }

        public virtual string? TargetStringParam { get => null; set { } }
        public virtual string? ActionStringParam { get => null; set { } }

        [Column(Name = "event_type")]
        public int EventType { get; set; }

        [Column(Name = "event_phase_mask")]
        public int EventPhaseMask { get; set; }

        [Column(Name = "event_chance")]
        public int EventChance { get; set; }

        public int TimerId { get; set; }

        [Column(Name = "event_flags")]
        public int EventFlags { get; set; }

        [Column(Name = "event_param1")]
        public long EventParam1 { get; set; }

        [Column(Name = "event_param2")]
        public long EventParam2 { get; set; }

        [Column(Name = "event_param3")]
        public long EventParam3 { get; set; }

        [Column(Name = "event_param4")]
        public long EventParam4 { get; set; }

        public abstract long EventParam5 { get; set; }

        public long EventParam6 => 0;

        public long EventParam7 => 0;

        public long EventParam8 => 0;

        public float EventFloatParam1 { get; set; }
        public float EventFloatParam2 { get; set; }
        public virtual string? EventStringParam { get; set; }

        [Column(Name = "action_type")]
        public int ActionType { get; set; }

        [Column(Name = "action_param1")]
        public long ActionParam1 { get; set; }

        [Column(Name = "action_param2")]
        public long ActionParam2 { get; set; }

        [Column(Name = "action_param3")]
        public long ActionParam3 { get; set; }

        [Column(Name = "action_param4")]
        public long ActionParam4 { get; set; }

        [Column(Name = "action_param5")]
        public long ActionParam5 { get; set; }

        [Column(Name = "action_param6")]
        public long ActionParam6 { get; set; }

        public abstract long ActionParam7 { get; set; }

        public long ActionParam8 => 0;

        public float ActionFloatParam1 { get; set; }
        public float ActionFloatParam2 { get; set; }

        public float SourceO { get; set; }

        [Column(Name = "target_type")]
        public int TargetType { get; set; }

        [Column(Name = "target_param1")]
        public long TargetParam1 { get; set; }

        [Column(Name = "target_param2")]
        public long TargetParam2 { get; set; }

        [Column(Name = "target_param3")]
        public long TargetParam3 { get; set; }

        public abstract long TargetParam4 { get; set; }

        [Column(Name = "target_x")]
        public float TargetX { get; set; }

        [Column(Name = "target_y")]
        public float TargetY { get; set; }

        [Column(Name = "target_z")]
        public float TargetZ { get; set; }

        [Column(Name = "target_o")]
        public float TargetO { get; set; }

        [Column]
        public string Comment { get; set; } = "";

        public BaseSqlSmartScriptLine() { }

        // those are not used on TC
        public int LineId
        {
            get => 0;
            set { }
        }
        
        public int SourceType
        {
            get => 0;
            set { }
        }

        public long SourceParam1
        {
            get => 0;
            set { }
        }

        public long SourceParam2
        {
            get => 0;
            set { }
        }

        public long SourceParam3
        {
            get => 0;
            set { }
        }

        public int SourceConditionId
        {
            get => 0;
            set { }
        }

        public float SourceX { get; set; }
        public float SourceY { get; set; }
        public float SourceZ { get; set; }

        public int TargetConditionId
        {
            get => 0;
            set { }
        }

        public int EventCooldownMin
        {
            get => 0;
            set { }
        }

        public int EventCooldownMax
        {
            get => 0;
            set { }
        }
    }
    
    [Table(Name = "smart_scripts")]
    public class MasterMySqlSmartScriptLine : BaseSqlSmartScriptLine
    {
        [Column(Name = "Difficulties")]
        public string difficulties { get; set; } = "";

        [Column(Name = "action_param7")]
        public override long ActionParam7 { get; set; }

        [Column(Name = "target_param_string")]
        public override string? TargetStringParam { get; set; }

        [Column(Name = "event_param_string")]
        public override string? EventStringParam { get; set; }

        [Column(Name = "action_param_string")]
        public override string? ActionStringParam { get; set; }

        [Column(Name = "event_param5")]
        public override long EventParam5 { get; set; }

        [Column(Name = "target_param4")]
        public override long TargetParam4 { get; set; }

        public override SmallReadOnlyList<uint>? Difficulties
        {
            get
            {
                if (string.IsNullOrWhiteSpace(difficulties))
                    return null;

                return new SmallReadOnlyList<uint>(difficulties.Split(',')
                    .Where(x => uint.TryParse(x, out _))
                    .Select(uint.Parse));
            }
        }
    }
    
    [Table(Name = "smart_scripts")]
    public class MySqlSmartScriptLine : BaseSqlSmartScriptLine
    {
        public override SmallReadOnlyList<uint>? Difficulties => default;

        [Column(Name = "event_param5")]
        public override long EventParam5 { get; set; }

        public override long ActionParam7 { get; set; }
        public override long TargetParam4 { get; set; }
    }

    // Backported TrinityWrath schema: has event_param5 and target_param4 (but no action_param7 nor Difficulties)
    [Table(Name = "smart_scripts")]
    public class WrathMySqlSmartScriptLine : BaseSqlSmartScriptLine
    {
        public override SmallReadOnlyList<uint>? Difficulties => default;

        [Column(Name = "event_param5")]
        public override long EventParam5 { get; set; }

        public override long ActionParam7 { get; set; }

        [Column(Name = "target_param4")]
        public override long TargetParam4 { get; set; }
    }
}