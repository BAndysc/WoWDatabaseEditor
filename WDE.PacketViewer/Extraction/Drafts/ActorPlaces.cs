using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>What happens to an actor and is no step of the scene, but can be all what is left of a step of a script.</summary>
public enum ActorMomentKind : byte
{
    /// <summary>It got on a vehicle.</summary>
    Ride,
    /// <summary>A line in a language which the player does not understand.</summary>
    UnclearLine,
    /// <summary>An aura which it got in the moment of its spawn: nobody saw the creature yet, so the sniff has no cast.</summary>
    SpawnAura,
    /// <summary>Also to where it looks already.</summary>
    Turn,
    /// <summary>It begins to fight, whoever began it.</summary>
    Fight
}

/// <param name="Kind">what happens</param>
/// <param name="Entry">of the actor</param>
/// <param name="TimeMs">from the start of the scene</param>
/// <param name="Packet">which tells it</param>
/// <param name="Spell">of the aura, 0 = it is none</param>
public readonly record struct ActorMoment(ActorMomentKind Kind, uint Entry, long TimeMs, int Packet, uint Spell = 0);

/// <summary>A credit for a quest which the player got.</summary>
/// <param name="Creature">which counts</param>
/// <param name="TimeMs">from the start of the scene</param>
/// <param name="Packet">which tells it</param>
/// <param name="Spell">which gave it, null = something else did</param>
public readonly record struct SeenCredit(uint Creature, long TimeMs, int Packet, uint? Spell);

/// <summary>Where the actors of a scene are, at any moment of it.</summary>
public sealed class ActorPlaces
{
    /// <summary>One on another.</summary>
    private const int MaxVehicles = 4;

    private readonly record struct Actor(uint Entry, List<ActorWay> Ways);

    private readonly List<Actor> actors = new();
    /// <summary>Of each guid.</summary>
    private readonly Dictionary<string, long> deaths = new();
    /// <summary>When each guid was seen first, and if it had just spawned.</summary>
    private readonly Dictionary<string, (long TimeMs, bool Spawned)> appeared = new();
    /// <summary>The last thing each guid did.</summary>
    private readonly Dictionary<string, long> lastSeen = new();
    private readonly List<ActorMoment> moments = new();
    private readonly IReadOnlyDictionary<string, SniffObjectInfo> objects;
    private readonly ILookup<uint, string> guidsOf;
    private readonly long start;

    /// <summary>When the last packet of the range came, from the start of the scene. null = nobody told a range.</summary>
    public long? EndMs { get; init; }

    /// <summary>When each guid comes into sight and leaves it, in the order of time.</summary>
    private readonly Dictionary<string, List<(long TimeMs, bool IsThere)>> presence = new();

    /// <summary>The guids of the actors which only other players fight, see <see cref="StrangerFights"/>.</summary>
    public IReadOnlySet<string> FoughtByStrangers { get; init; } = new HashSet<string>();

    /// <summary>What the actors do in the sniff, but rather by something else than a script: e.g. a spell lets them jump.</summary>
    public IReadOnlyList<SceneStep> LeftOut { get; init; } = [];

    /// <summary>All credits in the range of the scene, also the ones which no script gives.</summary>
    public IReadOnlyList<SeenCredit> Credits { get; init; } = [];

    /// <summary>In yards, for everything but a yell.</summary>
    private const float HeardYards = 40;
    private const float YellYards = 100;
    /// <summary>In yards: farther away the player hears only some of the lines.</summary>
    public const float SurelyHeardYards = 25;
    /// <summary>Of the player who records the sniff, null = nobody told it.</summary>
    public PlayerTrack? Player { get; init; }
    /// <summary>The player is too far away from all of the entry to hear what they say without a yell. false = they hear it, or nobody knows.</summary>
    /// <param name="entry">who speaks</param>
    /// <param name="time">in the scene</param>
    /// <param name="yards">how far it is heard</param>
    public bool IsOutOfEarshot(uint entry, long time, float yards = HeardYards)
    {
        if (Player?.PlaceAt(start + time) is not { } ear)
            return false;
        var isFar = false;
        foreach (var actor in actors)
            if (actor.Entry == entry && PlaceOf(actor, time) is { } mouth)
            {
                if (mouth.DistanceTo(ear) <= yards)
                    return false;
                isFar = true;
            }
        return isFar;
    }

