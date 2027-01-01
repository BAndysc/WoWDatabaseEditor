using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Reads the steps of a scene from the events of its actors, in one pass over the sniff.</summary>
internal sealed class SceneStepReader
{
    /// <summary>Radians.</summary>
    private const float SameFacing = 0.05f;
    /// <summary>A cast can end so much later than its cast time.</summary>
    private const int LateMs = 500;
    /// <summary>The packet of the first line of an actor can come so much before the one with the actor.</summary>
    private const int SpawnAfterLineMs = 1000;

    private readonly record struct Facing(string? Target, float? Orientation)
    {
        public bool IsSame(Facing other) => Target == other.Target &&
            (Target != null || Orientation is { } old && other.Orientation is { } now && MathF.Abs(MathF.IEEERemainder(old - now, MathF.Tau)) < SameFacing);
    }

    /// <summary>What is known of an actor up to the current event.</summary>
    private sealed class ActorState
    {
        /// <summary>In the time of the sniff, also before the scene.</summary>
        public long? SpawnedAt { get; set; }
        /// <summary>In the time of the scene, null = it was there from the start.</summary>
        public long? AppearedAt { get; set; }
        /// <summary>In the time of the sniff: it went away after the scene, and nobody killed it.</summary>
        public long? LeftAt { get; set; }
        public bool IsGone { get; set; }
        /// <summary>null = not known since its last move.</summary>
        public Facing? Facing { get; set; }
        public HashSet<uint> Casts { get; } = [];
        /// <summary>The casts with a start whose end did not come yet, by the spell: when they began in the sniff.</summary>
        public Dictionary<uint, List<long>> Going { get; } = [];
        /// <summary>The spells which its casts trigger.</summary>
        public HashSet<uint> Triggered { get; } = [];
        public HashSet<uint> Auras { get; } = [];
    }

    private readonly IReadOnlyList<SniffEvent> events;
    private readonly Dictionary<string, ActorState> actors;
    private readonly IReadOnlyDictionary<string, SniffObjectInfo> objects;
    private readonly IDbcSpellService spells;
    private readonly string? mainActor;
    private readonly PlayerTrack? player;
    private readonly SeenVisits? visits;
    private readonly List<SceneStep> steps = [];
    /// <summary>Who came before anybody did something.</summary>
    private readonly List<SniffEvent> early = [];
    /// <summary>The same for those whom a spell summoned, without the main actor.</summary>
    private readonly List<SniffEvent> earlyOfSpells = [];
    /// <summary>In the time of the sniff, null = nobody did anything yet.</summary>
    private long? start;
    private long lastTime;

    private SceneStepReader(IReadOnlyList<SniffEvent> events, IEnumerable<string> actors, IReadOnlyDictionary<string, SniffObjectInfo> objects, IDbcSpellService spells, string? mainActor, PlayerTrack? player, SeenVisits? visits)
    {
        this.events = events;
        this.actors = actors.ToDictionary(a => a, _ => new ActorState());
        this.objects = objects;
        this.spells = spells;
        this.mainActor = mainActor;
        this.player = player;
        this.visits = visits;
    }

