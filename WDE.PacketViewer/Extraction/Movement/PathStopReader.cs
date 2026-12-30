using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>Finds what patrolling creatures do at the stops of their paths.</summary>
/// <param name="sniffs">where they were seen</param>
/// <param name="spells">of the client</param>
/// <param name="habitsOf">what all creatures of an entry do at their stops, null = not known</param>
internal sealed class PathStopReader(IReadOnlyList<SniffEventCollector> sniffs, IDbcSpellService spells, Func<uint, IReadOnlyList<StopHabit>>? habitsOf = null)
{
    /// <summary>Two stops this close are one.</summary>
    private const float SameStopYards = 1.5f;
    /// <summary>What comes so much before its end belongs to the way to it: the packets come a bit too early.</summary>
    private const int EarlyMs = 250;
    /// <summary>A step is a part of the stop when it is done in so many of the visits.</summary>
    private const float MostVisits = 0.6f;
    /// <summary>What it does as often between the stops goes by a timer, which only met them.</summary>
    private const float MostTimes = 0.7f;
    /// <summary>One visit proves nothing: the creature can do things by a timer, too.</summary>
    private const int FewestVisits = 2;
    /// <summary>The same step at different stops needs more of them.</summary>
    private const int FewestVisitsOfAll = 3;
    /// <summary>A step comes at the same time in each visit, a timer doesn't.</summary>
    private const int SameTimeMs = 1500;
    /// <summary>A turn so soon only gives the facing of the stop.</summary>
    private const int FacingMs = 1000;
    /// <summary>What it does more often in a visit goes by a timer, whether it stands there or not.</summary>
    private const int MostRepeats = 3;
    /// <summary>A scene has more than one step on its way.</summary>
    private const int FewestBusyStops = 2;
    /// <summary>In percent: at so many of its stops a scene does something.</summary>
    private const int MostStops = 60;
    /// <summary>In radians: it looks to the same side.</summary>
    private const float SameFacing = 0.1f;

    /// <summary>The creature was there once.</summary>
    /// <param name="Position">of the stop</param>
    /// <param name="Sniff">where it was seen</param>
    /// <param name="Steps">what it did</param>
    /// <param name="StayMs">how long it was there</param>
    /// <param name="Facing">where it looked as soon as it was there</param>
    private sealed record Visit(Vector3 Position, int Sniff, List<SceneStep> Steps, long StayMs, float? Facing = null);

    /// <param name="Sniff">where it was seen</param>
    /// <param name="Step">what was done</param>
    private readonly record struct SeenStep(int Sniff, SceneStep Step);

    /// <summary>The same thing in several visits; a line can be another one each time.</summary>
    /// <param name="Kind">what it does</param>
    /// <param name="Id">see <see cref="SceneStep.Id"/>, 0 for a line</param>
    /// <param name="Time">how many times it did the same before in the visit</param>
    private readonly record struct StepKey(SceneStepKind Kind, uint Id, int Time);

    private readonly Dictionary<int, IReadOnlyDictionary<string, SniffObjectInfo>> objects = [];

    /// <param name="units">one spawn, in each of its lives</param>
    /// <returns>only the stops where it does something</returns>
    public List<PathStop> Read(IReadOnlyList<SniffedObject> units) => ReadAll(units).Stops;

    /// <summary>What a creature does at its stops.</summary>
    /// <param name="Stops">the ones where it does something</param>
    /// <param name="Others">all else which it did where it does the same as at each stop: also at stops whose beginning or end nobody saw</param>
    private readonly record struct SeenStops(List<PathStop> Stops, IReadOnlyList<SniffPacket> Others);

    private SeenStops ReadAll(IReadOnlyList<SniffedObject> units)
    {
        var places = PlacesOf(units);
        var everywhere = StepsOfAllStops(places);
        // (what ends before it goes is a part of what began when it came)
        foreach (var habit in units.Count > 0 && habitsOf != null ? habitsOf(units[0].Entry) : [])
            if (!habit.IsBeforeLeaving)
                everywhere.TryAdd(new StepKey(habit.Step.Kind, habit.Step.Id, 1), habit.Ms);
        var stops = places.Select(visits => ToStop(visits, everywhere)).OfType<PathStop>().ToList();
        var unfinished = everywhere.Count == 0 ? [] : AtUnfinishedStops(units, everywhere.Keys.Select(k => new StepKind(k.Kind, k.Id)).ToHashSet());
        foreach (var packet in stops.SelectMany(stop => stop.Packets))
            unfinished.Remove(packet.Packet);
        var timed = TimedOf(units, stops, unfinished);
        if (timed.Count > 0)
            stops = stops.Select(stop => stop.Without(timed)).OfType<PathStop>().ToList();
        var usual = everywhere.Keys.Select(k => new StepKind(k.Kind, k.Id)).Where(k => !timed.Contains(k)).ToHashSet();
        var others = usual.Count == 0 ? [] : unfinished.Select(p => p.Key).Concat(places.SelectMany(p => p).Where(v => v.Steps.Exists(s => usual.Contains(StepKind.Of(s))))
            .SelectMany(v => v.Steps.Select(s => new SniffPacket(v.Sniff, s.Packet)))).Distinct().ToList();
        return new SeenStops(stops, others);
    }