    /// <summary>What one of the entry says at that time is in the sniff.</summary>
    /// <param name="entry">of the speaker</param>
    /// <param name="time">in the scene</param>
    /// <param name="type">a yell is heard by everybody who sees the speaker</param>
    /// <returns>false = too far away, or nobody knows where they are</returns>
    public bool IsHeard(uint entry, long time, CreatureTextType? type)
    {
        if (Player?.PlaceAt(start + time) is not { } ear)
            return false;
        var yards = type is CreatureTextType.Yell or CreatureTextType.BossEmote ? YellYards : HeardYards;
        return IsWatchedAt(entry, time) && actors.Exists(a => a.Entry == entry && PlaceOf(a, time) is { } mouth && mouth.DistanceTo(ear) <= yards);
    }

    /// <param name="events">of the whole sniff</param>
    /// <param name="guids">of the actors</param>
    /// <param name="objects">all objects of the sniff by the guid</param>
    /// <param name="start">when the scene begins in the sniff</param>
    public ActorPlaces(IReadOnlyList<SniffEvent> events, IReadOnlyList<string> guids, IReadOnlyDictionary<string, SniffObjectInfo> objects, long start)
    {
        this.start = start;
        this.objects = objects;
        guidsOf = guids.Distinct().ToLookup(guid => objects[guid].Entry);
        var ways = new Dictionary<string, List<ActorWay>>();
        // a rider is where its vehicle is, its own place is the one on it. null = nobody knows on what it rides
        var vehicleOf = new Dictionary<string, string?>();
        foreach (var guid in guids)
            if (ways.TryAdd(guid, []))
            {
                actors.Add(new Actor(objects[guid].Entry, ways[guid]));
                if (objects[guid].IsPassenger)
                    vehicleOf[guid] = objects[guid].RidesOn is { } vehicle ? vehicle.ToHexString() : null;
            }
        foreach (var e in events)
        {
            if (e.Guid is not { } moved)
                continue;
            if (ways.ContainsKey(moved) && e.Type is not (SniffEventType.Despawn or SniffEventType.OutOfRange))
                lastSeen[moved] = e.TimeMs;
            if (ways.ContainsKey(moved) && e.Type is (SniffEventType.Spawn or SniffEventType.InRange or SniffEventType.Despawn or SniffEventType.OutOfRange))
                (presence.TryGetValue(moved, out var changes) ? changes : presence[moved] = []).Add((e.TimeMs, e.Type is SniffEventType.Spawn or SniffEventType.InRange));
            if (ways.ContainsKey(moved))
                switch (e.Type)
                {
                    case SniffEventType.Death when e.TimeMs >= start:
                        deaths.TryAdd(moved, e.TimeMs);
                        break;
                    case SniffEventType.VehicleEnter:
                        vehicleOf[moved] = e.Target;
                        if (e.TimeMs >= start)
                            Add(ActorMomentKind.Ride, e);
                        break;
                    case SniffEventType.Chat when e.UnclearText != null && e.TimeMs >= start:
                        Add(ActorMomentKind.UnclearLine, e);
                        break;
                    case SniffEventType.CombatEnter when e.TimeMs >= start:
                        Add(ActorMomentKind.Fight, e);
                        break;
                    case SniffEventType.Turn when e.TimeMs >= start:
                        Add(ActorMomentKind.Turn, e);
                        break;
                    case SniffEventType.AuraApplied when e.Spell is { } aura && appeared.TryGetValue(moved, out var came) && came.Spawned && e.TimeMs - came.TimeMs <= SceneBuilder.SameMomentMs:
                        Add(ActorMomentKind.SpawnAura, e, aura);
                        break;
                    case SniffEventType.VehicleExit:
                        vehicleOf.Remove(moved);
                        break;
                    case SniffEventType.Spawn or SniffEventType.InRange:
                        appeared.TryAdd(moved, (e.TimeMs, e.Type == SniffEventType.Spawn));
                        break;
                }
            if (ActorWay.Of(e) is not { } way)
                continue;
            if (ways.TryGetValue(moved, out var own) && !vehicleOf.ContainsKey(moved))
                own.Add(way);
            foreach (var rider in vehicleOf.Keys)
                if (IsCarriedBy(rider, moved))
                    ways[rider].Add(way);
        }

        // (a vehicle can ride on another one)
        bool IsCarriedBy(string rider, string vehicle)
        {
            var carrier = vehicleOf.GetValueOrDefault(rider);
            for (int depth = 0; carrier != null && depth < MaxVehicles; ++depth, carrier = CarrierOf(carrier))
                if (carrier == vehicle)
                    return true;
            return false;
        }

        string? CarrierOf(string guid) => vehicleOf.TryGetValue(guid, out var known) ? known : objects.GetValueOrDefault(guid)?.RidesOn is { } on ? on.ToHexString() : null;

        void Add(ActorMomentKind kind, SniffEvent e, uint spell = 0) => moments.Add(new ActorMoment(kind, objects[e.Guid!].Entry, e.TimeMs - start, e.Packet, spell));
    }

