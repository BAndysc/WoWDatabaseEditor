using System;
using System.Collections.Generic;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Types;
using WDE.Module.Attributes;

namespace WDE.Trinity
{
    [AutoRegister]
    [SingleInstance]
    public class TrinityMasterVersion : ICoreVersion, IDatabaseFeatures, ISmartScriptFeatures, IConditionFeatures, IGameVersionFeatures, IEventAiFeatures
    {
        public string Tag => "TrinityMaster";
        public string FriendlyName => "TrinityCore Master (Retail)";
        public string EditorTitle => "Trinity Database Editor";
        public ImageUri Icon { get; } = new ImageUri("Icons/core_tc.png");
        public ISmartScriptFeatures SmartScriptFeatures => this;
        public IConditionFeatures ConditionFeatures => this;
        public IGameVersionFeatures GameVersionFeatures => this;
        public IDatabaseFeatures DatabaseFeatures => this;
        public IEventAiFeatures EventAiFeatures => this;
        public PhasingType PhasingType => PhasingType.PhaseIds; 
        public GameVersion Version { get; } = new(11, 0, 2, 56263);

        public ISet<Type> UnsupportedTables { get; } = new HashSet<Type>() {typeof(INpcText), typeof(ICreatureClassLevelStat), typeof(IBroadcastText)};
        public bool AlternativeTrinityDatabase => false;
        public QuestEventFlags QuestEventFlags => new("quest_template", "Flags", 0x2 | 0x4);
        public bool SupportsTransactions => true;
        public WaypointTables SupportedWaypoints => WaypointTables.WaypointData;
        public bool SpawnGroupTemplateHasType => false;

        public bool SkipsInvalidBooleans => true;
        public long AnyPathPoint => uint.MaxValue;
        public PathPointsTable PathPoints => new("waypoint_path_node", "NodeId");
        public ISet<SmartScriptType> SupportedTypes { get; } = new HashSet<SmartScriptType>
        {
            SmartScriptType.Creature,
            SmartScriptType.GameObject,
            SmartScriptType.Quest,
            SmartScriptType.AreaTrigger,
            SmartScriptType.TimedActionList,
            SmartScriptType.AreaTriggerEntity,
            SmartScriptType.AreaTriggerEntityServerSide,
            SmartScriptType.Scene,
            SmartScriptType.Event
        };

        public DatabaseTable TableName => DatabaseTable.WorldTable("smart_scripts");
        public bool DifficultyInSeparateColumn => true;
        public string ConditionsFile => "SmartData/conditions.json";
        public string ConditionGroupsFile => "SmartData/conditions_groups.json";
        public string ConditionSourcesFile => "SmartData/condition_sources.json";
        public bool HasConditionStringValue => true;
        public CharacterRaces AllRaces => CharacterRaces.AllDragonflight;
        public CharacterClasses AllClasses => CharacterClasses.AllDragonflight;
        public EventScriptType SupportedEventScripts => EventScriptType.Event | EventScriptType.Waypoint | EventScriptType.Spell;
    }
}