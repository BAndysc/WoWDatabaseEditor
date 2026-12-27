using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.Common.DBC.Structs;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Phases;
using WDE.PacketViewer.Processing;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Processing.Processors.Utils;
using WDE.PacketViewer.Processing.Runners;
using WDE.PacketViewer.Utils;
using WDE.QueryGenerators.Base;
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

    private readonly IMapAreaStore maps;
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
        return base.Process(in basePacket, in packet);
    }

    public List<SniffEvent> Events { get; } = new();
    public Dictionary<UniversalGuid, SniffObjectInfo> Objects { get; } = new();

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
    public List<(int packet, int map, int zone, int area)> Areas { get; } = new();
    /// <summary>The names which the server told in the sniff, for entries the database doesn't have.</summary>
    public Dictionary<uint, string> CreatureNames { get; } = new();
    public Dictionary<uint, string> GameObjectNames { get; } = new();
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
        IMapAreaStore maps)
        : base(waypointProcessor, chatProcessor, randomMovementDetector, despawnDetector, spellCastProcessor, auraSlotTracker)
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
    }

    private long gameBuild;

    public override void Initialize(ulong gameBuild)
    {
        this.gameBuild = (long)gameBuild;
        base.Initialize(gameBuild);
        updateObjectFollower.Initialize(gameBuild);
        playerGuidFollower.Initialize(gameBuild);
    }

    public override bool Process(ref readonly PacketHolder packet)
    {
        // the time of the first packet, as in the replay: the first event can come seconds later
        startTime ??= packet.BaseData.Time.ToDateTime();
        playerGuidFollower.Process(in packet);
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

    private static string? Guid(UniversalGuid g) => g.IsEmpty() ? null : g.ToHexString();

    private static float[] Vec(Vec3 v) => new[] { v.X, v.Y, v.Z };

    // ---- map ----------------------------------------------------------------------------------

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketInitWorldStates packet)
    {
        currentMap = packet.MapId;
        Areas.Add((basePacket.Number, packet.MapId, packet.ZoneId, packet.AreaId));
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

    // ---- chat / emotes ------------------------------------------------------------------------

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketChat packet)
    {
        if (packet.IsAddonMessage())
            return false;
        var e = Add(basePacket, SniffEventType.Chat, packet.Sender);
        var text = chatProcessor.GetTextForChar(basePacket);
        if (e.IsOfCreature && !SpokenLanguages.IsUnderstood((SpokenLanguage)packet.Language, RaceOfPlayer()))
            e.UnclearText = text;
        else
            e.Text = text;
        e.ChatType = packet.Type;
        e.Language = packet.Language != 0 ? packet.Language : null;
        e.Emote = chatProcessor.GetEmoteForChat(basePacket);
        e.Sound = chatProcessor.GetSoundForChat(basePacket);
        e.Target = Guid(packet.Target);
        e.HealthPct = HealthOf(packet.Sender);
        return base.Process(in basePacket, in packet);
    }

    private CharacterRaces RaceOfPlayer() => PlayerGuid is { } player ? SpokenLanguages.RaceOf((byte)updateObjectFollower.GetIntOrDefault(player, "UNIT_FIELD_BYTES_0", 0)) : CharacterRaces.None;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQueryCreatureResponse packet)
    {
        if (packet.HasData && packet.Name.ToString() is { Length: > 0 } name)
            CreatureNames[packet.Entry] = name;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQueryCreatureResponses packet)
    {
        foreach (ref readonly var response in packet.Responses.AsSpan())
            if (response.HasData && response.Name.ToString() is { Length: > 0 } name)
                CreatureNames[response.Entry] = name;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQueryGameObjectResponse packet)
    {
        if (packet.HasData && packet.Name.ToString() is { Length: > 0 } name)
            GameObjectNames[packet.Entry] = name;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketEmote packet)
    {
        if (chatProcessor.IsEmoteForChat(basePacket))
            return false;
        var e = Add(basePacket, SniffEventType.Emote, packet.Sender);
        e.Emote = packet.Emote;
        e.InCombat = IsInCombat(packet.Sender);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlaySound packet)
    {
        if (chatProcessor.IsSoundForChat(basePacket))
            return false;
        var e = Add(basePacket, SniffEventType.Sound, packet.Source);
        e.Sound = packet.Sound;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlayObjectSound packet)
    {
        // the voice of a line is in the line
        if (chatProcessor.IsSoundForChat(basePacket))
            return false;
        var e = Add(basePacket, SniffEventType.ObjectSound, packet.Source);
        e.Sound = packet.Sound;
        e.Target = Guid(packet.Target);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketOneShotAnimKit packet)
    {
        Add(basePacket, SniffEventType.AnimKitOneshot, packet.Unit).Id = packet.AnimKit;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSetAnimKit packet)
    {
        Add(basePacket, SniffEventType.AnimKitSet, packet.Unit).Id = packet.AnimKit;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlaySpellVisualKit packet)
    {
        var e = Add(basePacket, SniffEventType.SpellVisualKit, packet.Unit);
        e.Id = (uint)packet.KitRecId;
        e.DurationMs = packet.Duration;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlaySpellVisual packet)
    {
        var e = Add(basePacket, SniffEventType.SpellVisual, packet.Source);
        e.Id = packet.SpellVisual;
        if (!packet.Target.IsEmpty())
            e.Target = packet.Target.ToHexString();
        if (packet.TargetPosition.X != 0 || packet.TargetPosition.Y != 0)
            e.Position = Vec(packet.TargetPosition);
        return base.Process(in basePacket, in packet);
    }

    // the scenes which were played, only the first packet of a scene tells which one it is
    private readonly Dictionary<uint, uint> sceneInstances = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketScene packet)
    {
        var e = Add(basePacket, packet.Event switch
        {
            SceneEvent.ScenePlay => SniffEventType.ScenePlay,
            SceneEvent.SceneTrigger => SniffEventType.SceneTrigger,
            SceneEvent.SceneComplete => SniffEventType.SceneComplete,
            SceneEvent.SceneSkipped => SniffEventType.SceneSkipped,
            _ => SniffEventType.SceneCancel
        }, null);
        if (packet.Event == SceneEvent.ScenePlay)
        {
            sceneInstances[packet.InstanceId] = packet.SceneId;
            e.Position = Vec(packet.Position);
            e.Orientation = packet.Facing;
            e.Text = $"script package {packet.ScriptPackageId}, flags {packet.Flags}" + (packet.Movie != 0 ? $", movie {packet.Movie}" : "");
        }
        else if (packet.Event == SceneEvent.SceneTrigger)
            e.Text = packet.Trigger.ToString();
        if (sceneInstances.TryGetValue(packet.InstanceId, out var scene) && scene != 0)
            e.Id = scene;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketTriggerMovie packet)
    {
        Add(basePacket, packet.IsCinematic ? SniffEventType.Cinematic : SniffEventType.Movie, null).Id = packet.Id;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlayMusic packet)
    {
        Add(basePacket, SniffEventType.Music, packet.Target).Sound = packet.Music;
        return base.Process(in basePacket, in packet);
    }

    // ---- auras / spells -----------------------------------------------------------------------

    /// <summary>The auras a unit has when it comes in sight are sent right after it.</summary>
    private const int InitialAurasMs = 500;

    private void AuraApplied(PacketBase basePacket, UniversalGuid unit, in PacketAuraUpdateEntry update)
    {
        var e = Add(basePacket, SniffEventType.AuraApplied, unit);
        e.Spell = update.Spell;
        uint? duration = update.MaxDuration is { } max && max > 0 ? (uint)max : update.Duration is { } left && left > 0 ? (uint)left : null;
        e.DurationMs = duration;
        UniversalGuid? caster = update.CasterUnit != null && !update.CasterUnit->IsEmpty() ? *update.CasterUnit : null;
        if (caster.HasValue)
            e.Target = Guid(caster.Value);

        var info = GetObject(unit, basePacket);
        if (info.State is { } state && !duration.HasValue && (caster == null || caster.Value.Equals(unit)) &&
            basePacket.Time.ToDateTime() - state.Time <= TimeSpan.FromMilliseconds(InitialAurasMs) && !state.Auras.Contains(update.Spell))
            state.Auras.Add(update.Spell);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketAuraUpdateAll packet)
    {
        foreach (ref readonly var update in packet.Updates.AsSpan())
            if (!update.Remove)
                AuraApplied(basePacket, packet.Unit, in update);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketAuraUpdate packet)
    {
        foreach (ref readonly var update in packet.Updates.AsSpan())
        {
            if (update.Remove)
            {
                var spellId = auraSlotTracker.GetSpellForAuraSlot(packet.Unit, update.Slot);
                if (spellId.HasValue)
                    Add(basePacket, SniffEventType.AuraRemoved, packet.Unit).Spell = spellId.Value;
            }
            else
                AuraApplied(basePacket, packet.Unit, in update);
        }
        return base.Process(in basePacket, in packet);
    }

    private readonly HashSet<UniversalGuid> castsWithBar = new();

    /// <summary>The server sets these for casts which an aura or another spell made.</summary>
    private const uint TriggeredCastFlags = 0x1 | 0x4;

    private void AddChange(PacketBase basePacket, SniffEventType type, UniversalGuid guid, long value, long? before)
    {
        var e = Add(basePacket, type, guid);
        e.Id = (uint)value;
        e.OldValue = before;
    }

    private bool? IsInCombat(UniversalGuid guid) => (updateObjectFollower.GetIntOrDefault(guid, "UNIT_FIELD_FLAGS", 0) & (long)GameDefines.UnitFlags.InCombat) != 0 ? true : null;

    /// <summary>What anybody cast until now.</summary>
    private readonly HashSet<uint> castSpells = new();

    /// <summary>A spell which the client never sees does not count: the server alone knows it, so a script has to cast the visible one.
    /// Nor does the one which summoned the caster: what it does when it appears has that one as its origin, too.</summary>
    private bool IsEffectOf(uint parent, uint spell, UniversalGuid caster) =>
        parent != 0 && parent != spell && castSpells.Contains(parent) && !(Objects.TryGetValue(caster, out var info) && info.CreatedBySpell == parent);

    private void AddStateOfCaster(SniffEvent e, PacketSpellData* data)
    {
        var caster = data->Caster;
        if (caster.Type is not (UniversalHighGuid.Creature or UniversalHighGuid.Vehicle))
            return;
        e.InCombat = IsInCombat(caster);
        if (IsEffectOf(data->TriggeredBySpell, data->Spell, caster))
            e.TriggeredBy = data->TriggeredBySpell;
        if ((data->Flags & TriggeredCastFlags) != 0 || e.TriggeredBy != null)
            e.Triggered = true;
        if ((updateObjectFollower.GetIntOrDefault(caster, "UNIT_FIELD_FLAGS", 0) & (long)GameDefines.UnitFlags.PlayerControlled) != 0 ||
            updateObjectFollower.TryGetGuid(caster, "UNIT_FIELD_CHARMEDBY", out var charmer) && charmer.Type == UniversalHighGuid.Player)
            e.ByPlayer = true;
        e.HealthPct = HealthOf(caster);
    }

    /// <summary>In milliseconds: the server sends the health together with the next updates.</summary>
    private const int HealthDelay = 10;

    /// <summary>The loss of health which made the creature cast is told only after the cast.</summary>
    private void CorrectHealth(PacketBase basePacket, UniversalGuid guid, long health, long maxHealth)
    {
        if (maxHealth <= 0 || guid.Type is not (UniversalHighGuid.Creature or UniversalHighGuid.Vehicle))
            return;
        var pct = MathF.Round(health * 100f / maxHealth, 1);
        var time = (long)(basePacket.Time.ToDateTime() - startTime!.Value).TotalMilliseconds;
        string? name = null;
        for (int i = Events.Count - 1; i >= 0 && time - Events[i].TimeMs <= HealthDelay; --i)
            if (Events[i].HealthPct > pct && Events[i].Guid == (name ??= guid.ToHexString()))
                Events[i].HealthPct = pct;
    }

    private float? HealthOf(UniversalGuid guid) => guid.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle &&
        updateObjectFollower.TryGetInt(guid, "UNIT_FIELD_HEALTH", out var health) && updateObjectFollower.TryGetInt(guid, "UNIT_FIELD_MAXHEALTH", out var maxHealth) && maxHealth > 0
        ? MathF.Round(health * 100f / maxHealth, 1) : null;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellStart packet)
    {
        if (packet.Data == null || packet.Data->Spell == SpellRideVehicleHardcoded)
            return false;
        UniversalGuid? castGuid = packet.Data->IdKindCase == PacketSpellData.IdKindOneofCase.CastGuid ? packet.Data->CastGuid : null;
        // instant casts come as start + go in the same moment: only the go is reported
        if (spellCastProcessor.HasFinishedCastingAt(castGuid, basePacket))
            return false;
        var e = Add(basePacket, spellCastProcessor.HasFailedCastingAt(castGuid, basePacket) ? SniffEventType.SpellCastFailed : SniffEventType.SpellCastStart, packet.Data->Caster);
        e.Spell = packet.Data->Spell;
        e.Target = Guid(packet.Data->TargetUnit);
        e.CastTimeMs = packet.Data->CastTime;
        AddStateOfCaster(e, packet.Data);
        // what an aura or another spell casts has no cast bar, unless the client is told that it comes from one
        if (packet.Data->CastTime > 0 && e is { Triggered: true, TriggeredBy: null })
        {
            e.Triggered = null;
            if (castGuid is { } own)
                castsWithBar.Add(own);
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellGo packet)
    {
        if (packet.Data == null || packet.Data->Spell == SpellRideVehicleHardcoded)
            return false;
        castSpells.Add(packet.Data->Spell);
        var e = Add(basePacket, SniffEventType.SpellCast, packet.Data->Caster);
        e.Spell = packet.Data->Spell;
        if (packet.Data->HitTargets.Count > 0)
        {
            e.Targets = new List<string>();
            foreach (ref readonly var guid in packet.Data->HitTargets.AsSpan())
                e.Targets.Add(guid.ToHexString());
        }
        e.Target = Guid(packet.Data->TargetUnit);
        if (e is { Target: not null, Targets: null })
            e.HitNobody = true;
        if (packet.Data->DstLocation != null)
            e.Position = Vec(*packet.Data->DstLocation);
        AddStateOfCaster(e, packet.Data);
        if (packet.Data->IdKindCase == PacketSpellData.IdKindOneofCase.CastGuid && castsWithBar.Remove(packet.Data->CastGuid) && e.TriggeredBy == null)
            e.Triggered = null;
        return base.Process(in basePacket, in packet);
    }

    // ---- gossip / quests / interactions ---------------------------------------------------------

    private readonly Dictionary<uint, Dictionary<uint, string>> gossipOptions = new();
    // what the player did last and the server did not answer yet
    private UniversalGuid? gossipHello;
    // two clicks get two answers, and an addon can choose an option between them
    private int gossipHellosPending;
    private DateTime gossipHelloTime;
    private (UniversalGuid Source, uint Menu, uint Option)? gossipSelected;

    /// <summary>The gossip menus which the player saw.</summary>
    public List<GossipWindow> GossipWindows { get; } = new();
    /// <summary>The broadcast texts of the texts of gossip menus.</summary>
    public Dictionary<uint, IReadOnlyList<(uint BroadcastText, float Probability)>> NpcTexts { get; } = new();
    /// <summary>Those which the server sent, the database can have older ones or none.</summary>
    public Dictionary<uint, IBroadcastText> BroadcastTexts { get; } = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketNpcText packet)
    {
        var texts = new List<(uint, float)>();
        foreach (ref readonly var text in packet.Texts.AsSpan())
            texts.Add((text.BroadcastTextId, text.Probability));
        NpcTexts[packet.Entry] = texts;
        return base.Process(in basePacket, in packet);
    }

    protected override unsafe bool Process(ref readonly PacketBase basePacket, ref readonly PacketDbReply packet)
    {
        if (packet.KindCase == PacketDbReply.KindOneofCase.BroadcastText)
            BroadcastTexts[packet.BroadcastText.Id] = SniffNpcText.BroadcastTextOf(packet.BroadcastText);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGossipHello packet)
    {
        Add(basePacket, SniffEventType.GossipHello, packet.GossipSource);
        var helloTime = basePacket.Time.ToDateTime();
        bool again = gossipHello is { } last && last.Equals(packet.GossipSource) && helloTime - gossipHelloTime < TimeSpan.FromSeconds(1);
        gossipHellosPending = again ? gossipHellosPending + 1 : 1;
        gossipHello = packet.GossipSource;
        gossipHelloTime = helloTime;
        gossipSelected = null;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGossipMessage packet)
    {
        var options = new Dictionary<uint, string>();
        foreach (ref readonly var option in packet.Options.AsSpan())
            options[option.OptionIndex] = option.Text.ToString() ?? "";
        gossipOptions[packet.MenuId] = options;
        var windowOptions = new List<GossipWindowOption>();
        foreach (ref readonly var option in packet.Options.AsSpan())
            windowOptions.Add(new GossipWindowOption(option.OptionIndex, option.OptionNpc, option.Text.ToString() ?? "", option.BoxCoded, option.BoxCost,
                option.BoxText.BytesLength == 0 ? null : option.BoxText.ToString(), option.GossipOptionId));
        bool isFirst = gossipHellosPending > 0 && gossipHello is { } hello && hello.Equals(packet.GossipSource);
        GossipWindows.Add(new GossipWindow(basePacket.Number, packet.GossipSource.Entry, packet.GossipSource.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle,
            packet.MenuId, packet.TextId, windowOptions)
        {
            IsFirst = isFirst,
            // another object: the option did something else and it is a later conversation
            OpenedBy = !isFirst && gossipSelected is { } selected && selected.Source.Equals(packet.GossipSource) ? (selected.Menu, selected.Option) : null
        });
        gossipHellosPending = isFirst ? gossipHellosPending - 1 : 0;
        gossipSelected = null;
        var e = Add(basePacket, SniffEventType.GossipMenu, packet.GossipSource);
        e.Id = packet.MenuId;
        e.TextId = packet.TextId;
        e.Options = options.Select(o => $"{o.Key}: {o.Value}").ToList();
        if (packet.Quests.Count > 0)
            e.Quests = packet.Quests.AsSpan().ToArray().Select(q => q.QuestId).ToList();
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGossipSelect packet)
    {
        var e = Add(basePacket, SniffEventType.GossipSelect, packet.GossipUnit);
        e.Id = packet.MenuId;
        e.OptionId = packet.OptionId;
        gossipSelected = (packet.GossipUnit, packet.MenuId, packet.OptionId);
        if (gossipOptions.TryGetValue(packet.MenuId, out var options) && options.TryGetValue(packet.OptionId, out var text))
            e.Text = text;
        return base.Process(in basePacket, in packet);
    }

    private readonly Dictionary<UniversalGuid, int> gameObjectStates = new();

    private void GameObjectStateChanged(PacketBase basePacket, UniversalGuid guid, int state)
    {
        int? before = gameObjectStates.TryGetValue(guid, out var known) ? known : null;
        if (before == state)
            return;
        gameObjectStates[guid] = state;
        var e = Add(basePacket, SniffEventType.GameobjectState, guid);
        e.Value = state;
        e.OldValue = before;
        e.Text = state switch { 0 => "Active (open, used)", 1 => "Ready (closed)", 2 => "Destroyed", _ => null };
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGameObjectCustomAnim packet)
    {
        Add(basePacket, SniffEventType.GameobjectCustomAnim, packet.GameObject).Id = (uint)packet.Anim;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGameObjectAnimKit packet)
    {
        Add(basePacket, SniffEventType.GameobjectAnimKit, packet.GameObject).Id = packet.AnimKit;
        return base.Process(in basePacket, in packet);
    }

    private readonly Dictionary<UniversalGuid, QuestGiverMark> questMarks = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverStatus packet)
    {
        foreach (ref readonly var status in packet.Statuses.AsSpan())
        {
            // the client asks for all of them again and again, and most of who it asks for have no quests
            if (questMarks.GetValueOrDefault(status.Guid) == status.Mark)
                continue;
            questMarks[status.Guid] = status.Mark;
            Add(basePacket, SniffEventType.QuestMark, status.Guid).Text = status.Mark.ToString().Replace("QuestMark", "");
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverAcceptQuest packet)
    {
        Add(basePacket, SniffEventType.QuestAccept, packet.QuestGiver).Quest = packet.QuestId;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestComplete packet)
    {
        Add(basePacket, SniffEventType.QuestObjectivesComplete, null).Quest = packet.QuestId;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverQuestComplete packet)
    {
        questEnders.Remove(packet.QuestId, out var ender);
        Add(basePacket, SniffEventType.QuestReward, ender).Quest = packet.QuestId;
        return base.Process(in basePacket, in packet);
    }

    // the packet of the reward does not tell who gives it, the ones before it do
    private readonly Dictionary<uint, UniversalGuid> questEnders = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverCompleteQuestRequest packet)
    {
        AddQuestEnder(packet.QuestId, packet.QuestGiver);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverRequestItems packet)
    {
        AddQuestEnder(packet.QuestId, packet.QuestGiver);
        return base.Process(in basePacket, in packet);
    }

    /// <summary>What vendors showed to the player.</summary>
    public List<(int Packet, uint Entry, List<VendorItemRow> Items)> VendorLists { get; } = new();
    /// <summary>The windows of quests the player opened.</summary>
    public List<(int Packet, QuestTextKind Kind, uint Quest, QuestTextRow Row)> QuestWindows { get; } = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketVendorInventory packet)
    {
        var items = new List<VendorItemRow>();
        foreach (ref readonly var item in packet.Items.AsSpan())
            items.Add(new VendorItemRow(item.Item, item.Type, item.ExtendedCost, item.Slot, item.MaxCount, item.PlayerConditionId, item.IgnoreFiltering));
        VendorLists.Add((basePacket.Number, packet.Entry, items));
        var e = Add(basePacket, SniffEventType.VendorList, null);
        e.Entry = packet.Entry;
        e.ObjectType = UniversalHighGuid.Creature;
        e.Count = (uint)items.Count;
        return base.Process(in basePacket, in packet);
    }

    /// <summary>The difficulties of the maps, each from the packet on. In order.</summary>
    private readonly List<(int Packet, DungeonModes? Mode)> modes = new();

    /// <returns>null = not known: the client is not told, or it is a difficulty which old clients don't have</returns>
    public DungeonModes? ModeOf(SniffEvent e) =>
        e.Map is { } map && maps.GetMapById((uint)map) is { Type: InstanceType.RegularMap } ? DungeonModes.Outside : ModeAt(e.Packet);

    private DungeonModes? ModeAt(int packet)
    {
        for (int i = modes.Count - 1; i >= 0; --i)
            if (modes[i].Packet <= packet)
                return modes[i].Mode;
        return null;
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketWorldServerInfo packet)
    {
        modes.Add((basePacket.Number, packet.IsIndex ? DungeonModesExtensions.OfIndex(packet.DifficultyId) : DungeonModesExtensions.OfDifficulty(packet.DifficultyId)));
        return base.Process(in basePacket, in packet);
    }

    /// <summary>What the player found in corpses and chests.</summary>
    public List<SniffedLoot> Loots { get; } = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketLootResponse packet)
    {
        var items = new List<SniffedLootItem>(packet.Items.Count);
        foreach (ref readonly var item in packet.Items.AsSpan())
            items.Add(new SniffedLootItem(item.Item, item.IsCurrency, item.Quantity, item.ListId));
        var e = Add(basePacket, SniffEventType.Loot, packet.Owner);
        e.Id = packet.Reason;
        e.Value = packet.Coins;
        e.Count = (uint)items.Count;
        e.Options = items.Count == 0 ? null : items.Select(i => $"{(i.IsCurrency ? "currency" : "item")} {i.Item} x{i.Quantity}").ToList();
        Loots.Add(new SniffedLoot(basePacket.Number, e.TimeMs, packet.Owner.Entry, packet.Owner.Type == UniversalHighGuid.GameObject,
            packet.Owner.ToHexString(), packet.LootObject.ToHexString(), packet.Reason, packet.Coins, items));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverOfferReward packet)
    {
        var text = packet.RewardText.ToString() ?? "";
        QuestWindows.Add((basePacket.Number, QuestTextKind.OfferReward, packet.QuestId, new QuestTextRow(text, EmotesOf(packet.Emotes.AsSpan())) { Build = gameBuild }));
        AddQuestEnder(packet.QuestId, packet.QuestGiver);
        var e = Add(basePacket, SniffEventType.QuestOfferReward, packet.QuestGiver);
        e.Quest = packet.QuestId;
        e.Text = text;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverQuestDetails packet)
    {
        QuestWindows.Add((basePacket.Number, QuestTextKind.Details, packet.QuestId, new QuestTextRow(null, EmotesOf(packet.Emotes.AsSpan())) { Build = gameBuild }));
        Add(basePacket, SniffEventType.QuestDetails, packet.QuestGiver).Quest = packet.QuestId;
        return base.Process(in basePacket, in packet);
    }

    private static List<(int, uint)> EmotesOf(ReadOnlySpan<QuestEmote> emotes)
    {
        var result = new List<(int, uint)>(emotes.Length);
        foreach (ref readonly var emote in emotes)
            result.Add((emote.Emote, emote.Delay));
        return result;
    }

    private void AddQuestEnder(uint quest, UniversalGuid guid)
    {
        // the player: a quest which completes itself
        if (guid.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle or UniversalHighGuid.GameObject)
            questEnders[quest] = guid;
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestFailed packet)
    {
        Add(basePacket, SniffEventType.QuestFailed, null).Quest = packet.QuestId;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestAddKillCredit packet)
    {
        UniversalGuid? victim = packet.Victim != null ? *packet.Victim : null;
        var e = Add(basePacket, SniffEventType.QuestKillCredit, victim);
        e.Quest = packet.QuestId;
        e.Id = packet.KillCredit;
        e.Count = packet.Count;
        e.Required = packet.RequiredCount;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientUseGameObject packet)
    {
        Add(basePacket, SniffEventType.PlayerUseGameobject, packet.GameObject);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellClick packet)
    {
        Add(basePacket, SniffEventType.PlayerSpellClick, packet.Target);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientUseItem packet)
    {
        Add(basePacket, SniffEventType.PlayerUseItem, null).Spell = packet.SpellId;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientAreaTrigger packet)
    {
        var e = Add(basePacket, packet.Enter ? SniffEventType.PlayerEnterAreatrigger : SniffEventType.PlayerLeaveAreatrigger, null);
        e.Id = packet.AreaTrigger;
        return base.Process(in basePacket, in packet);
    }

    private List<uint>? phases;
    private readonly ObjectPhaseTracker<UniversalGuid> objectPhases = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPhaseShift packet)
    {
        var e = Add(basePacket, SniffEventType.PhaseShift, null);
        e.Phases = packet.Phases.AsSpan().ToArray().ToList();
        if (phases != null)
        {
            var added = e.Phases.Except(phases).ToList();
            var removed = phases.Except(e.Phases).ToList();
            e.PhasesAdded = added.Count > 0 ? added : null;
            e.PhasesRemoved = removed.Count > 0 ? removed : null;
            objectPhases.PhasesChanged(e.TimeMs, e.PhasesAdded, e.PhasesRemoved);
        }
        phases = e.Phases;
        return base.Process(in basePacket, in packet);
    }

    // ---- movement ----------------------------------------------------------------------------

    private const float MinRandomRatio = 0.65f;
    /// <summary>Fewer moves don't tell on their own that they are random.</summary>
    private const int MovesToTellRandom = 6;
    /// <summary>In yards per second, a walk is 2.5.</summary>
    private const float FastestWalk = 4.5f;

    /// <summary>Who wanders walks, and never comes back to exactly the same place: a creature which ran, or came back in one of its few moves, was sent there.</summary>
    public static bool CanWander(IReadOnlyList<IWaypointProcessor.Path> paths) => paths.Count >= MovesToTellRandom || !paths.Any(IsRun) && !ComesBack(paths);

    private const float SamePlaceYards = 0.1f;

    private static bool ComesBack(IReadOnlyList<IWaypointProcessor.Path> paths)
    {
        for (int i = 1; i < paths.Count; ++i)
            if (paths[i].Segments is [.., { Waypoints: [.., var end] }])
                for (int j = 0; j < i; ++j)
                    if (paths[j].Segments is [var first, ..] && Vector3.Distance(ToVector(first.InitialNpcPosition), ToVector(end)) <= SamePlaceYards)
                        return true;
        return false;

        static Vector3 ToVector(Vec3 v) => new(v.X, v.Y, v.Z);
    }

    private static bool IsRun(IWaypointProcessor.Path path) => path.TotalMoveTime is > 0 and var time && path.Segments.Sum(s => s.OriginalDistance) * 1000 / time > FastestWalk;

    /// <summary>A jump can have a short run before it.</summary>
    private const int MinPartInTheAir = 3;

    private static bool IsMostlyInTheAir(ref readonly PacketMonsterMove packet) =>
        packet.Jump != null && packet.Jump->StartTime < packet.MoveTime && (packet.MoveTime - packet.Jump->StartTime) * MinPartInTheAir >= packet.MoveTime;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketMonsterMove packet)
    {
        if (packet.Flags.HasFlagFast(UniversalSplineFlag.TransportEnter))
        {
            var e = Add(basePacket, packet.TransportGuid.IsEmpty() ? SniffEventType.VehicleExit : SniffEventType.VehicleEnter, packet.Mover);
            e.Target = Guid(packet.TransportGuid);
            e.Id = (uint)packet.VehicleSeat;
            return base.Process(in basePacket, in packet);
        }
        if (packet.Flags.HasFlagFast(UniversalSplineFlag.Parabolic) && packet.Points.Count == 1 && (packet.PackedPoints.Count == 0 || IsMostlyInTheAir(in packet)))
        {
            var jump = Add(basePacket, SniffEventType.Jump, packet.Mover);
            jump.Position = Vec(packet.Points[0]);
            jump.Points = new List<float[]> { Vec(packet.Position), jump.Position };
            jump.DurationMs = packet.MoveTime;
            if (packet.Jump != null)
                jump.Value = packet.Jump->Gravity;
            return base.Process(in basePacket, in packet);
        }
        if (packet.Points.Count == 0)
        {
            // it only turns; in combat it turns to its victim all the time
            if (packet.FacingCase is PacketMonsterMove.FacingOneofCase.LookOrientation or PacketMonsterMove.FacingOneofCase.LookTarget && IsInCombat(packet.Mover) != true)
            {
                var turn = Add(basePacket, SniffEventType.Turn, packet.Mover);
                if (packet.FacingCase == PacketMonsterMove.FacingOneofCase.LookOrientation)
                    turn.Orientation = packet.LookOrientation;
                else
                {
                    turn.Orientation = packet.LookTarget.Orientation;
                    turn.Target = packet.LookTarget.Target.IsEmpty() ? null : Guid(packet.LookTarget.Target);
                }
            }
            return base.Process(in basePacket, in packet);
        }

        AddMove(basePacket, packet.Mover);
        return base.Process(in basePacket, in packet);
    }

    private const float MinRise = 2;

    /// <summary>It rises or lands: nobody wanders like that.</summary>
    private static bool IsMostlyVertical(IWaypointProcessor.Path path)
    {
        if (path.Segments is not [{ InitialNpcPosition: var from }, ..] || path.Segments[^1].Waypoints is not [.., var to])
            return false;
        var (x, y, z) = (to.X - from.X, to.Y - from.Y, MathF.Abs(to.Z - from.Z));
        return z >= MinRise && z * z > x * x + y * y;
    }

    /// <summary>The path which begins with the packet.</summary>
    private void AddMove(PacketBase basePacket, UniversalGuid mover)
    {
        if (!waypointProcessor.State.TryGetValue(mover, out var state))
            return;
        bool random = randomMovementDetector.RandomMovementPacketRatio(mover) > MinRandomRatio && CanWander(state.Paths);
        var number = basePacket.Number;
        var path = state.Paths.FirstOrDefault(p => p.FirstPacketNumber == number);
        if (path == null)
            return;
        random &= !IsMostlyVertical(path);

        var move = Add(basePacket, random ? SniffEventType.MoveRandom : SniffEventType.Move, mover);
        move.DurationMs = path.TotalMoveTime;
        if (path.Segments.Count > 0)
        {
            // the facing at the end
            move.Orientation = path.Segments[^1].FinalOrientation;
            move.From = Vec(path.Segments[0].InitialNpcPosition);
            move.Smooth = path.Segments.Any(s => (s.Flags & (UniversalSplineFlag.Flying | UniversalSplineFlag.CatmullRom)) != 0) ? true : null;
            move.Falls = path.Segments.All(s => (s.Flags & UniversalSplineFlag.Falling) != 0) ? true : null;
            move.Target = path.Segments[^1].FinalTarget is { } facing ? Guid(facing) : null;
        }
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
    }

    // ---- spawns / despawns / deaths / combat -----------------------------------------------------

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketAIReaction packet)
    {
        Add(basePacket, SniffEventType.AiReaction, packet.UnitGuid).Text = packet.Reaction.ToString();
        return base.Process(in basePacket, in packet);
    }

    private static void SetSummoner(SniffObjectInfo info, UniversalGuid summoner)
    {
        info.SummonedBy = summoner.ToHexString();
        info.SummonedByPlayer = summoner.Type == UniversalHighGuid.Player;
    }

    private static void TakeInitialState(PacketBase basePacket, ref readonly CreateObject created, SniffObjectInfo info, bool spawned)
    {
        if (created.Values.TryGetGuid("UNIT_FIELD_SUMMONEDBY", out var summoner) && !summoner.IsEmpty())
            SetSummoner(info, summoner);
        else if (created.Values.TryGetGuid("UNIT_FIELD_CREATEDBY", out var creator) && !creator.IsEmpty())
            SetSummoner(info, creator);
        if (created.Values.TryGetInt("UNIT_CREATED_BY_SPELL", out var spell) && spell > 0)
            info.CreatedBySpell = (uint)spell;

        if (info.State != null || spawned)
            return;
        // absent = 0 in a create packet, but a creature without health is a corpse
        if (created.Values.GetIntOrDefault("UNIT_FIELD_HEALTH") <= 0 ||
            (created.Values.GetIntOrDefault("UNIT_FIELD_FLAGS") & (long)GameDefines.UnitFlags.InCombat) != 0)
            return;
        var bytes1 = created.Values.GetIntOrDefault("UNIT_FIELD_BYTES_1");
        var bytes2 = created.Values.GetIntOrDefault("UNIT_FIELD_BYTES_2");
        info.State = new SniffCreatureState
        {
            Time = basePacket.Time.ToDateTime(),
            Packet = basePacket.Number,
            Emote = (uint)created.Values.GetIntOrDefault("UNIT_NPC_EMOTESTATE"),
            Mount = (uint)created.Values.GetIntOrDefault("UNIT_FIELD_MOUNTDISPLAYID"),
            StandState = (byte)(bytes1 & 0xFF),
            VisFlags = (byte)((bytes1 >> 16) & 0xFF),
            AnimTier = (byte)((bytes1 >> 24) & 0xFF),
            Sheath = (byte)(bytes2 & 0xFF),
            PvP = (byte)((bytes2 >> 8) & 0xFF)
        };
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketUpdateObject packet)
    {
        if (packet.MapId != 0)
            currentMap = (int)packet.MapId;

        foreach (ref readonly var destroyed in packet.Destroyed.AsSpan())
        {
            if (destroyed.Guid.Type is UniversalHighGuid.Item or UniversalHighGuid.DynamicObject or UniversalHighGuid.Transport)
                continue;
            var time = Add(basePacket, SniffEventType.Despawn, destroyed.Guid).TimeMs;
            var info = GetObject(destroyed.Guid, basePacket);
            info.DespawnPacket = basePacket.Number;
            objectPhases.Left(destroyed.Guid, time);
            info.Phases = objectPhases.PhasesOf(destroyed.Guid);
        }

        foreach (ref readonly var outOfRange in packet.OutOfRange.AsSpan())
        {
            if (outOfRange.Guid.Type is UniversalHighGuid.Item or UniversalHighGuid.DynamicObject or UniversalHighGuid.Transport)
                continue;
            objectPhases.Left(outOfRange.Guid, Add(basePacket, SniffEventType.OutOfRange, outOfRange.Guid).TimeMs);
            if (Objects.TryGetValue(outOfRange.Guid, out var gone))
                gone.Phases = objectPhases.PhasesOf(outOfRange.Guid);
        }

        foreach (ref readonly var created in packet.Created.AsSpan())
        {
            if (created.Guid.Type is UniversalHighGuid.Item or UniversalHighGuid.DynamicObject or UniversalHighGuid.Transport)
                continue;
            bool spawned = created.CreateType != CreateObjectType.InRange;
            // (the guids of pets don't have it on old clients)
            if (created.Guid.Entry == 0 && created.Guid.Type is UniversalHighGuid.Pet && created.Values.TryGetInt("OBJECT_FIELD_ENTRY", out var entry))
                GetObject(created.Guid, basePacket).Entry = (uint)entry;
            var e = Add(basePacket, spawned ? SniffEventType.Spawn : SniffEventType.InRange, created.Guid);
            Vec3? pos = created.Movement != null ? created.Movement->Position : created.Stationary != null ? created.Stationary->Position : null;
            float? o = created.Movement != null ? created.Movement->Orientation : created.Stationary != null ? created.Stationary->Orientation : null;
            if (pos.HasValue)
                e.Position = Vec(pos.Value);
            e.Orientation = o;
            var despawnIn = despawnDetector.GetSpawnLength(created.Guid, basePacket.Number);
            if (despawnIn.HasValue)
                e.DurationMs = (uint)Math.Max(0, despawnIn.Value.TotalMilliseconds);

            var info = GetObject(created.Guid, basePacket);
            objectPhases.Appeared(created.Guid, e.TimeMs);
            info.Phases = objectPhases.PhasesOf(created.Guid);
            info.Spawned |= spawned;
            if (!spawned)
            {
                info.TimesInRange++;
                // (who stands on a ship is told from that; a place which is not fresh says nothing)
                bool onTransport = created.Movement != null ? created.Movement->Transport != null : created.Transport != null;
                if (pos.HasValue && !onTransport && (pos.Value.X != 0 || pos.Value.Y != 0 || pos.Value.Z != 0) &&
                    (basePacket.Time.ToDateTime() - playerAtTime).TotalMilliseconds <= FreshPlaceMs)
                {
                    float distance = System.Numerics.Vector2.Distance(new System.Numerics.Vector2(pos.Value.X, pos.Value.Y),
                        new System.Numerics.Vector2(playerAt.X, playerAt.Y));
                    if (!VisibilityOfMaps.TryGetValue(currentMap, out var ofMap))
                        VisibilityOfMaps[currentMap] = ofMap = new Processing.Processors.Utils.SniffVisibility();
                    ofMap.Add(distance);
                    (info.SeenFrom ??= new()).Add((currentMap, distance));
                }
            }
            if (created.Guid.Type == UniversalHighGuid.GameObject)
            {
                if (created.Rotation != null)
                    info.Rotation ??= new[] { created.Rotation->X, created.Rotation->Y, created.Rotation->Z, created.Rotation->W };
                if (created.Values.TryGetGameObjectState(out var createdState))
                {
                    info.GameObjectState ??= (byte)createdState;
                    gameObjectStates[created.Guid] = createdState;
                }
                if (created.Values.TryGetGuid("OBJECT_FIELD_CREATED_BY", out var owner) && !owner.IsEmpty() ||
                    created.Values.TryGetGuid("GAMEOBJECT_FIELD_CREATED_BY", out owner) && !owner.IsEmpty())
                    SetSummoner(info, owner);
            }
            if (created.Movement != null && created.Movement->Transport != null && !created.Movement->Transport->TransportGuid.IsEmpty())
            {
                info.IsPassenger = true;
                if (created.Movement->Transport->TransportGuid.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle && info.RidesOn == null)
                {
                    info.RidesOn = created.Movement->Transport->TransportGuid;
                    info.RideSeat = (int)created.Movement->Transport->Seat;
                }
            }
            if (created.Guid.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle)
            {
                TakeInitialState(basePacket, in created, info, spawned);
                // its script lets it go in the moment of its spawn
                if (spawned && created.Movement != null && created.Movement->SplineData != null && created.Movement->SplineData->MoveData != null)
                    AddMove(basePacket, created.Guid);
            }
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
            if (created.Guid.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle && created.Movement != null)
            {
                var (mainHand, offHand, ranged) = created.Values.GetVirtualItems((ulong)gameBuild);
                info.Look ??= new SniffCreatureLook((uint)created.Values.GetIntOrDefault("UNIT_FIELD_FACTIONTEMPLATE"), (uint)created.Values.GetIntOrDefault("UNIT_NPC_FLAGS"),
                    new EquipmentItems(mainHand ?? 0, offHand ?? 0, ranged ?? 0), created.Movement->WalkSpeed, created.Movement->RunSpeed);
            }
        }

        foreach (ref readonly var updated in packet.Updated.AsSpan())
        {
            if (updated.Guid.Type is UniversalHighGuid.Item or UniversalHighGuid.DynamicObject)
                continue;
            if (updated.Guid.Type is UniversalHighGuid.GameObject or UniversalHighGuid.Transport)
            {
                if (updated.Values.TryGetGameObjectState(out var newState))
                    GameObjectStateChanged(basePacket, updated.Guid, newState);
                continue;
            }
            if (updated.Values.TryGetInt("UNIT_FIELD_HEALTH", out var hp) && hp == 0 &&
                (updateObjectFollower.GetInt(updated.Guid, "UNIT_FIELD_HEALTH") ?? 1) != 0)
                Add(basePacket, SniffEventType.Death, updated.Guid);

            if (hp > 0)
                CorrectHealth(basePacket, updated.Guid, hp, updated.Values.TryGetInt("UNIT_FIELD_MAXHEALTH", out var newMax) ? newMax : updateObjectFollower.GetIntOrDefault(updated.Guid, "UNIT_FIELD_MAXHEALTH", 0));

            if (updated.Values.TryGetInt("UNIT_FIELD_FLAGS", out var unitFlags))
            {
                updateObjectFollower.TryGetIntOrDefault(updated.Guid, "UNIT_FIELD_FLAGS", out long old);
                var inCombat = (unitFlags & (long)GameDefines.UnitFlags.InCombat) > 0;
                var wasInCombat = (old & (long)GameDefines.UnitFlags.InCombat) > 0;
                if (wasInCombat && !inCombat)
                    Add(basePacket, SniffEventType.CombatExit, updated.Guid);
                else if (!wasInCombat && inCombat)
                    Add(basePacket, SniffEventType.CombatEnter, updated.Guid);
            }

            if (updated.Values.TryGetInt("UNIT_NPC_FLAGS", out var newNpcFlags) &&
                (updateObjectFollower.GetInt(updated.Guid, "UNIT_NPC_FLAGS") ?? -1) != newNpcFlags)
                AddChange(basePacket, SniffEventType.NpcFlagsChanged, updated.Guid, newNpcFlags, updateObjectFollower.GetIntOrDefault(updated.Guid, "UNIT_NPC_FLAGS", 0)); // the client gets no zeros of a new object

            if (updated.Values.TryGetInt("UNIT_FIELD_FACTIONTEMPLATE", out var newFaction) &&
                (updateObjectFollower.GetInt(updated.Guid, "UNIT_FIELD_FACTIONTEMPLATE") ?? -1) != newFaction)
                AddChange(basePacket, SniffEventType.FactionChanged, updated.Guid, newFaction, updateObjectFollower.GetInt(updated.Guid, "UNIT_FIELD_FACTIONTEMPLATE"));

            if (updated.Guid.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle)
            {
                // absent in the create packet = 0
                if (updated.Values.TryGetInt("UNIT_NPC_EMOTESTATE", out var emoteState) &&
                    updateObjectFollower.GetIntOrDefault(updated.Guid, "UNIT_NPC_EMOTESTATE", 0) is var oldEmoteState && oldEmoteState != emoteState)
                    AddChange(basePacket, SniffEventType.EmoteState, updated.Guid, emoteState, oldEmoteState);

                if (updated.Values.TryGetInt("UNIT_FIELD_BYTES_1", out var bytes1) &&
                    (updateObjectFollower.GetIntOrDefault(updated.Guid, "UNIT_FIELD_BYTES_1", 0) & 0xFF) is var oldStandState && oldStandState != (bytes1 & 0xFF) &&
                    // the dead lie down
                    (updated.Values.TryGetInt("UNIT_FIELD_HEALTH", out var health) ? health : updateObjectFollower.GetIntOrDefault(updated.Guid, "UNIT_FIELD_HEALTH", 1)) != 0)
                    AddChange(basePacket, SniffEventType.StandState, updated.Guid, bytes1 & 0xFF, oldStandState);
            }

            if (updated.Values.TryGetInt("UNIT_FIELD_DISPLAYID", out var newDisplay) &&
                (updateObjectFollower.GetInt(updated.Guid, "UNIT_FIELD_DISPLAYID") ?? -1) != newDisplay)
                Add(basePacket, SniffEventType.DisplayChanged, updated.Guid).Id = (uint)newDisplay;
        }
        return base.Process(in basePacket, in packet);
    }
}

