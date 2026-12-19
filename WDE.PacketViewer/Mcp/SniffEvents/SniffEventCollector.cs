using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Processing;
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
/// Runs over ALL packets of the sniff once (two-step: the waypoint/chat/aura helpers need the whole sniff).
/// </summary>
[AutoRegister]
public unsafe class SniffEventCollector : CompoundProcessor<bool, IWaypointProcessor, IChatEmoteSoundProcessor, IRandomMovementDetector, IDespawnDetector, ISpellCastProcessor, IAuraSlotTracker>
{
    private const int SpellRideVehicleHardcoded = 46598;

    private readonly IWaypointProcessor waypointProcessor;
    private readonly IChatEmoteSoundProcessor chatProcessor;
    private readonly IRandomMovementDetector randomMovementDetector;
    private readonly IDespawnDetector despawnDetector;
    private readonly ISpellCastProcessor spellCastProcessor;
    private readonly IAuraSlotTracker auraSlotTracker;
    private readonly IUpdateObjectFollower updateObjectFollower;
    private readonly IPlayerGuidFollower playerGuidFollower;

    private DateTime? startTime;
    private int currentMap = -1;

    public List<SniffEvent> Events { get; } = new();
    public Dictionary<UniversalGuid, SniffObjectInfo> Objects { get; } = new();
    public UniversalGuid? PlayerGuid => playerGuidFollower.PlayerGuid;
    public IWaypointProcessor Waypoints => waypointProcessor;
    public IRandomMovementDetector RandomMovement => randomMovementDetector;

    public SniffEventCollector(IWaypointProcessor waypointProcessor,
        IChatEmoteSoundProcessor chatProcessor,
        IRandomMovementDetector randomMovementDetector,
        IDespawnDetector despawnDetector,
        ISpellCastProcessor spellCastProcessor,
        IAuraSlotTracker auraSlotTracker,
        IUpdateObjectFollower updateObjectFollower,
        IPlayerGuidFollower playerGuidFollower)
        : base(waypointProcessor, chatProcessor, randomMovementDetector, despawnDetector, spellCastProcessor, auraSlotTracker)
    {
        this.waypointProcessor = waypointProcessor;
        this.chatProcessor = chatProcessor;
        this.randomMovementDetector = randomMovementDetector;
        this.despawnDetector = despawnDetector;
        this.spellCastProcessor = spellCastProcessor;
        this.auraSlotTracker = auraSlotTracker;
        this.updateObjectFollower = updateObjectFollower;
        this.playerGuidFollower = playerGuidFollower;
    }

    public override void Initialize(ulong gameBuild)
    {
        base.Initialize(gameBuild);
        updateObjectFollower.Initialize(gameBuild);
        playerGuidFollower.Initialize(gameBuild);
    }

    public override bool Process(ref readonly PacketHolder packet)
    {
        playerGuidFollower.Process(in packet);
        var ret = base.Process(in packet);
        updateObjectFollower.Process(in packet);
        return ret;
    }

    // ---- helpers ------------------------------------------------------------------------------