    /// <param name="events">of the sniff</param>
    /// <param name="actors">of the scene</param>
    /// <param name="objects">of the sniff</param>
    /// <param name="fromPacket">the first of the scene</param>
    /// <param name="toPacket">the last of the scene</param>
    /// <param name="spells">of the client</param>
    /// <param name="mainActor">summons the actors with an unknown summoner, null = summons are no steps</param>
    /// <param name="startMs">of the scene, in the time of the sniff, null = it starts with its first step</param>
    /// <param name="player">where the player is, null = not known</param>
    /// <param name="visits">to what the creatures go, null = not known</param>
    public static List<SceneStep> Read(IReadOnlyList<SniffEvent> events, IReadOnlySet<string> actors, IReadOnlyDictionary<string, SniffObjectInfo> objects,
        int fromPacket, int toPacket, IDbcSpellService spells, string? mainActor, long? startMs = null, PlayerTrack? player = null, SeenVisits? visits = null)
    {
        var reader = new SceneStepReader(events, actors, objects, spells, mainActor, player, visits) { start = startMs };
        var interrupted = InterruptedCasts(events, actors, fromPacket, toPacket, spells);
        var endedAuras = SceneAuras.EndedByScript(events, actors, fromPacket, toPacket, spells);
        foreach (var e in events)
        {
            if (e.Guid == null || !reader.actors.TryGetValue(e.Guid, out var actor))
                continue;
            if (e.Type is SniffEventType.Spawn or SniffEventType.InRange)
                actor.IsGone = false;
            if (e.Type == SniffEventType.Spawn)
                actor.SpawnedAt = e.TimeMs;
            else if (e is { Type: SniffEventType.AuraApplied, Spell: { } applied })
                actor.Auras.Add(applied);
            else if (e is { Type: SniffEventType.AuraRemoved, Spell: { } removed })
                actor.Auras.Remove(removed);
            else if (e.Type is SniffEventType.Death or SniffEventType.Despawn && !actor.IsGone)
            {
                actor.IsGone = true;
                if (e.Type == SniffEventType.Despawn && e.Packet > toPacket)
                    actor.LeftAt = e.TimeMs;
            }
            if (e.Packet >= fromPacket && e.Packet <= toPacket && e.Entry != null && !(e.Type == SniffEventType.SpellCastStart && interrupted.Contains(e.Packet)))
                reader.Add(e, actor, e is { Type: SniffEventType.AuraRemoved, Spell: { } gone } && endedAuras.Contains(new EndedAura(e.Packet, e.Guid, gone)));
        }
        reader.AddEarlySummons();
        reader.MarkEarlySpawns();
        reader.AddStays();
        return reader.steps;
    }

    /// <summary>The creature begins the same cast again before the first one can end, e.g. because a player clicks it again: only the last one is a step.</summary>
    /// <returns>the packets of their starts</returns>
    private static HashSet<int> InterruptedCasts(IReadOnlyList<SniffEvent> events, IReadOnlySet<string> actors, int fromPacket, int toPacket, IDbcSpellService spells)
    {
        var interrupted = new HashSet<int>();
        var going = new Dictionary<(string Caster, uint Spell), SniffEvent>();
        foreach (var e in events)
        {
            if (e.Packet < fromPacket || e.Packet > toPacket || e is not { Guid: { } caster, Spell: { } spell, Type: SniffEventType.SpellCastStart or SniffEventType.SpellCast } || !actors.Contains(caster))
                continue;
            if (e.Type == SniffEventType.SpellCast)
            {
                going.Remove((caster, spell));
                continue;
            }
            if (going.TryGetValue((caster, spell), out var before) && before.Target == e.Target && spells.GetSpellCastingTime(spell) is { } castTime && e.TimeMs - before.TimeMs < castTime.TotalMilliseconds)
                interrupted.Add(before.Packet);
            going[(caster, spell)] = e;
        }
        return interrupted;
    }

    private void Add(SniffEvent e, ActorState actor, bool endsAura)
    {
        if (e.Type == SniffEventType.Spawn)
        {
            AddSpawn(e, actor);
            return;
        }
        switch (endsAura ? SceneStepKind.RemoveAura : SceneBuilder.KindOf(e))
        {
            case null:
            case SceneStepKind.Faction or SceneStepKind.AddNpcFlags or SceneStepKind.AddUnitFlags when events.BecomesAnotherAt(e):
            case SceneStepKind.Despawn when LeavesWithVehicle(e):
            case SceneStepKind.Faction when ChangesHands(e):
            case SceneStepKind.Turn when !Turns(e, actor):
            case SceneStepKind.Cast when !IsOwnCast(e, actor):
                break;
            case SceneStepKind.AddNpcFlags:
                AddFlags(e, SceneStepKind.AddNpcFlags, SceneStepKind.RemoveNpcFlags);
                break;
            case SceneStepKind.AddUnitFlags:
                AddFlags(e, SceneStepKind.AddUnitFlags, SceneStepKind.RemoveUnitFlags);
                break;
            case { } kind:
                if (kind is SceneStepKind.Move or SceneStepKind.Teleport)
                    actor.Facing = null;
                steps.Add(StepOf(e, kind, actor));
                break;
        }
    }

    /// <summary>The core changes them when the last seat is taken, and when it is free again.</summary>
    private const uint SeatFlags = (uint)(GameDefines.NpcFlags.SpellClick | GameDefines.NpcFlags.PlayerVehicle);