/// <summary>What a creature looked like when it came in sight: the values which its template or addon can hold.</summary>
public sealed class SniffCreatureState
{
    public DateTime Time { get; init; }
    public int Packet { get; init; }
    public uint Emote { get; init; }
    public uint Mount { get; init; }
    public byte StandState { get; init; }
    public byte VisFlags { get; init; }
    public byte AnimTier { get; init; }
    public byte Sheath { get; init; }
    public byte PvP { get; init; }
    public List<uint> Auras { get; } = new();
}

/// <summary>One thing that happened in the sniff. Only the fields that matter for the event type are set.</summary>
public sealed class SniffEvent
{
    /// <summary>It tells that a creature of the entry fights.</summary>
    public bool IsFightOf(uint entry) => Entry == entry && Type is SniffEventType.CombatEnter or SniffEventType.AiReaction;

    public int Packet { get; set; }
    public long TimeMs { get; set; }
    public required SniffEventType Type { get; set; }
    public int? Map { get; set; }
    public string? Guid { get; set; }
    public uint? Entry { get; set; }
    public UniversalHighGuid? ObjectType { get; set; }
    public SniffEvent WithPoints(List<float[]> points)
    {
        var copy = (SniffEvent)MemberwiseClone();
        copy.Points = points;
        return copy;
    }

    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public bool IsOfCreature => ObjectType is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle;
    public string? Text { get; set; }
    /// <summary>Said in the language of the other faction: the client got random words, not the text.</summary>
    public string? UnclearText { get; set; }
    public int? ChatType { get; set; }
    public int? Language { get; set; }
    public int? Emote { get; set; }
    public uint? Sound { get; set; }
    public uint? Spell { get; set; }
    public uint? CastTimeMs { get; set; }
    /// <summary>true = an aura or another spell made the creature cast, not its script.</summary>
    public bool? Triggered { get; set; }
    /// <summary>The spell in the sniff which made it cast this one. Only new clients (since 7.x) are told.</summary>
    public uint? TriggeredBy { get; set; }
    /// <summary>true = the creature was in combat when it did it.</summary>
    public bool? InCombat { get; set; }
    /// <summary>true = the player controls the creature, e.g. drives the vehicle.</summary>
    public bool? ByPlayer { get; set; }
    /// <summary>The health of the creature when it cast or spoke.</summary>
    public float? HealthPct { get; set; }
    public string? Target { get; set; }
    public List<string>? Targets { get; set; }
    /// <summary>true = the cast missed its target, or was resisted.</summary>
    public bool? HitNobody { get; set; }
    public float[]? Position { get; set; }
    public float? Orientation { get; set; }
    /// <summary>Of a move: where it starts, the points go on from there.</summary>
    public float[]? From { get; set; }
    public List<float[]>? Points { get; set; }
    /// <summary>true = the move is a flight or a curve.</summary>
    public bool? Smooth { get; set; }
    /// <summary>The move is a fall: the server makes it when nothing carries the creature any more.</summary>
    public bool? Falls { get; set; }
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
    /// <summary>Of a jump: the gravity.</summary>
    public double? Value { get; set; }
    public double? OldValue { get; set; }
    /// <summary>All phases of the player from now on.</summary>
    public List<uint>? Phases { get; set; }
    public List<uint>? PhasesAdded { get; set; }
    public List<uint>? PhasesRemoved { get; set; }
}