    private SniffEvent Add(PacketBase basePacket, string type, UniversalGuid? guid)
    {
        var time = basePacket.Time.ToDateTime();
        startTime ??= time;
        var e = new SniffEvent
        {
            Packet = basePacket.Number,
            TimeMs = (long)(time - startTime.Value).TotalMilliseconds,
            Type = type
        };
        if (guid is { } g && !g.IsEmpty())
        {
            e.Guid = g.ToHexString();
            e.Entry = g.Entry != 0 ? g.Entry : null;
            e.ObjectType = g.Type.ToString();
            var info = GetObject(g, basePacket);
            info.LastPacket = basePacket.Number;
            info.EventCounts[type] = info.EventCounts.TryGetValue(type, out var c) ? c + 1 : 1;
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
                ObjectType = guid.Type.ToString(),
                FirstPacket = basePacket.Number,
                LastPacket = basePacket.Number,
                Map = currentMap >= 0 ? currentMap : null
            };
            Objects[guid] = info;
        }
        return info;
    }

    private static string? Guid(UniversalGuid g) => g.IsEmpty() ? null : g.ToHexString();

    private static float[] Vec(Vec3 v) => new[] { v.X, v.Y, v.Z };

    // ---- map ----------------------------------------------------------------------------------

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketInitWorldStates packet)
    {
        currentMap = packet.MapId;
        return base.Process(in basePacket, in packet);
    }

    // ---- chat / emotes ------------------------------------------------------------------------

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketChat packet)
    {
        var e = Add(basePacket, "chat", packet.Sender);
        e.Text = chatProcessor.GetTextForChar(basePacket);
        e.ChatType = packet.Type;
        e.Emote = chatProcessor.GetEmoteForChat(basePacket);
        e.Sound = chatProcessor.GetSoundForChat(basePacket);
        e.Target = Guid(packet.Target);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketEmote packet)
    {
        if (chatProcessor.IsEmoteForChat(basePacket))
            return false;
        var e = Add(basePacket, "emote", packet.Sender);
        e.Emote = packet.Emote;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlaySound packet)
    {
        if (chatProcessor.IsSoundForChat(basePacket))
            return false;
        var e = Add(basePacket, "sound", packet.Source);
        e.Sound = packet.Sound;
        return base.Process(in basePacket, in packet);
    }

    // ---- auras / spells -----------------------------------------------------------------------

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketAuraUpdate packet)
    {
        foreach (ref readonly var update in packet.Updates.AsSpan())
        {
            if (update.Remove)
            {
                var spellId = auraSlotTracker.GetSpellForAuraSlot(packet.Unit, update.Slot);
                if (spellId.HasValue)
                    Add(basePacket, "aura_removed", packet.Unit).Spell = spellId.Value;
            }
            else
                Add(basePacket, "aura_applied", packet.Unit).Spell = update.Spell;
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellStart packet)
    {
        if (packet.Data == null || packet.Data->Spell == SpellRideVehicleHardcoded)
            return false;
        UniversalGuid? castGuid = packet.Data->IdKindCase == PacketSpellData.IdKindOneofCase.CastGuid ? packet.Data->CastGuid : null;
        // instant casts come as start + go in the same moment: only the go is reported
        if (spellCastProcessor.HasFinishedCastingAt(castGuid, basePacket))
            return false;
        var e = Add(basePacket, spellCastProcessor.HasFailedCastingAt(castGuid, basePacket) ? "spell_cast_failed" : "spell_cast_start", packet.Data->Caster);
        e.Spell = packet.Data->Spell;
        e.Target = Guid(packet.Data->TargetUnit);
        e.CastTimeMs = packet.Data->CastTime;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellGo packet)
    {
        if (packet.Data == null || packet.Data->Spell == SpellRideVehicleHardcoded)
            return false;
        var e = Add(basePacket, "spell_cast", packet.Data->Caster);
        e.Spell = packet.Data->Spell;
        if (packet.Data->HitTargets.Count > 0)
        {
            e.Targets = new List<string>();
            foreach (ref readonly var guid in packet.Data->HitTargets.AsSpan())
                e.Targets.Add(guid.ToHexString());
        }
        e.Target = Guid(packet.Data->TargetUnit);
        if (packet.Data->DstLocation != null)
            e.Position = Vec(*packet.Data->DstLocation);
        return base.Process(in basePacket, in packet);
    }

    // ---- gossip / quests / interactions ---------------------------------------------------------

    private readonly Dictionary<uint, Dictionary<uint, string>> gossipOptions = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGossipHello packet)
    {
        Add(basePacket, "gossip_hello", packet.GossipSource);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGossipMessage packet)
    {
        var options = new Dictionary<uint, string>();
        foreach (ref readonly var option in packet.Options.AsSpan())
            options[option.OptionIndex] = option.Text.ToString() ?? "";
        gossipOptions[packet.MenuId] = options;
        var e = Add(basePacket, "gossip_menu", packet.GossipSource);
        e.Id = packet.MenuId;
        e.TextId = packet.TextId;
        e.Options = options.Select(o => $"{o.Key}: {o.Value}").ToList();
        if (packet.Quests.Count > 0)
            e.Quests = packet.Quests.AsSpan().ToArray().Select(q => q.QuestId).ToList();
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGossipSelect packet)
    {
        var e = Add(basePacket, "gossip_select", packet.GossipUnit);
        e.Id = packet.MenuId;
        e.OptionId = packet.OptionId;
        if (gossipOptions.TryGetValue(packet.MenuId, out var options) && options.TryGetValue(packet.OptionId, out var text))
            e.Text = text;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverAcceptQuest packet)
    {
        Add(basePacket, "quest_accept", packet.QuestGiver).Quest = packet.QuestId;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestComplete packet)
    {
        Add(basePacket, "quest_objectives_complete", null).Quest = packet.QuestId;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverQuestComplete packet)
    {
        Add(basePacket, "quest_reward", null).Quest = packet.QuestId;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestFailed packet)
    {
        Add(basePacket, "quest_failed", null).Quest = packet.QuestId;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestAddKillCredit packet)
    {
        UniversalGuid? victim = packet.Victim != null ? *packet.Victim : null;
        var e = Add(basePacket, "quest_kill_credit", victim);
        e.Quest = packet.QuestId;
        e.Id = packet.KillCredit;
        e.Count = packet.Count;
        e.Required = packet.RequiredCount;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientUseGameObject packet)
    {
        Add(basePacket, "player_use_gameobject", packet.GameObject);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellClick packet)
    {
        Add(basePacket, "player_spell_click", packet.Target);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientUseItem packet)
    {
        Add(basePacket, "player_use_item", null).Spell = packet.SpellId;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientAreaTrigger packet)
    {
        var e = Add(basePacket, packet.Enter ? "player_enter_areatrigger" : "player_leave_areatrigger", null);
        e.Id = packet.AreaTrigger;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPhaseShift packet)
    {
        var e = Add(basePacket, "phase_shift", null);
        e.Phases = packet.Phases.AsSpan().ToArray().ToList();
        return base.Process(in basePacket, in packet);
    }

    // ---- movement ----------------------------------------------------------------------------

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketMonsterMove packet)
    {
        if (packet.Flags.HasFlagFast(UniversalSplineFlag.TransportEnter))
        {
            var e = Add(basePacket, packet.TransportGuid.IsEmpty() ? "vehicle_exit" : "vehicle_enter", packet.Mover);
            e.Target = Guid(packet.TransportGuid);
            e.Id = (uint)packet.VehicleSeat;
            return base.Process(in basePacket, in packet);
        }
        if (packet.Flags.HasFlagFast(UniversalSplineFlag.Parabolic) && packet.Points.Count == 1 && packet.PackedPoints.Count == 0)
        {
            Add(basePacket, "jump", packet.Mover).Position = Vec(packet.Points[0]);
            return base.Process(in basePacket, in packet);
        }
        if (packet.Points.Count == 0)
            return base.Process(in basePacket, in packet);

        bool random = randomMovementDetector.RandomMovementPacketRatio(packet.Mover) > 0.65f;
        if (!waypointProcessor.State.TryGetValue(packet.Mover, out var state))
            return base.Process(in basePacket, in packet);
        var number = basePacket.Number;
        var path = state.Paths.FirstOrDefault(p => p.FirstPacketNumber == number);
        if (path == null)
            return base.Process(in basePacket, in packet);

        var move = Add(basePacket, random ? "move_random" : "move", packet.Mover);
        move.DurationMs = path.TotalMoveTime;
        var points = new List<float[]>();
        foreach (var segment in path.Segments)
            foreach (var p in segment.Waypoints)
                points.Add(Vec(p));
        if (points.Count > 0)
        {
            move.Position = points[^1];
            if (!random)
                move.Points = points;
        }
        move.Waits = path.Segments.Where(s => s.Wait.HasValue).Select(s => (uint)s.Wait!.Value.TotalMilliseconds).ToList() is { Count: > 0 } waits ? waits : null;
        return base.Process(in basePacket, in packet);
    }

    // ---- spawns / despawns / deaths / combat -----------------------------------------------------

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketUpdateObject packet)
    {
        if (packet.MapId != 0)
            currentMap = (int)packet.MapId;

        foreach (ref readonly var destroyed in packet.Destroyed.AsSpan())
        {
            if (destroyed.Guid.Type is UniversalHighGuid.Item or UniversalHighGuid.DynamicObject or UniversalHighGuid.Transport)
                continue;
            Add(basePacket, "despawn", destroyed.Guid);
            GetObject(destroyed.Guid, basePacket).DespawnPacket = basePacket.Number;
        }

        foreach (ref readonly var outOfRange in packet.OutOfRange.AsSpan())
        {
            if (outOfRange.Guid.Type is UniversalHighGuid.Item or UniversalHighGuid.DynamicObject or UniversalHighGuid.Transport)
                continue;
            Add(basePacket, "out_of_range", outOfRange.Guid);
        }

        foreach (ref readonly var created in packet.Created.AsSpan())
        {
            if (created.Guid.Type is UniversalHighGuid.Item or UniversalHighGuid.DynamicObject or UniversalHighGuid.Transport)
                continue;
            bool spawned = created.CreateType != CreateObjectType.InRange;
            var e = Add(basePacket, spawned ? "spawn" : "in_range", created.Guid);
            Vec3? pos = created.Movement != null ? created.Movement->Position : created.Stationary != null ? created.Stationary->Position : null;
            float? o = created.Movement != null ? created.Movement->Orientation : created.Stationary != null ? created.Stationary->Orientation : null;
            if (pos.HasValue)
                e.Position = Vec(pos.Value);
            e.Orientation = o;
            var despawnIn = despawnDetector.GetSpawnLength(created.Guid, basePacket.Number);
            if (despawnIn.HasValue)
                e.DurationMs = (uint)Math.Max(0, despawnIn.Value.TotalMilliseconds);

            var info = GetObject(created.Guid, basePacket);
            info.Spawned |= spawned;
            if (info.FirstPosition == null && pos.HasValue)
            {
                info.FirstPosition = Vec(pos.Value);
                info.FirstOrientation = o;
            }
            info.Map ??= currentMap >= 0 ? currentMap : null;
            if (created.Values.TryGetInt("UNIT_FIELD_FACTIONTEMPLATE", out var faction))
                info.Faction = faction;
            if (created.Values.TryGetInt("UNIT_NPC_FLAGS", out var npcFlags))
                info.NpcFlags = npcFlags;
            if (created.Values.TryGetInt("UNIT_FIELD_DISPLAYID", out var display))
                info.DisplayId = display;
        }

        foreach (ref readonly var updated in packet.Updated.AsSpan())
        {
            if (updated.Guid.Type is UniversalHighGuid.Item or UniversalHighGuid.DynamicObject)
                continue;
            if (updated.Values.TryGetInt("UNIT_FIELD_HEALTH", out var hp) && hp == 0 &&
                (updateObjectFollower.GetInt(updated.Guid, "UNIT_FIELD_HEALTH") ?? 1) != 0)
                Add(basePacket, "death", updated.Guid);

            if (updated.Values.TryGetInt("UNIT_FIELD_FLAGS", out var unitFlags))
            {
                updateObjectFollower.TryGetIntOrDefault(updated.Guid, "UNIT_FIELD_FLAGS", out long old);
                var inCombat = (unitFlags & (long)GameDefines.UnitFlags.InCombat) > 0;
                var wasInCombat = (old & (long)GameDefines.UnitFlags.InCombat) > 0;
                if (wasInCombat && !inCombat)
                    Add(basePacket, "combat_exit", updated.Guid);
                else if (!wasInCombat && inCombat)
                    Add(basePacket, "combat_enter", updated.Guid);
            }

            if (updated.Values.TryGetInt("UNIT_NPC_FLAGS", out var newNpcFlags) &&
                (updateObjectFollower.GetInt(updated.Guid, "UNIT_NPC_FLAGS") ?? -1) != newNpcFlags)
                Add(basePacket, "npc_flags_changed", updated.Guid).Id = (uint)newNpcFlags;

            if (updated.Values.TryGetInt("UNIT_FIELD_FACTIONTEMPLATE", out var newFaction) &&
                (updateObjectFollower.GetInt(updated.Guid, "UNIT_FIELD_FACTIONTEMPLATE") ?? -1) != newFaction)
                Add(basePacket, "faction_changed", updated.Guid).Id = (uint)newFaction;

            if (updated.Values.TryGetInt("UNIT_FIELD_DISPLAYID", out var newDisplay) &&
                (updateObjectFollower.GetInt(updated.Guid, "UNIT_FIELD_DISPLAYID") ?? -1) != newDisplay)
                Add(basePacket, "display_changed", updated.Guid).Id = (uint)newDisplay;
        }
        return base.Process(in basePacket, in packet);
    }
}

