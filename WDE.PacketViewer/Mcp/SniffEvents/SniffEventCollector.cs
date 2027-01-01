using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.DBC;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Processing.Processors.Utils;
using WDE.PacketViewer.Processing.Runners;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>
/// Collects what happens in a sniff as structured events (one per chat line, spell cast, aura change, path,
/// spawn/despawn, gossip, quest step...) and an index of the objects seen - the data the story teller narrates,
/// but queryable: the MCP sniff_* tools filter and page it instead of reading thousands of text lines.
/// Runs over ALL packets of the sniff once (two-step: the waypoint/chat helpers need the whole sniff).
/// </summary>
[AutoRegister]
public unsafe partial class SniffEventCollector : CompoundProcessor<bool, IWaypointProcessor, IChatEmoteSoundProcessor, IRandomMovementDetector,
IDespawnDetector, ISpellCastProcessor>
{
    private const int SpellRideVehicleHardcoded = 46598;

    private readonly IMapAreaStore maps;
    private readonly IWaypointProcessor waypointProcessor;
    private readonly IChatEmoteSoundProcessor chatProcessor;
    private readonly IRandomMovementDetector randomMovementDetector;
    private readonly IDespawnDetector despawnDetector;
    private readonly ISpellCastProcessor spellCastProcessor;
    private readonly IAuraSlotTracker auraSlotTracker;
    private readonly IUpdateObjectFollower updateObjectFollower;
    private readonly IPlayerGuidFollower playerGuidFollower;
    private readonly IUnitPositionFollower positionFollower;

    private DateTime? startTime;
    private int currentMap = -1;

    // where the client said the player is the last time: how far from it others are when they come into its
    // range says how far it sees
    private System.Numerics.Vector3 playerAt;
    private DateTime playerAtTime;
    private const double FreshPlaceMs = 700;
    /// <summary>From how far the player saw others, on each map (-1 = a map which was not told)</summary>
    public Dictionary<int, Processing.Processors.Utils.SniffVisibility> VisibilityOfMaps { get; } = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientMove packet)
    {
        playerAt = new System.Numerics.Vector3(packet.Position.X, packet.Position.Y, packet.Position.Z);
        playerAtTime = basePacket.Time.ToDateTime();
        if (startTime != null)
            PlayerTrack.Add(TimeOf(playerAtTime), new Extraction.Verification.ScenePosition(playerAt.X, playerAt.Y, playerAt.Z), currentMap >= 0 ? currentMap : null);
        return base.Process(in basePacket, in packet);
    }

    public List<SniffEvent> Events { get; } = new();

    public PlayerTrack PlayerTrack { get; } = new();

    /// <summary>A moment of the sniff in the time of the events.</summary>
    public long TimeOf(DateTime time) => (long)(time - startTime.GetValueOrDefault()).TotalMilliseconds;

    /// <summary>The events of each object, by its guid.</summary>
    public ILookup<string, SniffEvent> EventsByGuid => field ??= Events.Where(e => e.Guid != null).ToLookup(e => e.Guid!);

    private ILookup<uint, SniffEvent> EventsOfCreatures => field ??= Events.Where(e => e is { IsOfCreature: true, Entry: not null }).ToLookup(e => e.Entry!.Value);

    /// <param name="entry">of creatures</param>
    public EventsOfEntry EventsOf(uint entry) => new(Events, EventsOfCreatures[entry]);
    public Dictionary<UniversalGuid, SniffObjectInfo> Objects { get; } = new();

    /// <summary>Who was hit by a spell before the client knew it, or without that at all: only the guid tells what it is.</summary>
    public Dictionary<string, UniversalGuid> HitOutOfSight { get; } = [];

    /// <summary>To what creatures turned though the client did not know it then: it can be invisible.</summary>
    public Dictionary<string, UniversalGuid> FacedOutOfSight { get; } = [];

    /// <summary>The objects and creatures to which others go.</summary>
    public Extraction.Movement.SeenVisits Visits => field ??= new Extraction.Movement.SeenVisits(EventsByGuid, ObjectsByGuid(), FacedOutOfSight);

    /// <summary>By the guids of the events.</summary>
    public IReadOnlyDictionary<string, SniffObjectInfo> ObjectsByGuid()
    {
        var objects = new Dictionary<string, SniffObjectInfo>(Objects.Count);
        foreach (var info in Objects.Values)
            objects.TryAdd(info.Guid, info);
        return objects;
    }
    public UniversalGuid? PlayerGuid => playerGuidFollower.PlayerGuid;
    /// <summary>The zones and areas the player was in (the area of the world states packet), in order.</summary>
    public List<AreaChange> Areas { get; } = new();
    /// <summary>The names which the server told in the sniff, for entries the database doesn't have.</summary>
    public Dictionary<uint, string> CreatureNames { get; } = new();
    public Dictionary<uint, string> GameObjectNames { get; } = new();
    public Dictionary<uint, string> QuestNames { get; } = new();
    public IWaypointProcessor Waypoints => waypointProcessor;
    public IRandomMovementDetector RandomMovement => randomMovementDetector;

    public SniffEventCollector(IWaypointProcessor waypointProcessor,
        IChatEmoteSoundProcessor chatProcessor,
        IRandomMovementDetector randomMovementDetector,
        IDespawnDetector despawnDetector,
        ISpellCastProcessor spellCastProcessor,
        IAuraSlotTracker auraSlotTracker,
        IUpdateObjectFollower updateObjectFollower,
        IPlayerGuidFollower playerGuidFollower,
        IUnitPositionFollower positionFollower,
        IMapAreaStore maps)
        : base(waypointProcessor, chatProcessor, randomMovementDetector, despawnDetector, spellCastProcessor)
    {
        this.maps = maps;
        this.waypointProcessor = waypointProcessor;
        this.chatProcessor = chatProcessor;
        this.randomMovementDetector = randomMovementDetector;
        this.despawnDetector = despawnDetector;
        this.spellCastProcessor = spellCastProcessor;
        this.auraSlotTracker = auraSlotTracker;
        this.updateObjectFollower = updateObjectFollower;
        this.playerGuidFollower = playerGuidFollower;
        this.positionFollower = positionFollower;
    }

    private long gameBuild;

    /// <summary>The major version of the client, 0 = not known.</summary>
    public uint ClientMajorVersion { get; set; }

    public override void Initialize(ulong gameBuild)
    {
        this.gameBuild = (long)gameBuild;
        base.Initialize(gameBuild);
        auraSlotTracker.Initialize(gameBuild);
        updateObjectFollower.Initialize(gameBuild);
        playerGuidFollower.Initialize(gameBuild);
        positionFollower.Initialize(gameBuild);
    }

    public override bool Process(ref readonly PacketHolder packet)
    {
        // the time of the first packet, as in the replay: the first event can come seconds later
        startTime ??= packet.BaseData.Time.ToDateTime();
        playerGuidFollower.Process(in packet);
        if (packet.KindCase == PacketHolder.KindOneofCase.None)
            TakeRequest(in packet.BaseData);
        // (its state is the one of the moment: after the first pass it would know only the end of the sniff)
        auraSlotTracker.Process(in packet);
        positionFollower.Process(in packet);
        var ret = base.Process(in packet);
        updateObjectFollower.Process(in packet);
        return ret;
    }

    // ---- helpers ------------------------------------------------------------------------------

    private SniffEvent Add(PacketBase basePacket, SniffEventType type, UniversalGuid? guid)
    {
        var time = basePacket.Time.ToDateTime();
        var e = new SniffEvent
        {
            Packet = basePacket.Number,
            TimeMs = (long)(time - startTime!.Value).TotalMilliseconds,
            Type = type
        };
        if (guid is { } g && !g.IsEmpty())
        {
            var info = GetObject(g, basePacket);
            e.Guid = info.Guid;
            e.Entry = info.Entry != 0 ? info.Entry : null;
            e.ObjectType = info.ObjectType;
            info.LastPacket = basePacket.Number;
            info.EventCounts.Increase(type);
        }
        if (currentMap >= 0)
            e.Map = currentMap;
        Events.Add(e);
        return e;
    }

    private SniffObjectInfo GetObject(UniversalGuid guid, PacketBase basePacket)
    {
        if (!Objects.TryGetValue(guid, out var info))
        {
            info = new SniffObjectInfo
            {
                Guid = guid.ToHexString(),
                Entry = guid.Entry,
                ObjectType = guid.Type,
                FirstPacket = basePacket.Number,
                LastPacket = basePacket.Number,
                Map = currentMap >= 0 ? currentMap : null
            };
            Objects[guid] = info;
        }
        return info;
    }

    /// <summary>Not events: there are too many of them.</summary>
    public MeleeLog Melee { get; } = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketAttackerStateUpdate packet)
    {
        if (Objects.TryGetValue(packet.Attacker, out var attacker) && Objects.TryGetValue(packet.Victim, out var victim) && startTime is { } start)
            Melee.Add(attacker.Guid, victim.Guid, (long)(basePacket.Time.ToDateTime() - start).TotalMilliseconds);
        return base.Process(in basePacket, in packet);
    }

    /// <summary>Adds the event with the distance to the player.</summary>
    private SniffEvent AddWithDistance(PacketBase basePacket, SniffEventType type, UniversalGuid guid)
    {
        var time = basePacket.Time.ToDateTime();
        var e = Add(basePacket, type, guid);
        if (playerAtTime != default && positionFollower.GetPosition(guid, time) is { } at)
            e.YardsToPlayer = MathF.Round(System.Numerics.Vector3.Distance(playerAt, new System.Numerics.Vector3(at.X, at.Y, at.Z)), 1);
        return e;
    }

    private static string? Guid(UniversalGuid g) => g.IsEmpty() ? null : g.ToHexString();

    private static float[] Vec(Vec3 v) => new[] { v.X, v.Y, v.Z };

    // ---- map ----------------------------------------------------------------------------------

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketInitWorldStates packet)
    {
        currentMap = packet.MapId;
        Areas.Add(new AreaChange(basePacket.Number, TimeOf(basePacket.Time.ToDateTime()), packet.MapId, packet.ZoneId, packet.AreaId));
        foreach (ref readonly var state in packet.WorldStates.AsSpan())
            worldStates[state.Id] = state.Value;
        return base.Process(in basePacket, in packet);
    }

    // the values the player has, and how many times each one changed
    private readonly Dictionary<int, int> worldStates = new();
    private readonly Dictionary<int, uint> worldStateChanges = new();
    private const int MaxChangesOfWorldState = 20;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketUpdateWorldState packet)
    {
        int id = packet.WorldState.Id, value = packet.WorldState.Value;
        int? before = worldStates.TryGetValue(id, out var known) ? known : null;
        worldStates[id] = value;
        // the server repeats them; the ones which change all the time are clocks
        if (before == value || worldStateChanges.GetValueOrDefault(id) >= MaxChangesOfWorldState)
            return base.Process(in basePacket, in packet);
        var e = Add(basePacket, SniffEventType.WorldState, null);
        e.Id = (uint)id;
        e.OldValue = before;
        e.Value = value;
        if ((worldStateChanges[id] = worldStateChanges.GetValueOrDefault(id) + 1) == MaxChangesOfWorldState)
            e.Text = "changes all the time, its later changes are left out";
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketWeather packet)
    {
        var e = Add(basePacket, SniffEventType.Weather, null);
        e.Id = (uint)packet.State;
        e.Value = Math.Round(packet.Intensity, 3);
        return base.Process(in basePacket, in packet);
    }
}