/// <param name="Faction">0 = the sniff doesn't tell</param>
/// <param name="NpcFlags">the flags which the player was shown: the server leaves some of them out, e.g. of trainers of other classes</param>
/// <param name="Equipment">what it holds</param>
/// <param name="SpeedWalk">1 = 2.5 yards per second, 0 = the sniff doesn't tell</param>
/// <param name="SpeedRun">1 = 7 yards per second, 0 = the sniff doesn't tell</param>
public sealed record SniffCreatureLook(uint Faction, uint NpcFlags, EquipmentItems Equipment, float SpeedWalk, float SpeedRun);

public static class SniffObjectExtensions
{
    /// <summary>The creature which summoned the ones of the entry.</summary>
    /// <returns>null = nobody, a player, or the sniff does not tell</returns>
    public static uint? SummonerOf(this IReadOnlyDictionary<string, SniffObjectInfo> objects, uint entry)
    {
        foreach (var info in objects.Values)
            if (info.Entry == entry && info.SummonedBy is { } by && objects.TryGetValue(by, out var summoner) && summoner is { IsCreature: true, Entry: not 0 })
                return summoner.Entry;
        return null;
    }
}

public sealed class SniffObjectInfo
{
    public string Guid { get; set; } = "";
    public uint Entry { get; set; }
    public UniversalHighGuid ObjectType { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public bool IsCreature => ObjectType is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle;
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
    public SniffEventCounts EventCounts { get; } = new();
    /// <summary>The phases it can be in: it appeared or disappeared together with them. Null = nothing tells that it is phased.</summary>
    public List<uint>? Phases { get; set; }
    /// <summary>Set by a spell or by another unit: the creature is a summon.</summary>
    public string? SummonedBy { get; set; }
    public bool SummonedByPlayer { get; set; }
    public bool IsSummon => SummonedBy != null || CreatedBySpell > 0;
    public uint? CreatedBySpell { get; set; }
    public float[]? Rotation { get; set; }
    public byte? GameObjectState { get; set; }
    /// <summary>It sat on a vehicle (or a transport) when it came in sight.</summary>
    public bool IsPassenger { get; set; }
    /// <summary>The creature it sat on when it came in sight, null = none.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public UniversalGuid? RidesOn { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public int RideSeat { get; set; }
    /// <summary>How many times it came in sight without being spawned at that moment.</summary>
    public int TimesInRange { get; set; }
    /// <summary>How far from the player (along the ground) it was each time it came in sight so, with the map; only
    /// the times when the place of the player was known just then.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public List<(int Map, float Distance)>? SeenFrom { get; set; }
    /// <summary>What its template gives a creature, as it was when it was created the first time.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public SniffCreatureLook? Look { get; set; }
    /// <summary>The first look of a creature which was alive, out of combat and already there. Null = never seen so.</summary>
    public SniffCreatureState? State { get; set; }
}
