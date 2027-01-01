using WDE.Common.Utils;
using WDE.PacketViewer.Processing.Processors.Utils;
using WDE.PacketViewer.Processing.Processors;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

public class SniffReplay
{
    public Dictionary<UniversalGuid, SniffObject> AllObjects { get; init; } = new();
    /// <summary>The entry of an object: not every guid has it (the pets of old clients, ships), then it is what the object says itself</summary>
    public uint GetEntry(UniversalGuid guid) => guid.Entry != 0 || !AllObjects.TryGetValue(guid, out var obj) ? guid.Entry : obj.Entry;
    /// <summary>The same at a time: a script can turn a creature into another one</summary>
    public uint GetEntry(UniversalGuid guid, long time) => AllObjects.TryGetValue(guid, out var obj) && obj.EntryChanges.GetIndexAt(time) is >= 0 and var last ? obj.EntryChanges.GetEntry(last).Value.Entry : GetEntry(guid);
    /// <summary>Where it ends</summary>
    public long MaxMilliseconds { get; set; }
    /// <summary>Where it begins: later than 0 when only a part of the sniff is replayed. The times stay those of the
    /// whole sniff.</summary>
    public long BeginMilliseconds { get; set; }
    /// <summary>The time of the first packet: the zero of all the milliseconds here</summary>
    public DateTime StartTime { get; set; }
    public UniversalGuid PlayerGuid { get; set; } = default;
    /// <summary>From how far the player saw others, as far as the sniff tells</summary>
    public SniffVisibility Visibility { get; } = new();
    /// <summary>The same for each map alone: an instance is seen further in than the world outside</summary>
    public Dictionary<int, SniffVisibility> VisibilityOfMaps { get; } = new();

    /// <summary>What the sniff tells of how far the player saw on a map; of the whole sniff when it tells too
    /// little of that map.</summary>
    public SniffVisibility GetVisibility(int mapId) =>
        VisibilityOfMaps.TryGetValue(mapId, out var ofMap) && ofMap.Range > 0 ? ofMap : Visibility;
    public TimedValue<List<uint>> Phases { get; init; } = new();
    /// <summary>The maps which the server laid over the map of the player ("terrain swaps"), as they changed</summary>
    public TimedValue<List<uint>> TerrainSwaps { get; init; } = new();
    public TimedValue<int> PacketId { get; init; } = new();
    // the map the player is on over time (SMSG_INIT_WORLD_STATES on every login / map change, the map id of
    // SMSG_UPDATE_OBJECT on newer clients). Empty when the sniff carries neither.
    public TimedValue<int> MapId { get; init; } = new();
    public bool HasMapInfo => MapId.FirstTimestamp.HasValue;
    // what time of the day the server said it is (minutes since midnight), at every login. Empty when the sniff has no login.
    public TimedValue<int> DayTime { get; init; } = new();
    /// <summary>The weather around the player: a row of Weather.dbc, how strong it is (0 - 1) and if it came at once</summary>
    public TimedValue<(uint State, float Intensity, bool Abrupt)> Weather { get; init; } = new();
    private const int MinutesInDay = 24 * 60;
    private const int MillisecondsInMinute = 60 * 1000;

