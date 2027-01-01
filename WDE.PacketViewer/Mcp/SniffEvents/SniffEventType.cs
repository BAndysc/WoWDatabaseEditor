using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>What happened in the sniff. In JSON it is written_like_this.</summary>
[JsonConverter(typeof(SniffEventTypeConverter))]
public enum SniffEventType
{
    Chat,
    Emote,
    Sound,
    ObjectSound,
    Music,
    ScenePlay,
    SceneTrigger,
    SceneComplete,
    SceneSkipped,
    SceneCancel,
    Cinematic,
    Movie,
    AnimKitOneshot,
    AnimKitSet,
    SpellVisualKit,
    SpellVisual,
    SpellCastStart,
    SpellCast,
    SpellCastFailed,
    AuraApplied,
    AuraRemoved,
    /// <summary>The creature does not channel the spell any more.</summary>
    ChannelEnd,
    GossipHello,
    GossipMenu,
    GossipSelect,
    VendorList,
    Loot,
    QuestDetails,
    QuestOfferReward,
    QuestAccept,
    QuestObjectivesComplete,
    QuestReward,
    QuestFailed,
    QuestKillCredit,
    /// <summary>The player came to the place which the quest wants (3.x: a credit without an entry).</summary>
    QuestPlaceExplored,
    PlayerUseGameobject,
    PlayerSpellClick,
    PlayerUseItem,
    /// <summary>The player waves, bows... <see cref="SniffEvent.Id"/> is the row of EmotesText.</summary>
    PlayerTextEmote,
    /// <summary>Without what the others of the group get.</summary>
    ItemReceived,
    ExperienceGained,
    LevelUp,
    /// <summary>The player comes to an area for the first time: <see cref="SniffEvent.Id"/>.</summary>
    AreaExplored,
    SpellLearned,
    /// <summary>The server sets the player somewhere else, on this map or on another one: a spell, a script, an area trigger...</summary>
    PlayerTeleported,
    /// <summary>The same with a creature: it is somewhere else at once. <see cref="SniffEvent.From"/> is where it was. Without the ones who get out of a vehicle.</summary>
    Teleported,
    PlayerEnterAreatrigger,
    PlayerLeaveAreatrigger,
    PhaseShift,
    Move,
    MoveRandom,
    Turn,
    Jump,
    VehicleEnter,
    VehicleExit,
    Spawn,
    InRange,
    Despawn,
    OutOfRange,
    Death,
    CombatEnter,
    CombatExit,
    /// <summary>It is flagged as in combat only because of its own spell, e.g. while it eats a corpse: there is no enemy.</summary>
    CombatFlagOfSpell,
    CombatFlagEnd,
    AiReaction,
    GameobjectState,
    GameobjectCustomAnim,
    GameobjectAnimKit,
    /// <summary>It begins to sparkle for the player, or stops: they need it for a quest.</summary>
    GameobjectForQuest,
    QuestMark,
    WorldState,
    Weather,
    NpcFlagsChanged,
    /// <summary>Only the flags which scripts set, see <see cref="SniffEventCollector.ScriptedUnitFlags"/>.</summary>
    UnitFlagsChanged,
    FactionChanged,
    /// <summary>It holds something else in its hands.</summary>
    EquipmentChanged,
    DisplayChanged,
    /// <summary>It is another creature from now on, with the name, the loot and the credits of that one. Its guid keeps the old entry.</summary>
    EntryChanged,
    StandState,
    EmoteState
}

public sealed class SniffEventTypeConverter() : JsonStringEnumConverter<SniffEventType>(JsonNamingPolicy.SnakeCaseLower);

/// <summary>How many events of each type an object has.</summary>
public sealed class SniffEventCounts : Dictionary<SniffEventType, int>
{
    public void Increase(SniffEventType type, int times = 1) => this[type] = this.GetValueOrDefault(type) + times;
}

public static class SniffEventTypes
{
    /// <summary>The name used in the tools, e.g. spell_cast.</summary>
    public static string ToName(this SniffEventType type) => JsonNamingPolicy.SnakeCaseLower.ConvertName(type.ToString());

    public static bool IsQuest(this SniffEventType type) => type is SniffEventType.QuestDetails or SniffEventType.QuestOfferReward or SniffEventType.QuestAccept or
        SniffEventType.QuestObjectivesComplete or SniffEventType.QuestReward or SniffEventType.QuestFailed or SniffEventType.QuestKillCredit or SniffEventType.QuestPlaceExplored or SniffEventType.QuestMark;

    public static bool IsGossip(this SniffEventType type) => type is SniffEventType.GossipHello or SniffEventType.GossipMenu or SniffEventType.GossipSelect;
}