    /// <summary>It stood there, but came before it was in sight, or went on after it.</summary>
    /// <param name="units">one spawn, in each of its lives</param>
    /// <param name="steps">only the ones where it does one of these</param>
    private Dictionary<SniffPacket, StepKind> AtUnfinishedStops(IReadOnlyList<SniffedObject> units, IReadOnlySet<StepKind> steps)
    {
        var result = new Dictionary<SniffPacket, StepKind>();
        foreach (var unit in units)
            foreach (var sniff in unit.Tracks.Select(t => t.Sniff).Distinct())
            {
                // when it is there, null = nobody saw it coming
                long? arrives = null;
                var atStop = new List<(SniffPacket Packet, StepKind Step)>();
                foreach (var e in sniffs[sniff].EventsByGuid[unit.GuidString])
                    if (e.Type == SniffEventType.Move)
                    {
                        if (arrives == null)
                            AddAll();
                        atStop.Clear();
                        arrives = e.TimeMs + (e.DurationMs ?? 0);
                    }
                    else if (e.Type is SniffEventType.InRange or SniffEventType.OutOfRange)
                    {
                        AddAll();
                        arrives = null;
                    }
                    else if (e.InCombat != true && StepKind.Of(e) is { } step && (arrives == null || e.TimeMs >= arrives - EarlyMs))
                        atStop.Add((new SniffPacket(sniff, e.Packet), step));
                AddAll();

                void AddAll()
                {
                    if (atStop.Exists(s => steps.Contains(s.Step)))
                        foreach (var (packet, step) in atStop)
                            result[packet] = step;
                    atStop.Clear();
                }
            }
        return result;
    }

    /// <summary>How long it stands at the places where it stops, whether it does something there or not.</summary>
    /// <param name="units">one spawn, in each of its lives</param>
    public IReadOnlyList<PathStay> StaysOf(IReadOnlyList<SniffedObject> units) => [.. PlacesOf(units).Select(visits => new PathStay(visits[0].Position, [.. visits.Select(v => v.StayMs).Order()]))];

    /// <summary>It went to its stops only once and did something at most of them: that can be a scene, and no path which it walks again and again.</summary>
    /// <param name="units">one spawn, in each of its lives</param>
    /// <returns>at how many stops it did something, null = it does not look like a scene</returns>
    public int? BusyStopsOfScene(IReadOnlyList<SniffedObject> units)
    {
        var places = PlacesOf(units);
        if (places.Exists(p => p.Count > 1))
            return null;
        var busy = places.Count(p => p[0].Steps.Count > 0);
        return busy >= FewestBusyStops && Amounts.IsAtLeast(busy, places.Count, MostStops) ? busy : null;
    }

    /// <summary>The visits of each stop.</summary>
    private List<List<Visit>> PlacesOf(IReadOnlyList<SniffedObject> units)
    {
        var places = new List<List<Visit>>();
        foreach (var unit in units)
            foreach (var track in unit.Tracks)
            {
                List<SniffEvent> all = [.. sniffs[track.Sniff].EventsByGuid[unit.GuidString]];
                foreach (var stop in track.Stops)
                    if (VisitOf(unit, track.Sniff, stop, all) is { } visit)
                    {
                        if (places.Find(p => Vector3.Distance(p[0].Position, visit.Position) <= SameStopYards) is not { } place)
                            places.Add(place = []);
                        place.Add(visit);
                    }
            }
        return places;
    }