    /// <summary>When the only one of the entry did something the last time, also after the scene.</summary>
    /// <returns>null = there are several, or none</returns>
    public long? LastSeenOf(uint entry) => guidsOf[entry].Take(2).ToList() is [var only] && lastSeen.TryGetValue(only, out var last) ? last - start : null;

    /// <returns>the first one in this time, null = there is none</returns>
    public ActorMoment? MomentOf(uint entry, ActorMomentKind kind, long from, long until)
    {
        foreach (var moment in moments)
            if (moment.Kind == kind && moment.Entry == entry && moment.TimeMs >= from && moment.TimeMs <= until)
                return moment;
        return null;
    }

    /// <returns>the one closest to this time, null = there is none</returns>
    public ActorMoment? ClosestMomentOf(uint entry, ActorMomentKind kind, long time)
    {
        ActorMoment? closest = null;
        foreach (var moment in moments)
            if (moment.Kind == kind && moment.Entry == entry && (closest is not { } other || Math.Abs(moment.TimeMs - time) < Math.Abs(other.TimeMs - time)))
                closest = moment;
        return closest;
    }

    /// <returns>when it got one of the auras with its spawn, null = it did not</returns>
    public ActorMoment? SpawnAuraOf(uint entry, IReadOnlyList<uint> spells, long from, long until)
    {
        foreach (var moment in moments)
            if (moment.Kind == ActorMomentKind.SpawnAura && moment.Entry == entry && moment.TimeMs >= from && moment.TimeMs <= until && spells.Contains(moment.Spell))
                return moment;
        return null;
    }

    /// <returns>when the first actor of the entry spawns in the scene, null = one was there before, or nobody knows</returns>
    public long? SpawnOf(uint entry)
    {
        long? first = null;
        foreach (var guid in guidsOf[entry])
            if (!appeared.TryGetValue(guid, out var seen) || !seen.Spawned || seen.TimeMs < start)
                return null;
            else if (!(first < seen.TimeMs - start))
                first = seen.TimeMs - start;
        return first;
    }

    /// <summary>The range goes on until this time, and one of the entry is still in sight then: what it did would be in the sniff.</summary>
    public bool IsWatchedAt(uint entry, long time) => EndMs >= time && guidsOf[entry].Any(guid =>
        presence.TryGetValue(guid, out var changes) && changes.LastOrDefault(c => c.TimeMs - start <= time) is { IsThere: true });