/// <summary>One thing that happened in the sniff. Only the fields that matter for the event type are set.</summary>
public sealed class SniffEvent
{
    public int Packet { get; set; }
    public long TimeMs { get; set; }
    public string Type { get; set; } = "";
    public int? Map { get; set; }
    public string? Guid { get; set; }
    public uint? Entry { get; set; }
    public string? ObjectType { get; set; }
    public string? Text { get; set; }
    public int? ChatType { get; set; }
    public int? Emote { get; set; }
    public uint? Sound { get; set; }
    public uint? Spell { get; set; }
    public uint? CastTimeMs { get; set; }
    public string? Target { get; set; }
    public List<string>? Targets { get; set; }
    public float[]? Position { get; set; }
    public float? Orientation { get; set; }
    public List<float[]>? Points { get; set; }
    public List<uint>? Waits { get; set; }
    public uint? DurationMs { get; set; }
    public uint? Quest { get; set; }
    public List<uint>? Quests { get; set; }
    public uint? Id { get; set; }
    public uint? TextId { get; set; }
    public uint? OptionId { get; set; }
    public List<string>? Options { get; set; }
    public uint? Count { get; set; }
    public uint? Required { get; set; }
    public List<uint>? Phases { get; set; }
}

public sealed class SniffObjectInfo
{
    public string Guid { get; set; } = "";
    public uint Entry { get; set; }
    public string ObjectType { get; set; } = "";
    public int? Map { get; set; }
    public int FirstPacket { get; set; }
    public int LastPacket { get; set; }
    public int? DespawnPacket { get; set; }
    /// <summary>true = created by a spawn (summon, respawn) while in sight, false = was already there (came in range)</summary>
    public bool Spawned { get; set; }
    public float[]? FirstPosition { get; set; }
    public float? FirstOrientation { get; set; }
    public long? Faction { get; set; }
    public long? NpcFlags { get; set; }
    public long? DisplayId { get; set; }
    public Dictionary<string, int> EventCounts { get; } = new();
}