    /// <summary>The steps of the stops which the creature does as well where it doesn't stop.</summary>
    private HashSet<StepKind> TimedOf(IReadOnlyList<SniffedObject> units, IReadOnlyList<PathStop> stops, IReadOnlyDictionary<SniffPacket, StepKind> unfinished)
    {
        var atStops = new Dictionary<StepKind, int>();
        foreach (var packet in stops.SelectMany(s => s.Packets))
            atStops[packet.Step] = atStops.GetValueOrDefault(packet.Step) + 1;
        if (atStops.Count == 0)
            return [];
        var all = new Dictionary<StepKind, int>();
        foreach (var unit in units)
            foreach (var sniff in unit.Tracks.Select(t => t.Sniff).Distinct())
                foreach (var e in sniffs[sniff].EventsByGuid[unit.GuidString])
                    if (e.InCombat != true && StepKind.Of(e) is { } step && atStops.ContainsKey(step) && !unfinished.ContainsKey(new SniffPacket(sniff, e.Packet)))
                        all[step] = all.GetValueOrDefault(step) + 1;
        return [.. atStops.Where(step => step.Value < all.GetValueOrDefault(step.Key) * MostTimes).Select(step => step.Key)];
    }

    /// <summary>All that creatures do at the stops of their paths and rounds.</summary>
    public HashSet<SniffPacket> PacketsOf(IReadOnlyCollection<SniffedObject> creatures)
    {
        var packets = new HashSet<SniffPacket>();
        foreach (var ofEntry in creatures.Where(c => c.Tracks.Count > 0).GroupBy(c => c.Entry))
            packets.UnionWith(ArrivalDeeds.Find(ofEntry.SelectMany(c => c.Tracks.Select(t => t.Sniff).Distinct().Select(s => new ArrivalDeeds.SeenCreature(s, c.GuidString, [.. sniffs[s].EventsByGuid[c.GuidString]])))));
        foreach (var spawn in creatures.Where(c => c.Tracks.Count > 0).GroupBy(c => c.DatabaseGuid is { } guid ? (guid, "") : (0, c.GuidString)))
        {
            List<SniffedObject> units = [.. spawn];
            var (stops, others) = ReadAll(units);
            if (stops.Count == 0 || !Patrols(units))
                continue;
            packets.UnionWith(stops.SelectMany(s => s.Packets).Select(p => p.Packet));
            packets.UnionWith(others);
        }
        return packets;
    }

    /// <summary>One which only goes here and there has no path whose stops could do something.</summary>
    private static bool Patrols(List<SniffedObject> units) =>
        units.Exists(u => u.DatabaseCreature is { } spawn && spawn.MovementType.HasPath())
        || units[0].RandomRatio <= PatrolExtractor.RandomMovementRatio && PatrolPathFinder.Find(units) != null;

    /// <param name="unit">who stands there</param>
    /// <param name="sniffIndex">where it was seen</param>
    /// <param name="stop">of its way</param>
    /// <param name="all">its events in the sniff: a step can end what began at another stop</param>
    /// <returns>null = somebody talked to it then, so it did not do only what it always does</returns>
    private Visit? VisitOf(SniffedObject unit, int sniffIndex, TrackStop stop, List<SniffEvent> all)
    {
        var sniff = sniffs[sniffIndex];
        long from = sniff.TimeOf(stop.From), to = sniff.TimeOf(stop.To);
        var during = new List<SniffEvent>();
        foreach (var e in all)
        {
            if (e.TimeMs < from - EarlyMs || e.Packet >= stop.ToPacket)
                continue;
            if (e.TimeMs > to)
                break;
            if (e.Type.IsQuest() || e.Type.IsGossip() || e.InCombat == true)
                return null;
            during.Add(e);
        }
        if (IsHitByPlayer(sniff.Events, unit.GuidString, from - EarlyMs, to))
            return null;
        if (during.Count == 0)
            return new Visit(stop.Position, sniffIndex, [], to - from);
        if (!objects.TryGetValue(sniffIndex, out var known))
            known = objects[sniffIndex] = sniff.ObjectsByGuid();
        var steps = SceneStepReader.Read(all, new HashSet<string> { unit.GuidString }, known, during[0].Packet, during[^1].Packet, spells, null, from);
        var facing = steps.Find(IsFacing)?.Orientation;
        steps.RemoveAll(s => s.Kind is SceneStepKind.Move or SceneStepKind.Jump or SceneStepKind.Despawn || IsFacing(s));
        return new Visit(stop.Position, sniffIndex, steps, to - from, facing);

        static bool IsFacing(SceneStep step) => step is { Kind: SceneStepKind.Turn, Time: <= FacingMs };
    }