    /// <summary>Somebody takes control of the creature or lets it go: it gets the faction of the master, or its own one again, and no script does that.</summary>
    private bool ChangesHands(SniffEvent e)
    {
        var isOwnFaction = e.Type != SniffEventType.FactionChanged || objects.GetValueOrDefault(e.Guid!)?.Look?.Faction == e.Id;
        for (int i = events.FirstAt(e.TimeMs - SceneBuilder.SameMomentMs); i < events.Count && events[i].TimeMs <= e.TimeMs + SceneBuilder.SameMomentMs; ++i)
            if (events[i] is { Type: SniffEventType.AuraApplied or SniffEventType.AuraRemoved, Spell: { } aura } change && (change.Type == SniffEventType.AuraApplied || isOwnFaction) && change.Guid == e.Guid && (spells.IsBoarding(aura) || spells.IsCharm(aura)))
                return true;
        return false;
    }

    /// <summary>From the despawn of the riders to the one of the vehicle: the core removes one after the other.</summary>
    private const int LeaveTogetherMs = 1000;

    /// <summary>Riders which come with a vehicle go with it: only the vehicle needs a script for it.</summary>
    private bool LeavesWithVehicle(SniffEvent e) => objects.GetValueOrDefault(e.Guid!) is { RidesOn: { } on } rider && on.ToHexString() is var vehicle && actors.ContainsKey(vehicle)
        && objects.GetValueOrDefault(vehicle) is { DespawnPacket: { } gone } ofVehicle
        && (gone == e.Packet || ofVehicle.FirstPacket == rider.FirstPacket && events.TimeOfPacket(gone) is { } goneAt && Math.Abs(goneAt - e.TimeMs) <= LeaveTogetherMs);

    private void AddSpawn(SniffEvent e, ActorState actor)
    {
        if (start is { } sceneStart)
        {
            var since = e.TimeMs - sceneStart;
            actor.AppearedAt = since;
            if (steps.Find(s => s.Actor == e.Guid) is { AppearedAt: null, Time: var firstLine } && since - firstLine <= SpawnAfterLineMs)
            {
                actor.AppearedAt = firstLine;
                foreach (var step in steps)
                    if (step.Actor == e.Guid)
                        step.AppearedAt = firstLine;
            }
        }
        else if (e.Guid != mainActor && objects.GetValueOrDefault(e.Guid!)?.CreatedBySpell is > 0)
            earlyOfSpells.Add(e);
        if (SummonerOf(e) is not { } summoner)
            return;
        if (start == null)
            early.Add(e);
        else
            steps.Add(SummonOf(e, summoner, lastTime = TimeOf(e)));
    }

    /// <summary>They get a time before the first step.</summary>
    private void AddEarlySummons()
    {
        if (start is { } first)
            steps.InsertRange(0, early.Select(e => SummonOf(e, SummonerOf(e)!, e.TimeMs - first)));
    }

    /// <summary>A spell brought them just before the first step, which is mostly their own.</summary>
    private void MarkEarlySpawns()
    {
        if (start is not { } first)
            return;
        foreach (var spawn in earlyOfSpells)
            foreach (var step in steps)
                if (step.Actor == spawn.Guid)
                    step.AppearedAt ??= spawn.TimeMs - first;
    }

    /// <summary>Scripts have whole seconds.</summary>
    private void AddStays()
    {
        foreach (var step in steps)
            if (step.SummonedActor is { } summoned && actors[summoned] is { LeftAt: { } left, SpawnedAt: { } spawned })
                step.StaysMs = StayOf(spawned, left);
    }

    /// <summary>How long a script has to let it stay.</summary>
    /// <returns>null = it was not seen how it left</returns>
    public static int? StayOf(long spawnedMs, long? leftMs) =>
        leftMs is { } left ? Math.Max(1, (int)Math.Round((left - spawnedMs) / (double)Amounts.MsPerSecond)) * Amounts.MsPerSecond : null;

    /// <returns>The actor which summons it, null = no script does: a spell summons on its own.</returns>
    private string? SummonerOf(SniffEvent spawn)
    {
        if (mainActor == null || spawn.Guid == mainActor || spawn.Position == null || objects.GetValueOrDefault(spawn.Guid!) is not { CreatedBySpell: null or 0 } summoned)
            return null;
        return summoned.SummonedBy is { } summoner && actors.ContainsKey(summoner) && objects.ContainsKey(summoner) ? summoner
            : start == null ? mainActor : SceneStandIn.Of(steps, mainActor, TimeOf(spawn), guid => actors.TryGetValue(guid, out var other) && other.IsGone, spawn.Guid);
    }