    /// <summary>All actors of the entry fight with other players, not with the one who records the sniff.</summary>
    public bool IsFoughtByStrangers(uint entry) => guidsOf[entry].Any() && guidsOf[entry].All(FoughtByStrangers.Contains);

    /// <returns>when all actors of the entry are dead, null = some of them live on</returns>
    public long? DeathOf(uint entry)
    {
        long? last = null;
        foreach (var guid in guidsOf[entry])
            if (!deaths.TryGetValue(guid, out var death))
                return null;
            else if (!(last > death - start))
                last = death - start;
        return last;
    }

    /// <summary>Players control all actors of the entry in all of this time.</summary>
    /// <param name="entry">of the actors</param>
    /// <param name="from">in the scene</param>
    /// <param name="until">in the scene</param>
    public bool IsControlled(uint entry, long from, long until) => guidsOf[entry].Any()
        && guidsOf[entry].All(guid => objects[guid].Controlled.Exists(c => c.Contains(start + from) && c.Contains(start + until)));

    /// <summary>The entries with only one actor, and when that one dies.</summary>
    public IEnumerable<(uint Entry, long TimeMs)> Deaths => guidsOf.Where(g => !g.Skip(1).Any() && deaths.ContainsKey(g.First())).Select(g => (g.Key, deaths[g.First()] - start));

    /// <summary>Where the only one of the entry is when the scene begins, or when it appears.</summary>
    /// <returns>null = there are several, or it is not known</returns>
    public ScenePosition? StartOf(uint entry)
    {
        if (guidsOf[entry].Take(2).Count() != 1)
            return null;
        var actor = actors.Find(a => a.Entry == entry);
        return PlaceOf(actor, 0) ?? (actor.Ways is [var first, ..] ? first.PlaceAt(first.TimeMs) : null);
    }

    /// <summary>How long the only one of the entry lives, when it spawns and dies in the scene.</summary>
    /// <returns>null = it doesn't</returns>
    public int? LifeOf(uint entry) => guidsOf[entry].Take(2).Count() == 1 && SpawnOf(entry) is { } spawn && DeathOf(entry) is { } death ? (int)(death - spawn) : null;

    /// <summary>Between the closest creatures of the two entries.</summary>
    /// <param name="a">an entry</param>
    /// <param name="b">another one, or the same: then between two of its creatures</param>
    /// <param name="time">in the scene</param>
    /// <returns>null = where they are is not known</returns>
    public float? DistanceOf(uint a, uint b, long time)
    {
        float? closest = null;
        for (int i = 0; i < actors.Count; ++i)
            for (int j = 0; j < actors.Count; ++j)
                if (i != j && actors[i].Entry == a && actors[j].Entry == b && PlaceOf(actors[i], time) is { } from && PlaceOf(actors[j], time) is { } to &&
                    from.DistanceTo(to) is var distance && !(distance >= closest))
                    closest = distance;
        return closest;
    }

    /// <summary>One of the entry is there.</summary>
    /// <param name="entry">of the actor</param>
    /// <param name="place">to compare</param>
    /// <param name="time">in the scene</param>
    /// <param name="yards">so far away is still there</param>
    public bool IsAt(uint entry, ScenePosition place, long time, float yards) =>
        actors.Exists(a => a.Entry == entry && PlaceOf(a, time) is { } at && at.DistanceTo(place) <= yards);

    /// <summary>Of the two moments: a script looks for an actor at the start, or when the actor has to do something.</summary>
    public float? FarthestOf(uint a, uint b, long start, long time) => (DistanceOf(a, b, start), DistanceOf(a, b, time)) switch
    {
        ({ } first, { } then) => Math.Max(first, then),
        var (first, then) => first ?? then
    };

    private ScenePosition? PlaceOf(Actor actor, long time)
    {
        var at = start + time;
        ActorWay? last = null;
        foreach (var way in actor.Ways)
            if (way.TimeMs <= at)
                last = way;
            else
                break;
        return last?.PlaceAt(at);
    }
}
