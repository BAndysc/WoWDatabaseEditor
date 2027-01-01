using System;
using System.Collections.Generic;
using WDE.Common.Database;
using WDE.Common.Types;
using WDE.Module.Attributes;

namespace WDE.Common.CoreVersion
{
    [NonUniqueProvider]
    public interface ICoreVersion
    {
        string Tag { get; }
        string FriendlyName { get; }
        /// <summary>Product name shown in the window title and start page, branded per core
        /// (e.g. "Trinity Database Editor"). Deliberately has no default so a new core
        /// cannot forget to pick its branding.</summary>
        string EditorTitle { get; }
        ImageUri Icon { get; }
        IDatabaseFeatures DatabaseFeatures { get; }
        ISmartScriptFeatures SmartScriptFeatures { get; }
        IConditionFeatures ConditionFeatures { get; }
        IGameVersionFeatures GameVersionFeatures { get; }
        IEventAiFeatures EventAiFeatures { get; }
        bool SupportsRbac => true;
        bool SupportsSpecialCommands => false;
        bool SupportsReverseCommands => false;
        EventScriptType SupportedEventScripts => 0;
        PhasingType PhasingType { get; }
        GameVersion Version { get; }
        bool HideRelatedItems => false;
        // XML namespace of the SOAP executeCommand method exposed by the server's remote console.
        // TrinityCore/AzerothCore use "urn:TC", CMaNGOS uses "urn:MaNGOS".
        string SoapCommandNamespace => "urn:TC";
        LootEditingMode LootEditingMode => LootEditingMode.PerLogicalEntity;
        // todo: this can be moved to settings as a configurable option
        IEnumerable<(DatabaseTable id, bool enabled)> TopBarQuickTableEditors => Array.Empty<(DatabaseTable, bool)>();
    }

    public struct GameVersion
    {
        public GameVersion(int major, int minor, int patch, int build)
        {
            Major = major;
            Minor = minor;
            Patch = patch;
            Build = build;
        }

        public int Major { get; }
        public int Minor { get; }
        public int Patch { get; }
        public int Build { get; }
    }

    public enum PhasingType
    {
        NoPhasing,
        PhaseMasks,
        PhaseIds,
        Both
    }

    public enum LootEditingMode
    {
        /// <summary>
        /// in the loot editor, you edit a specific LootId from *_loot_template. I.e. creature X can have loot id Y,
        /// but if you want to edit loot Y, you need to put this loot id
        /// </summary>
        PerDatabaseTable,
        
        /// <summary>
        /// in the loot editor, you edit loot for a specific entity, i.e. for a specific creature.
        /// I.e. you open the loot editor for a creature X and it will automatically load appropriate loot id 
        /// </summary>
        PerLogicalEntity
    }
    
    public interface IGameVersionFeatures
    {
        CharacterRaces AllRaces { get; }
        CharacterClasses AllClasses { get; }
    }

    public interface IConditionFeatures
    {
        string ConditionsFile { get; }
        string ConditionGroupsFile { get; }
        string ConditionSourcesFile { get; }
        bool HasConditionStringValue => false;
    }

    [Flags]
    public enum WaypointTables
    {
        WaypointData = 1,  // waypoint_data or waypoint_path
        SmartScriptWaypoint = 2, // waypoints
        ScriptWaypoint = 4, // script_waypoint
        MangosWaypointPath = 8, // waypoint_path
        MangosCreatureMovement = 16, // creature_movement (keyed by creature guid)
        MangosCreatureMovementTemplate = 32 // creature_movement_template (keyed by entry + pathId)
    }
    
    /// <param name="Table">which has the flags of quests</param>
    /// <param name="Column">of the flags</param>
    /// <param name="Mask">any of them: the quest is only complete when something tells so, e.g. a script or an area trigger</param>
    public readonly record struct QuestEventFlags(string Table, string Column, uint Mask);

    public interface IDatabaseFeatures
    {
        QuestEventFlags QuestEventFlags { get; }
        ISet<Type> UnsupportedTables { get; }
        bool AlternativeTrinityDatabase { get; }
        // false when the database mixes InnoDB and MyISAM tables (cmangos), so a single
        // transaction can't cover updates to both engines
        bool SupportsTransactions { get; }
        bool HasAiEntry => false;
        WaypointTables SupportedWaypoints { get; }
        bool SpawnGroupTemplateHasType { get; }
    }

    public interface IEventAiFeatures
    {
        string? ActionsPath => null;
        string? EventsPath => null;
        string? EventGroupPath => null;
        string? ActionGroupPath => null;
        bool IsSupported => false;
    }

    /// <param name="Table">of the paths which smart scripts start</param>
    /// <param name="PointColumn">the number of the point in its path</param>
    public readonly record struct PathPointsTable(string Table, string PointColumn);

    public interface ISmartScriptFeatures
    {
        ISet<SmartScriptType> SupportedTypes { get; }
        bool SupportsCreatingTimedEventsInsideTimedEvents => false;
        bool ProposeSmartScriptOnMainPage => true;
        bool SupportsConditionTargetVictim => false;
        string CreatureSmartAiName => "SmartAI";
        string GameObjectSmartAiName => "SmartGameObjectAI";
        bool DifficultyInSeparateColumn => false;
        /// <summary>the core skips rows where a yes/no parameter is neither 0 nor 1</summary>
        bool SkipsInvalidBooleans => false;
        /// <summary>where the core looks for the paths which scripts start</summary>
        WaypointTables PathTable => WaypointTables.WaypointData;
        PathPointsTable PathPoints => new("waypoint_data", "point");
        /// <summary>targets like "closest creature" look around the player in scripts of area triggers, which have no object of their own</summary>
        bool AreaTriggersSearchAroundPlayer => true;
        /// <summary>what events of paths and movements take for "any point"</summary>
        long AnyPathPoint => 0;

        string? ForceLoadTag => null;
        DatabaseTable TableName { get; }

        string? ActionsPath => null;
        string? EventsPath => null;
        string? TargetsPath => null;
        string? ActionGroupPath => null;
        string? EventGroupPath => null;
        string? TargetGroupPath => null;
    }
}