    private SceneStep SummonOf(SniffEvent spawn, string summoner, long time)
    {
        var summoned = objects[spawn.Guid!];
        return new SceneStep
        {
            Kind = SceneStepKind.Summon, Entry = objects[summoner].Entry, Actor = summoner, Time = time, Packet = spawn.Packet,
            Id = spawn.Entry!.Value, SummonedActor = spawn.Guid, IsSummonerUnknown = summoned.SummonedBy == null,
            Position = spawn.Position, Orientation = spawn.Orientation ?? summoned.FirstOrientation, TargetsSelf = true
        };
    }

    private static bool Turns(SniffEvent e, ActorState actor)
    {
        var facing = new Facing(e.Target, e.Orientation);
        if (actor.Facing is { } before && before.IsSame(facing))
            return false;
        actor.Facing = facing;
        return true;
    }

    /// <summary>The flags which come and which go are a step each.</summary>
    private void AddFlags(SniffEvent e, SceneStepKind adds, SceneStepKind removes)
    {
        if (e.OldValue is not { } old)
            return;
        var (before, after) = ((uint)old, e.Id ?? 0);
        var ofCore = adds == SceneStepKind.AddNpcFlags && ((before ^ after) & SeatFlags) != 0 && ChangesHands(e) ? SeatFlags : 0;
        Add(removes, before & ~after & ~ofCore);
        Add(adds, after & ~before & ~ofCore);

        void Add(SceneStepKind change, uint flags)
        {
            if (flags != 0)
                steps.Add(new SceneStep { Kind = change, Entry = e.Entry!.Value, Actor = e.Guid, Time = lastTime = TimeOf(e), Packet = e.Packet, Id = flags, TargetsSelf = true });
        }
    }

    /// <summary>Whether a script casts it, and not another spell; the end of a cast belongs to its start.</summary>
    private bool IsOwnCast(SniffEvent e, ActorState actor)
    {
        var spell = e.Spell ?? 0;
        if (spell == CombatObserver.SpellDazed || e.ByPlayer == true)
            return false;
        actor.Casts.Add(spell);
        if (e.Triggered == true && IsOfAura(spell, actor))
            return false;
        if (e.TriggeredBy is { } parent && !IsOfOwnSpawn(e, parent, actor) || actor.Triggered.Contains(spell) || EndsKnownCast(e, spell, actor))
            return false;
        if (spells.Exists(spell))
            for (int i = 0, count = spells.GetSpellEffectsCount(spell); i < count; ++i)
                if (spells.GetSpellEffectTriggerSpell(spell, i) is var child && child != 0 && child != spell)
                    actor.Triggered.Add(child);
        return true;
    }

    /// <summary>One of its auras casts it, e.g. every few seconds.</summary>
    private bool IsOfAura(uint spell, ActorState actor)
    {
        foreach (var aura in actor.Auras)
            if (spells.CastsAgainAndAgain(aura, spell))
                return true;
        return false;
    }

    /// <summary>Its script does it when it spawns: the spell which summons it is still going on.</summary>
    private static bool IsOfOwnSpawn(SniffEvent e, uint parent, ActorState actor) =>
        !actor.Casts.Contains(parent) && actor.SpawnedAt is { } spawn && e.TimeMs - spawn <= SceneBuilder.SameMomentMs;

    private bool EndsKnownCast(SniffEvent e, uint spell, ActorState actor)
    {
        if (!actor.Going.TryGetValue(spell, out var going))
            actor.Going[spell] = going = [];
        if (e.Type != SniffEventType.SpellCast)
        {
            going.Add(e.TimeMs);
            return false;
        }
        var longest = (spells.GetSpellCastingTime(spell)?.TotalMilliseconds ?? 0) + LateMs;
        going.RemoveAll(begun => e.TimeMs - begun > longest);
        if (going.Count == 0)
            return false;
        going.RemoveAt(0);
        return true;
    }

