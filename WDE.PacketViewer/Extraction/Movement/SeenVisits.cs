using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>A creature came to something.</summary>
/// <param name="Packet">of the move</param>
/// <param name="Creature">who came</param>
/// <param name="Target">the guid of the thing</param>
/// <param name="Look">where it stood then, and that it turned to the thing. null = it did not turn</param>
public readonly record struct Visit(int Packet, string Creature, string Target, FacedPlace.Look? Look);

/// <summary>All creatures of an entry stop at the same distance from it: a script sends them to it, no matter where it stands.</summary>
/// <param name="Target">what it is</param>
/// <param name="Yards">between them and it, null = not known</param>
/// <param name="Visits">in the order of time</param>
/// <param name="IsUnseen">the client never knew it, e.g. an invisible one: only the turns of the creatures tell of it</param>
public sealed record VisitedTarget(SpellTargetEntry Target, float? Yards, IReadOnlyList<Visit> Visits, bool IsUnseen)
{
    /// <summary>From how far away somebody came, in a straight line in yards. null = not known</summary>
    public float? Farthest { get; init; }

    /// <summary>All go to one and the same thing from so far away that no script would look for the closest one: it knows the place.</summary>
    public bool IsOnePlace => !IsUnseen && Farthest > FarSearch && Visits.All(v => v.Target == Visits[0].Target);

    /// <summary>In yards.</summary>
    private const float FarSearch = 100;

    /// <summary>In yards: scripts mostly send them so close to a thing.</summary>
    private const float UsualYards = 1;

    /// <summary>Where the unseen ones are. (About there when nobody came from two sides.)</summary>
    public IEnumerable<UnseenPlace> UnseenPlaces => !IsUnseen ? [] :
        Visits.GroupBy(v => v.Target).Select(g => (Visit: g.First(), Place: FacedPlace.PlaceOf([.. g.Select(v => v.Look).OfType<FacedPlace.Look>()], Yards ?? UsualYards)))
            .Where(g => g.Place != null).Select(g => new UnseenPlace(g.Visit.Creature, g.Place!.Value));
}

/// <param name="Visitor">the guid of a creature which goes there</param>
/// <param name="At">the thing</param>
public readonly record struct UnseenPlace(string Visitor, ScenePosition At);

/// <summary>Where the creatures of an entry go.</summary>
/// <param name="Moves">all of them</param>
/// <param name="Targets">the most visited first</param>
/// <param name="Returns">the packets of the moves which bring a creature back to its own place</param>
public sealed record EntryVisits(int Moves, IReadOnlyList<VisitedTarget> Targets, IReadOnlySet<int> Returns)
{
    private readonly Dictionary<int, VisitedTarget> targetOf = TargetsByPacket(Targets);

    private static Dictionary<int, VisitedTarget> TargetsByPacket(IReadOnlyList<VisitedTarget> targets)
    {
        var result = new Dictionary<int, VisitedTarget>();
        foreach (var target in targets)
            foreach (var visit in target.Visits)
                result.TryAdd(visit.Packet, target);
        return result;
    }

    /// <param name="packet">of the move</param>
    /// <returns>null = it goes somewhere else</returns>
    public VisitedTarget? Of(int packet) => targetOf.GetValueOrDefault(packet);

    /// <param name="guid">to which a creature turns</param>
    /// <returns>null = they go to nothing with this guid</returns>
    public VisitedTarget? OfThing(string guid) => Targets.FirstOrDefault(t => t.Visits.Any(v => v.Target == guid));

    /// <summary>They neither wander nor have paths: most of their moves go to these things.</summary>
    public bool AreItsWay => targetOf.Count * 2 >= Moves;
}

/// <summary>Finds creatures which a script sends to an object or to another creature, often an invisible one. The places look like random ones, or like the points of a path.</summary>
public sealed class SeenVisits
{
    /// <summary>In yards.</summary>
    private const float Near = 4, SameDistance = 0.15f, SamePlace = 0.5f;
    private const int FewestVisits = 4, FewestPlaces = 3, FewestTurns = 3;
    /// <summary>In percent: of the moves which end near such a thing, and of all moves.</summary>
    private const int MostOfNear = 60, SomeOfAll = 20;
    /// <summary>It turns when it is there.</summary>
    private const int TurnMs = 1000;

    private readonly record struct Cell(int Map, int X, int Y);
    private readonly record struct Standing(string Guid, SpellTargetEntry Target, ScenePosition At);
    private readonly record struct Move(SniffEvent Event, ScenePosition End, SniffEvent? Turn);
    private readonly record struct NearVisit(Move Move, Standing Thing, float Yards);