    /// <summary>Minutes since midnight in the game at a time of the sniff, null when the sniff doesn't say.</summary>
    public int? GetDayTimeAt(long time)
    {
        int index = DayTime.GetIndexAt(time);
        if (index < 0)
        {
            if (DayTime.Count == 0)
                return null;
            index = 0; // before the first login: the clock runs back from it
        }
        var (since, minutes) = DayTime.GetEntry(index);
        var now = (minutes + (time - since) / MillisecondsInMinute) % MinutesInDay;
        return (int)(now < 0 ? now + MinutesInDay : now);
    }
    public TimedValue<PlayerUpdate> PlayerUpdates { get; } = new();
    /// <summary>What was said by those who are not among the objects</summary>
    public List<SniffUnseenChat> UnseenChats { get; } = new();
    /// <summary>Sounds, world states, scenes...</summary>
    public TimedValue<SniffWorldEvent> WorldEvents { get; } = new();
    public TimedValue<SmallList<uint>> PlayerAuras { get; } = new();
    // every spell cast of the sniff, ordered by start time
    public List<SniffSpellCast> SpellCasts { get; set; } = new();
    /// <summary>The bar of a vehicle, a pet or somebody controlled as the player had it, null = none</summary>
    public TimedValue<SniffActionBar?> ActionBars { get; } = new();
    /// <summary>What the server told of cooldowns, in the order of time</summary>
    public List<SniffCooldown> Cooldowns { get; } = new();
    // every spell lying on the ground, ordered by start time
    public List<SniffSpellArea> SpellAreas { get; set; } = new();
    // visuals shown on units without a spell, ordered by time
    public List<SniffSpellKit> SpellKits { get; } = new();
    // visuals of spells shown without a cast, ordered by time
    public List<SniffSpellVisual> SpellVisuals { get; } = new();
    /// <summary>Auras which one unit put on another, in the order of their start</summary>
    public List<SniffAuraLink> AuraLinks { get; } = new();
    /// <summary>The spells which were kept up and at whom, in the order of their start</summary>
    public List<SniffChannel> Channels { get; } = new();
    // names of the players the client asked for
    public Dictionary<UniversalGuid, string> PlayerNames { get; } = new();
    /// <summary>Names of the creatures and of the gameobjects (by entry) which the server told the client: the sniff
    /// can be of a world which the database doesn't know</summary>
    public Dictionary<uint, string> CreatureNames { get; } = new();
    public Dictionary<uint, string> GameObjectNames { get; } = new();
    /// <summary>What the server told of the gameobjects (by entry): their kind and the numbers which say how the kind
    /// behaves, e.g. which path a ship follows</summary>
    public Dictionary<uint, (uint Type, int[] Data)> GameObjectData { get; } = new();
    /// <summary>The places of the ships and zeppelins were worked out already: who shows the replay does it once,
    /// with the paths of the client</summary>
    public bool TransportsPlaced { get; set; }
    /// <summary>Titles of the quests which the server told the client (asked for, or shown in a gossip)</summary>
    public Dictionary<uint, string> QuestNames { get; } = new();
    /// <summary>What the quests ask for, of those which the client asked about</summary>
    public Dictionary<uint, SniffQuestObjective[]> QuestObjectives { get; } = new();
    /// <summary>What npcs say when they are talked to, by the id of the text, as far as the server told it</summary>
    public Dictionary<uint, string> NpcTexts { get; } = new();
    /// <summary>Names of what was looted. Not in the sniff: who shows the replay fills them</summary>
    public Dictionary<(int Item, bool IsCurrency), string> LootNames { get; } = new();
    /// <summary>Names of what the player did with a text emote (wave, bow...). Filled as the ones of the loot</summary>
    public Dictionary<uint, string> TextEmoteNames { get; } = new();
    public Dictionary<uint, string> AreaNames { get; } = new();
    /// <summary>Names of the sounds which were played. Filled as the ones of the loot</summary>
    public Dictionary<uint, string> SoundNames { get; } = new();

    // per-guid movement history from the shared WaypointsProcessor (the same segmentation the 2D
    // "sniff paths" exporter uses: combat-filtered Paths -> Segments -> exact spline points + waits).
    // Source of truth for the 3D "show/import sniffed path" feature.
    public Dictionary<UniversalGuid, IWaypointProcessor.UnitMovementState> Movements { get; set; } = new();
    // 0..1 - how much of the guid's movement looks random (high = pointless to import as a path)
    public Dictionary<UniversalGuid, float> MovementRandomness { get; set; } = new();

    public SniffReplay()
    {
        PlayerUpdates.Add(0, default);
        PlayerAuras.Add(0, default);
        ActionBars.Add(0, null);
    }
}