    /// <summary>A player, or a vehicle of one, casts something on it: it can be an answer to that.</summary>
    private static bool IsHitByPlayer(IReadOnlyList<SniffEvent> events, string guid, long from, long to)
    {
        for (int i = events.FirstAt(from); i < events.Count && events[i].TimeMs <= to; ++i)
            if ((SceneTrigger.IsSpellOfPlayer(events[i]) || events[i] is { Type: SniffEventType.SpellCast, ByPlayer: true }) && events[i].Guid != guid && events[i].IsOn(guid))
                return true;
        return false;
    }

    /// <summary>What it does at most of its stops, at the same time after it came: then one visit of a stop is enough.</summary>
    /// <param name="places">the visits of each stop</param>
    /// <returns>when it does it</returns>
    private static Dictionary<StepKey, long> StepsOfAllStops(List<List<Visit>> places)
    {
        var all = places.SelectMany(p => p).ToList();
        var steps = new Dictionary<StepKey, long>();
        if (places.Count < FewestBusyStops || all.Count < FewestVisitsOfAll)
            return steps;
        foreach (var (key, same) in StepsOf(all))
        {
            var time = KeepSameTime(same).Time;
            if (same.Count >= FewestVisitsOfAll && same.Count >= all.Count * MostVisits)
                steps[key] = time;
        }
        return steps;
    }

    /// <summary>Without the ones at another time.</summary>
    /// <returns>the typical one</returns>
    private static SceneStep KeepSameTime(List<SeenStep> same)
    {
        same.Sort((a, b) => a.Step.Time.CompareTo(b.Step.Time));
        var typical = same[same.Count / 2].Step;
        same.RemoveAll(seen => Math.Abs(seen.Step.Time - typical.Time) > SameTimeMs);
        return typical;
    }

    private static Dictionary<StepKey, List<SeenStep>> StepsOf(List<Visit> visits)
    {
        var done = new Dictionary<StepKey, List<SeenStep>>();
        foreach (var visit in visits)
        {
            var times = new Dictionary<(SceneStepKind, uint), int>();
            foreach (var step in visit.Steps.Where(s => visit.Steps.Count(other => other.Kind == s.Kind && other.Id == s.Id) <= MostRepeats))
            {
                var id = step.Kind == SceneStepKind.Talk ? 0 : step.Id;
                var time = times[(step.Kind, id)] = times.GetValueOrDefault((step.Kind, id)) + 1;
                var key = new StepKey(step.Kind, id, time);
                if (!done.TryGetValue(key, out var same))
                    done[key] = same = [];
                same.Add(new SeenStep(visit.Sniff, step));
            }
        }
        return done;
    }

    /// <param name="visits">of one stop</param>
    /// <param name="everywhere">what it does at most of its stops, and when</param>
    /// <returns>null = it does nothing there</returns>
    private static PathStop? ToStop(List<Visit> visits, IReadOnlyDictionary<StepKey, long> everywhere)
    {
        var steps = new List<SceneStep>();
        var packets = new List<PathStopPacket>();
        foreach (var (key, same) in StepsOf(visits))
        {
            var typical = KeepSameTime(same);
            var isUsual = everywhere.TryGetValue(key, out var usually) && Math.Abs(typical.Time - usually) <= SameTimeMs;
            if (!isUsual && (same.Count < FewestVisits || same.Count < visits.Count * MostVisits))
                continue;
            AddLines(typical, same);
            steps.Add(typical);
            packets.AddRange(same.Select(seen => new PathStopPacket(new SniffPacket(seen.Sniff, seen.Step.Packet), StepKind.Of(seen.Step))));
        }
        steps.Sort((a, b) => a.Time.CompareTo(b.Time));
        var facing = FacingOf(visits);
        return steps.Count > 0 || facing != null ? new PathStop(visits[0].Position, visits.Count, steps, packets, facing) { StayMs = visits.Select(v => v.StayMs).Order().ElementAt(visits.Count / 2) } : null;
    }

    /// <returns>null = it does not look to the same side each time</returns>
    private static float? FacingOf(List<Visit> visits) =>
        visits.Count >= FewestVisits && visits[0].Facing is { } facing && visits.TrueForAll(v => v.Facing is { } other && MathF.Abs(MathF.IEEERemainder(facing - other, MathF.Tau)) <= SameFacing) ? facing : null;

    /// <summary>What was said instead of the line in the other visits.</summary>
    private static void AddLines(SceneStep typical, List<SeenStep> same)
    {
        if (typical.Kind != SceneStepKind.Talk)
            return;
        foreach (var (_, other) in same)
            if (!typical.Texts.Contains(other.Text!))
                typical.Others.Add(new SpokenLine(other.Text!, other.Id, other.Voice, other.ChatType, other.Language));
    }
}