    private readonly Dictionary<uint, EntryVisits> entries = [];
    private readonly Dictionary<Cell, List<Standing>> standing = [];
    private readonly IReadOnlyDictionary<string, SniffObjectInfo> objects;
    private readonly IReadOnlyDictionary<string, UniversalGuid> unseen;

    /// <returns>null = they go to nothing special</returns>
    public EntryVisits? Of(uint entry) => entries.GetValueOrDefault(entry);

    /// <param name="eventsByGuid">of the sniff</param>
    /// <param name="objects">of the sniff</param>
    /// <param name="unseen">to what creatures turned though the client did not know it</param>
    public SeenVisits(ILookup<string, SniffEvent> eventsByGuid, IReadOnlyDictionary<string, SniffObjectInfo> objects, IReadOnlyDictionary<string, UniversalGuid> unseen)
    {
        (this.objects, this.unseen) = (objects, unseen);
        var moves = new Dictionary<uint, List<Move>>();
        foreach (var events in eventsByGuid)
            if (objects.GetValueOrDefault(events.Key) is { IsCreature: true, Entry: > 0 } mover)
                AddMoves(moves, mover.Entry, [.. events]);
        if (moves.Values.All(m => m.Count < FewestTurns))
            return;
        foreach (var (guid, thing) in objects)
            if (SpellTargetFinder.EntryOf(thing) is { Kind: not SpellTargetKind.Player } target && !thing.EventCounts.ContainsKey(SniffEventType.Move) && !thing.EventCounts.ContainsKey(SniffEventType.MoveRandom)
                && ScenePosition.Of(thing.FirstPosition) is { } at)
                Add(CellOf(thing.Map, at), new Standing(guid, target, at));
        foreach (var (entry, all) in moves)
            if (Find(entry, all) is { Count: > 0 } targets)
                entries[entry] = new EntryVisits(all.Count, targets, ReturnsOf(all, targets));
    }

    /// <summary>Between the things each creature comes back to a place of its own.</summary>
    private HashSet<int> ReturnsOf(List<Move> moves, List<VisitedTarget> targets)
    {
        var visits = targets.SelectMany(t => t.Visits).Select(v => v.Packet).ToHashSet();
        var returns = new HashSet<int>();
        foreach (var ofOne in moves.Where(m => !visits.Contains(m.Event.Packet)).GroupBy(m => m.Event.Guid!))
        {
            var others = ofOne.ToList();
            var first = ScenePosition.Of(objects[ofOne.Key].HomePosition);
            foreach (var move in others)
                if (first is { } home && OnGround(home, move.End) < SamePlace || others.Exists(other => other != move && OnGround(other.End, move.End) < SamePlace))
                    returns.Add(move.Event.Packet);
        }
        return returns;
    }

    private void Add(Cell cell, Standing thing)
    {
        if (!standing.TryGetValue(cell, out var there))
            standing[cell] = there = [];
        there.Add(thing);
    }

    private static Cell CellOf(int? map, ScenePosition at) => new(map ?? 0, (int)MathF.Floor(at.X / Near), (int)MathF.Floor(at.Y / Near));

    private static void AddMoves(Dictionary<uint, List<Move>> moves, uint entry, List<SniffEvent> events)
    {
        for (int i = 0; i < events.Count; ++i)
        {
            if (events[i] is not { Type: SniffEventType.Move or SniffEventType.MoveRandom, InCombat: not true } move || ScenePosition.Of(move.Position) is not { } end)
                continue;
            if (!moves.TryGetValue(entry, out var all))
                moves[entry] = all = [];
            all.Add(new Move(move, end, TurnAfter(events, i)));
        }
    }

    private static SniffEvent? TurnAfter(List<SniffEvent> events, int move)
    {
        var arrival = events[move].TimeMs + (events[move].DurationMs ?? 0);
        for (int i = move + 1; i < events.Count && events[i].TimeMs <= arrival + TurnMs; ++i)
            if (events[i].Type is SniffEventType.Move or SniffEventType.MoveRandom)
                return null;
            else if (events[i] is { Type: SniffEventType.Turn, Target: not null, Orientation: not null } turn)
                return turn;
        return null;
    }