    private SceneStep StepOf(SniffEvent e, SceneStepKind kind, ActorState actor)
    {
        var info = objects.GetValueOrDefault(e.Guid!);
        var targetGuid = e.Target ?? HitAtPlace(e, kind);
        var target = targetGuid != null ? objects.GetValueOrDefault(targetGuid) : null;
        var isMove = kind == SceneStepKind.Move;
        var toPlayer = isMove && SceneRoute.EndsAtPlayer(e, player);
        var visited = visits?.Of(e.Entry!.Value);
        var goal = SceneGoal.Of(isMove ? visited?.Of(e.Packet) : kind == SceneStepKind.Turn && e.Target is { } faced ? visited?.OfThing(faced) : null);
        var toHome = isMove && visited is { AreItsWay: true } && visited.Returns.Contains(e.Packet);
        var hasPlace = !toPlayer && goal == null && !toHome;
        // (the points of a path are places of the map)
        var isOnMap = isMove && hasPlace && e.Transport == null;
        var route = isOnMap ? SceneRoute.Of(e) : null;
        var relative = isOnMap && route == null ? SceneRoute.RelativeMoveOf(e, info) : null;
        return new SceneStep
        {
            Kind = kind, Entry = e.Entry!.Value, Actor = e.Guid, AppearedAt = actor.AppearedAt, Time = lastTime = TimeOf(e), Packet = e.Packet, Id = IdOf(e, kind, info),
            Text = e.Text, Voice = kind == SceneStepKind.Talk ? e.Sound ?? 0 : 0, ChatType = e.ChatType, Language = e.Language,
            Position = e.Position, Equipment = e.Equipment, IsUsualEquipment = e.Equipment != null && e.Equipment == info?.Look?.Equipment,
            Orientation = isMove ? SceneBuilder.FacingAfter(e, target) : kind is SceneStepKind.Turn or SceneStepKind.Teleport ? e.Orientation : null,
            Previous = kind is SceneStepKind.StandState or SceneStepKind.EmoteState or SceneStepKind.Faction ? (uint)(e.OldValue ?? 0) : 0,
            Route = route, StraightWay = isOnMap && route == null && relative?.Direction != RelativeDirection.Up ? SceneRoute.WayOf(e) : null,
            OnTransport = isMove && e.Transport != null, ToPlayer = toPlayer, Goal = goal, ToHome = toHome, Relative = relative, Distance = isMove ? SceneRoute.YardsOf(e) : null, Rise = isMove ? SceneRoute.RiseOf(e) : null,
            MovesMs = isMove ? (int)(e.DurationMs ?? 0) : 0,
            PausesMs = isMove ? (int)(e.PausesMs ?? 0) : 0,
            Runs = isMove && SceneRoute.SpeedOf(e) > SceneBuilder.FastestWalkOf(info),
            Jump = kind == SceneStepKind.Jump ? JumpOf(e) : null,
            TargetsSelf = targetGuid == null || targetGuid == e.Guid,
            TargetsPlayer = target?.ObjectType == UniversalHighGuid.Player,
            TargetEntry = target is { Entry: > 0, ObjectType: UniversalHighGuid.Creature or UniversalHighGuid.Vehicle } ? target.Entry : null
        };
    }

    /// <summary>The spell goes to a place, and the sniff tells only who was there.</summary>
    private string? HitAtPlace(SniffEvent e, SceneStepKind kind) =>
        kind == SceneStepKind.Cast && e is { Position: not null, Targets: { } hit, Spell: { } spell } && spells.NeedsPlace(spell) ? hit.FirstOrDefault(guid => guid != e.Guid) : null;

    private static uint IdOf(SniffEvent e, SceneStepKind kind, SniffObjectInfo? actor) => kind switch
    {
        SceneStepKind.Cast or SceneStepKind.RemoveAura => e.Spell ?? 0,
        SceneStepKind.Emote or SceneStepKind.Talk => (uint)(e.Emote ?? 0),
        SceneStepKind.Sound => e.Sound ?? 0,
        SceneStepKind.Teleport => (uint)Math.Max(actor?.Map ?? 0, 0),
        SceneStepKind.StandState or SceneStepKind.EmoteState or SceneStepKind.AnimKit or SceneStepKind.AnimKitState or SceneStepKind.UpdateTemplate => e.Id ?? 0,
        // (0 = back to its own: the one at first sight, a later one can be of the scene)
        SceneStepKind.Faction => actor?.Look?.Faction == e.Id ? 0 : e.Id ?? 0,
        _ => 0
    };

    private static JumpSpeed? JumpOf(SniffEvent e) => e.DurationMs is { } inAir && e.Value is { } gravity
        ? JumpSpeed.Of(SceneRoute.SpeedOf(e) * inAir / MsInSecond, inAir / MsInSecond, (float)gravity)
        : null;

    private const float MsInSecond = 1000;

    private long TimeOf(SniffEvent e)
    {
        start ??= e.TimeMs;
        var time = e.TimeMs - start.Value;
        return time - lastTime < SceneBuilder.SameMomentMs ? lastTime : time;
    }
}