    private List<VisitedTarget> Find(uint entry, List<Move> moves)
    {
        var found = new List<VisitedTarget>();
        foreach (var turns in moves.Where(m => m.Turn != null && !objects.ContainsKey(m.Turn.Target!)).GroupBy(m => unseen.TryGetValue(m.Turn!.Target!, out var guid) ? SpellTargetFinder.EntryOf(guid) : null))
            if (turns.Key is { Kind: not SpellTargetKind.Player } target && turns.Count() >= FewestTurns)
            {
                List<Visit> visits = [.. turns.Select(m => new Visit(m.Event.Packet, m.Event.Guid!, m.Turn!.Target!, new FacedPlace.Look(m.End, m.Turn.Orientation!.Value)))];
                found.Add(new VisitedTarget(target, FacedPlace.YardsOf(visits.GroupBy(v => v.Target).Select(g => g.Select(v => v.Look!.Value).ToList())), visits, true) { Farthest = turns.Max(m => SceneRoute.YardsOf(m.Event)) });
            }
        var self = new SpellTargetEntry(SpellTargetKind.Creature, entry);
        foreach (var near in moves.SelectMany(NearestOfEach).Where(v => v.Thing.Target != self).GroupBy(v => v.Thing.Target))
            if (VisitsOf([.. near.OrderBy(v => v.Yards)], moves.Count) is { } visits)
                found.Add(new VisitedTarget(near.Key, visits[visits.Count / 2].Yards, [.. visits.OrderBy(v => v.Move.Event.Packet).Select(VisitOf)], false) { Farthest = visits.Max(v => SceneRoute.YardsOf(v.Move.Event)) });
        return [.. found.OrderByDescending(f => f.Visits.Count)];
    }

    /// <param name="near">in the order of their distance</param>
    /// <param name="moves">all of the entry</param>
    /// <returns>null = they only come by</returns>
    private static List<NearVisit>? VisitsOf(List<NearVisit> near, int moves)
    {
        if (AtSameDistance(near) is { } same && same.Count >= FewestVisits && Amounts.IsAtLeast(same.Count, moves, SomeOfAll) && HasSeveralPlaces(same))
            return same;
        return near.FindAll(TurnsToIt) is { Count: >= FewestTurns } turns ? turns : null;
    }

    private static bool TurnsToIt(NearVisit near) => near.Move.Turn?.Target == near.Thing.Guid;

    private static Visit VisitOf(NearVisit near) => new(near.Move.Event.Packet, near.Move.Event.Guid!, near.Thing.Guid,
        TurnsToIt(near) ? new FacedPlace.Look(near.Move.End, near.Move.Turn!.Orientation!.Value) : null);

    /// <summary>The nearest object of each entry around the end of the move.</summary>
    private IEnumerable<NearVisit> NearestOfEach(Move move)
    {
        var center = CellOf(objects[move.Event.Guid!].Map, move.End);
        var nearest = new Dictionary<SpellTargetEntry, NearVisit>();
        for (int x = -1; x <= 1; ++x)
            for (int y = -1; y <= 1; ++y)
                foreach (var thing in standing.GetValueOrDefault(center with { X = center.X + x, Y = center.Y + y }) ?? [])
                    if (MathF.Abs(thing.At.Z - move.End.Z) <= Near && OnGround(thing.At, move.End) is <= Near and var yards && (!nearest.TryGetValue(thing.Target, out var best) || yards < best.Yards))
                        nearest[thing.Target] = new NearVisit(move, thing, yards);
        return nearest.Values;
    }

    private static float OnGround(ScenePosition a, ScenePosition b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <param name="near">in the order of their distance</param>
    /// <returns>null = each stops somewhere else, so they only come by</returns>
    private static List<NearVisit>? AtSameDistance(List<NearVisit> near)
    {
        var (first, count) = (0, 0);
        for (int from = 0, to = 0; from < near.Count; ++from)
        {
            while (to < near.Count && near[to].Yards - near[from].Yards <= SameDistance)
                ++to;
            if (to - from > count)
                (first, count) = (from, to - from);
        }
        return Amounts.IsAtLeast(count, near.Count, MostOfNear) ? near.GetRange(first, count) : null;
    }

    /// <summary>One place next to a thing can be a coincidence.</summary>
    private static bool HasSeveralPlaces(List<NearVisit> visits)
    {
        var places = new List<ScenePosition>();
        foreach (var visit in visits)
            if (!places.Exists(p => OnGround(p, visit.Move.End) < SamePlace))
            {
                places.Add(visit.Move.End);
                if (places.Count == FewestPlaces)
                    return true;
            }
        return false;
    }
}
