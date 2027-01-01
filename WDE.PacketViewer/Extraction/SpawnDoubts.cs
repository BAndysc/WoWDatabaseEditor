using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.Common.Utils;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Formations;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Pools;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>Tells what speaks against a new spawn: something seen can be a known spawn which walked away, a respawn, a summon...</summary>
internal sealed class SpawnDoubts(SniffExtractionContext context, ICachedDatabaseProvider database, KnownElsewhere known, InvisibilityDetection invisibility, ScriptedSummons summons, ILockStore locks)
{
    /// <summary>A moving creature this close to a spawn of its entry nobody was matched to is probably that spawn.</summary>
    private const float WanderingDistance = 60;
    /// <summary>So far nothing wanders by chance.</summary>
    private const float FarAway = 30;
    /// <summary>Further away is another zone.</summary>
    private const float ZoneYards = 1000;
    /// <summary>Two on the same spot are this close, only the numbers are rounded.</summary>
    public const float SameSpot = 0.1f;

    private readonly IReadOnlyDictionary<string, InvisibilityDetection.Revealed> revealed = invisibility.FindRevealed(context.Sniffs);

    private readonly HashSet<(bool IsGameObject, uint Guid)> matched = context.Creatures.Concat(context.GameObjects).Where(o => o.DatabaseGuid.HasValue)
        .Select(o => (o.IsGameObject, o.DatabaseGuid!.Value)).ToHashSet();
    /// <summary>The others can be bodies which always lie there.</summary>
    private readonly HashSet<uint> livingEntries = context.Creatures.Where(c => !c.First.WasDeadAtFirst).Select(c => c.Entry).ToHashSet();
    private readonly RespawnedSpawns respawns = new(context.Creatures, context.CreatureSpawns);
    private readonly CrowdedPlaces crowds = new(context.Sniffs.Select(s => s.Events), context.Creatures, context.CreatureSpawns);
    private readonly EmptyPlaces emptyPlaces = new(context, entry => database.GetCachedGameObjectTemplate(entry) is var template && IsUsedUp(template?.Type) && !IsNode(template, locks));
    private readonly Visitors visitors = new(context.Creatures);
    private readonly Visitors visitingObjects = new(context.GameObjects.Where(o => !IsUsedUp(database.GetCachedGameObjectTemplate(o.Entry)?.Type)));
    private readonly PassersBy passers = new(context.Sniffs, context.Creatures);
    private readonly Replacements replacements = new(context.Sniffs.Select(s => s.Events));
    private readonly AttachedCreatures attached = new(context.Sniffs.SelectMany(s => s.Objects).Select(o => (o.Key, o.Value)));
    private readonly CritterSpots critters = new(context.Creatures, context.CreatureSpawns, entry => database.GetCachedCreatureTemplate(entry)?.Type == SpellTargetCheck.CritterType);
    private readonly ShortStops stops = new(context.Sniffs, context.Creatures);
    private readonly SpellObjects spellObjects = new(context.Sniffs, context.Spells);
    private readonly NewCamps camps = new(context.Creatures.Concat(context.GameObjects).Where(o => !o.IsSummon && !o.IsPassenger && o.Position.HasValue && !context.SpawnsOf(o).Any())
        .Select(o => new NewcomerPlace(o.IsGameObject, o.Entry, o.Map, o.Position!.Value)));

    /// <param name="place">what was seen</param>
    /// <param name="area">where it wandered, null = it did not</param>
    /// <param name="pool">which chooses if it is there. null = it always is</param>
    /// <param name="path">the whole one, null = it is not known</param>
    public async Task<SuggestionVerdict> Judge(SeenPlace place, WanderArea? area, SpawnPoolPlan? pool, PatrolPath? path)
    {
        var verdict = new SuggestionVerdict();
        var hasPool = pool != null;
        if (attached.SummonWith(place.Units[0]) is { CreatedBySpell: { } maker } summoned)
        {
            verdict.IsKnown($"It comes with the creature {summoned.Entry}, which {context.Spells.Named(maker)} summons there (packet {summoned.FirstPacket}): nothing is written, a spawn would be there without that" +
                            (context.SpawnsOf(place.Units[0]).Any() ? ". The database has permanent spawns of the entry: check if they should be there at all" : ""));
            return verdict;
        }
        JudgePlace(place, area, pool, path != null, verdict);
        if (attached.ObjectOf(place.Units[0]) is { } carrier)
        {
            if (verdict.IsOnlyTold)
                verdict.Notes.Add($"It belongs to the gameobject {database.GetCachedGameObjectTemplate(carrier.Entry)?.Name ?? "of the sniff"} ({carrier.Entry}): the server made both together on the same place, and it goes with that one");
            else
                verdict.AtMost(ExtractionConfidence.Medium, $"It belongs to the gameobject {database.GetCachedGameObjectTemplate(carrier.Entry)?.Name ?? "of the sniff"} ({carrier.Entry}): the server made both together on the same place. " +
                "Add both, with the same respawn time and in the same pool, one without the other is of no use");
            if (!hasPool && replacements.Of(carrier.Entry, true) is { } ofObject)
                verdict.AtMost(ExtractionConfidence.Medium, DescribeReplacement(ofObject, "gameobject"));
        }
        else if (!hasPool && replacements.Of(place.Units[0].Entry, place.Units[0].IsGameObject) is { } replaced)
            verdict.AtMost(ExtractionConfidence.Medium, DescribeReplacement(replaced, "one of the entry"));
        if (path != null && WalkedSpawns.Find(context, place.Units[0], path) is [var walked, ..])
            verdict.IsKnown($"The spawn {walked.Guid} of the entry stands on the path of the creature and was not seen: probably it is that one, see the suggestion of its path");
        if (!hasPool)
            JudgeRespawn(place, verdict);
        if (revealed.TryGetValue(place.Units[0].GuidString, out var how))
            verdict.AtMost(ExtractionConfidence.Medium, invisibility.Describe(how, place.Units[0].IsGameObject));
        if (summons.FindAt(place.Units[0].IsGameObject, place.Units[0].Entry, place.Position, place.Units[0].Moves > 0) is { } script)
            verdict.IsKnown($"{script} summons it here: nothing is written, with a spawn it would be there twice");
        else if (summons.Contains(place.Units[0].IsGameObject, place.Units[0].Entry))
            verdict.AtMost(context.SpawnsOf(place.Units[0]).Any() ? ExtractionConfidence.Medium : ExtractionConfidence.Low, "A script of the database summons creatures or objects of the entry: check that this one is not from there");
        if (path == null && area == null && place.Units[0].Moves > 0 && summons.Contains(place.Units[0].IsGameObject, place.Units[0].Entry) && IsOnTheWay(place))
            verdict.IsKnown("It came from somewhere else, as those do which that script summons: nothing is written for it");
        if (!place.Units[0].IsGameObject)
            await JudgeCreature(place, pool is { IsOfSpot: true }, path != null || area != null, verdict);
        else if (spellObjects.At(place.Units[0].Entry, place.Units[0].Map, place.Position) is { } summon)
            verdict.IsKnown($"{context.Spells.Named(summon.Spell)} summons it there (packet {summon.Packet}): nothing is written, whoever casts that spell brings it");
        else if (replacements.Of(place.Units[0].Entry, true) == null && visitingObjects.Of(place.Units[0].Entry) is { } visits)
            verdict.AtMost(ExtractionConfidence.Low, $"{visits.Left} of the {visits.All} seen ones vanished in sight, and nobody can take them: rather a script or an event brings them, a spawn would stay");
        if (!context.SpawnsOf(place.Units[0]).Any() && camps.OthersAround(new NewcomerPlace(place.Units[0].IsGameObject, place.Units[0].Entry, place.Units[0].Map, place.Position)) is { } others)
            verdict.AtMost(ExtractionConfidence.Medium, $"{others} other entries which the database has nowhere stand around it: they came together, with a game event, a scene or a patch. Look what brings them before they become permanent spawns");
        return verdict;
    }

    private static string DescribeReplacement(Replacements.Replacement replaced, string what) =>
        $"{replaced.Times.Times()} another {what} appeared elsewhere, {replaced.AfterMs.Seconds()} after one was gone ({replaced.Spawned} appeared in all): only some of the places have one at a time. " +
        "All of them need one pool, with as many as there were at once";

    /// <summary>Who takes it makes it vanish.</summary>
    private static bool IsUsedUp(GameobjectType? type) => type is null or GameobjectType.Chest or GameobjectType.Goober or GameobjectType.GatheringNode or GameobjectType.FishingHole;

    /// <summary>Only the newest cores have a type for herbs and ores: in the older ones the lock of the chest tells it.</summary>
    internal static bool IsNode(IGameObjectTemplate? template, ILockStore locks) =>
        template is { Type: GameobjectType.GatheringNode or GameobjectType.FishingHole } || template is { Type: GameobjectType.Chest } && locks.IsForGathering(template[0]);

    private void JudgePlace(SeenPlace place, WanderArea? area, SpawnPoolPlan? pool, bool hasPath, SuggestionVerdict verdict)
    {
        var hasPool = pool != null;
        var item = place.Units[0];
        var nearest = Free.Of(place);
        if (item.Moves == 0 && context.Arrivals.CountFrom(item) is > 0 and var others)
            verdict.HasNoHome(new NoNewSpawn(NoSpawnReason.OnTheWay), $"{others} other{(others == 1 ? "" : "s")} of the entry appeared here and went away to {(others == 1 ? "its place" : "their places")}: this one was only not seen leaving");
        var isNode = item.IsGameObject && IsNode(database.GetCachedGameObjectTemplate(item.Entry), locks);
        if (item.Moves > 0)
        {
            var seenHere = area == null && !hasPath ? context.Creatures.Count(c => c.Entry == item.Entry && c.Map == item.Map && IsFirstSeenAt(c, place.Position)) : 0;
            var isHome = seenHere >= TimesToKnowHome;
            var staysThere = area == null && !hasPath && !isHome && HomeOf(place) != null;
            // (where on its path it begins makes no difference)
            if (isHome)
                verdict.Notes.Add($"{seenHere} times one was seen first on this very point, before it went away: it belongs there");
            else if (!hasPath)
                verdict.AtMost(ExtractionConfidence.Medium, area is { } wandered
                    ? $"It wandered around up to {wandered.Distance:0} yd: its home is the middle of that"
                    : staysThere ? "It came and went in the same small area for minutes: it gets the middle of that"
                    : item.First.Spawned ? "It appeared here and walked away"
                    : StoodAtFirst(item) ? "It stood here when it came into sight, and went away later: it is its home, or only a stop on its way" : "It was moving: the first seen position is not its home");
            var wave = area == null && !hasPath ? WaveAt(place) : [];
            if (wave.Count > 0)
                verdict.HasNoHome($"{wave.Count} of them appeared on this very point (packets {wave.First(ShownItems.InNote, one => $"{one.First.FirstPacket}")}) soon after each other and went away: a wave, which a script or an event sends");
            else if (area == null && !hasPath && !isHome && !staysThere && IsOnTheWay(place))
                verdict.HasNoHome(new NoNewSpawn(NoSpawnReason.OnTheWay), "It went away and no path was found: where it belongs is not known, or a script moves it");
            // (who was seen going around its home does not belong to a spawn far away from there)
            if (wave.Count == 0 && nearest is { } free && (area is not { } around || free.Yards <= around.Distance + WanderDistanceOf(item.Entry, free.Guid) + BesideArea))
                verdict.IsKnown(new NoNewSpawn(NoSpawnReason.UnseenSpawn, free.Guid), $"Probably the spawn {free.Guid}, {free.Distance}, which was not seen elsewhere");
            if (!item.IsGameObject && context.EscortedEntries.Contains(item.Entry))
                verdict.AtMost(ExtractionConfidence.Low, "The player escorted a creature of the entry: probably another player escorts this one");
        }
        else if (!hasPool && emptyPlaces.Of(item) is { } empty)
            verdict.AtMost(ExtractionConfidence.Low, $"{empty.Empty} of the {empty.Passed} places which the database has of the entry were empty when the player came by: only some of them have one at a time. " +
                "All of them and this one need one pool, with fewer at once than places");
        else if (!hasPool && emptyPlaces.OtherLike(item) is { } alike)
            verdict.AtMost(ExtractionConfidence.Medium, $"{database.GetCachedGameObjectTemplate(alike)?.Name} ({alike}) is only at some of its places on this map at a time: probably this one, too, then both need a pool");
        else if (!hasPool && InTurnWith(item, place.Position) is { } turn)
            verdict.AtMost(ExtractionConfidence.Medium, $"Another one was seen {turn:0} yd away, but never both at once: probably they appear in turn, then they need a pool");
        else if (!hasPool && isNode)
            verdict.AtMost(ExtractionConfidence.Medium, "Gathering nodes and fishing schools appear at some of their places in turn: without a pool this one is always there");
        else if (!hasPool && AppearedFor(place) is { } taken)
            verdict.AtMost(ExtractionConfidence.Medium, $"It appeared {taken.AfterMs.Seconds()} after another one of the entry was taken {taken.Yards:0} yd away: probably only some of the places have one at a time, then they need a pool");
        else if (!item.IsGameObject && nearest is { } wanderer && WanderDistanceOf(item.Entry, wanderer.Guid) is > 0 and var distance && wanderer.Yards <= distance + BesideArea)
            verdict.IsKnown(new NoNewSpawn(NoSpawnReason.UnseenSpawn, wanderer.Guid), $"Probably the spawn {wanderer.Guid}, {wanderer.Yards:0} yd away, which was not seen elsewhere: in the database it wanders up to {distance:0} yd{(wanderer.Yards <= distance ? ", and gets near this place" : "")}. If it stands here, move it");
        // (an empty place of a node is nothing special)
        else if (!isNode && pool is not { IsOfSpot: true } && attached.ObjectOf(item) == null && nearest is { } other)
            verdict.AtMost(ExtractionConfidence.Medium, $"The spawn {other.Guid} of the entry, {other.Yards:0} yd away, was not seen: maybe it only has a wrong position");
    }

    /// <summary>One of an entry which wanders, but it was busy with something: where it stayed all the time. null = it is not known</summary>
    public Vector3? HomeOf(SeenPlace place) => place.Units is [{ IsGameObject: false } unit] && IsOnTheWay(place) && MovesFor(unit) >= StayMs &&
        context.SpawnsOf(unit).Any(s => WanderDistanceOf(unit.Entry, s.Guid) > 0) ? WanderArea.StaysAround(unit) : null;

    /// <summary>Who only passes is gone by then.</summary>
    private const long StayMs = 180000;

    /// <returns>from its first move to the last one, in milliseconds</returns>
    private long MovesFor(SniffedObject unit)
    {
        var moves = context.Sniffs[unit.Sightings[0].Sniff].EventsByGuid[unit.GuidString].Where(e => e.Type is SniffEventType.Move or SniffEventType.MoveRandom).Select(e => e.TimeMs).ToList();
        return moves.Count == 0 ? 0 : moves[^1] - moves[0];
    }

    /// <summary>Two creatures don't wait on the same point of a way by chance.</summary>
    private const int TimesToKnowHome = 2;

    private static bool IsFirstSeenAt(SniffedObject unit, Vector3 place) => !unit.IsSummon && !unit.IsPassenger && !unit.First.Spawned && unit.Position is { } seen && Vector3.Distance(seen, place) <= SameSpot;

    /// <summary>Its first move, which came later, begins where it was seen first.</summary>
    private static bool StoodAtFirst(SniffedObject unit) => !unit.First.Spawned && unit.Position is { } seen &&
        unit.Tracks.Where(t => t.Points.Count > 0).MinBy(t => t.FirstPacket) is { } way && way.FirstPacket > unit.First.FirstPacket && Vector3.Distance(way.Points[0].Position, seen) <= SameSpot;

    /// <summary>With fewer it can be a respawn.</summary>
    private const int LeastInWave = 3;

    /// <summary>A usual creature is not back that soon after its death.</summary>
    private const int LongestWavePauseMs = 60000;

    /// <param name="Unit">which appeared</param>
    /// <param name="TimeMs">when</param>
    private readonly record struct Arrival(SniffedObject Unit, long TimeMs);

    /// <summary>All of the entry which appeared on the point while the player watched, soon after each other, and went away.</summary>
    /// <returns>empty = no wave</returns>
    private IReadOnlyList<SniffedObject> WaveAt(SeenPlace place)
    {
        var item = place.Units[0];
        if (item.IsGameObject || !item.First.Spawned || ScenePosition.Of(item.First.FirstPosition) is not { } from)
            return [];
        // (not their homes: after a fight that is where they stood then)
        var all = context.Creatures.Where(c => c.Entry == item.Entry && c.Map == item.Map && !c.IsSummon && c.First.Spawned && c.Sightings[0].Sniff == item.Sightings[0].Sniff
                && c.First.EventCounts.ContainsKey(SniffEventType.Move) && ScenePosition.Of(c.First.FirstPosition) is { } at && at.DistanceTo(from) <= SharedSpots.SameSpot)
            .Select(c => new Arrival(c, context.Sniffs[c.Sightings[0].Sniff].EventsByGuid[c.GuidString].FirstOrDefault(e => e.Type == SniffEventType.Spawn)?.TimeMs ?? 0)).OrderBy(a => a.TimeMs).ToList();
        var soon = all.Skip(1).Zip(all, (next, last) => next.TimeMs - last.TimeMs).Count(pause => pause <= LongestWavePauseMs);
        return all.Count >= LeastInWave && soon * 2 >= all.Count - 1 ? [.. all.Select(a => a.Unit)] : [];
    }

    /// <summary>In yards: the next ones come to about the same place.</summary>
    private const float AroundCorpse = 30;

    /// <summary>The ones which appeared together around a corpse. A single respawn comes alone.</summary>
    /// <returns>empty = no wave</returns>
    private IReadOnlyList<SniffedObject> NextWaveAt(SniffedObject corpse)
    {
        if (!corpse.First.WasDeadAtFirst || corpse.Position is not { } position)
            return [];
        var sniff = corpse.Sightings[0].Sniff;
        var arrivals = context.Creatures.Where(c => c.Entry == corpse.Entry && c.Map == corpse.Map && c.First.Spawned && c.Sightings[0].Sniff == sniff && c.Position is { } at && Vector3.Distance(at, position) <= AroundCorpse)
            .Select(c => new Arrival(c, TimeOf(c))).ToList();
        var seenAt = TimeOf(corpse);
        var next = arrivals.Where(a => a.TimeMs >= seenAt && a.TimeMs - seenAt <= LongestWavePauseMs).ToList();
        return next.Count >= LeastInWave && next.Max(a => a.TimeMs) - next.Min(a => a.TimeMs) <= TogetherMs ? [.. next.Select(a => a.Unit)] : [];

        long TimeOf(SniffedObject unit) => context.Sniffs[sniff].EventsByGuid[unit.GuidString].FirstOrDefault()?.TimeMs ?? 0;
    }

    /// <summary>One script brings all of a wave.</summary>
    private const int TogetherMs = 2000;

    /// <summary>It was seen going far from one place to another, and not on a path.</summary>
    private static bool IsOnTheWay(SeenPlace place)
    {
        var tracks = place.Units.SelectMany(u => u.Tracks).ToList();
        return tracks.Exists(t => t.Points.Count > 0 && Vector3.Distance(t.Points[0].Position, t.Points[^1].Position) >= FarAway)
               && PatrolPathFinder.Find(tracks) is not { Confidence: > ExtractionConfidence.Low };
    }

    private void JudgeRespawn(SeenPlace place, SuggestionVerdict verdict)
    {
        if (verdict.IsDoubtful)
            return;
        if (respawns.Find(place) is { } earlier)
            verdict.IsKnown(new NoNewSpawn(NoSpawnReason.Respawn, earlier.Guid), $"Probably the spawn {earlier.Guid}, {earlier.Yards:0} yd away, after a respawn: the two were never there at once");
        else if (crowds.Find(place) is { } crowd)
            verdict.IsKnown(new NoNewSpawn(NoSpawnReason.EnoughInDatabase), $"The database has {crowd.InDatabase} of the entry around the place already, and never more than {crowd.AtOnce} were there at once: rather one of them at another point");
    }

    /// <param name="place">what was seen</param>
    /// <param name="sharesSpot">with another creature, that is known already</param>
    /// <param name="hasHome">its path is known, or where it wandered</param>
    /// <param name="verdict">gets what speaks against it</param>
    private async Task JudgeCreature(SeenPlace place, bool sharesSpot, bool hasHome, SuggestionVerdict verdict)
    {
        var item = place.Units[0];
        // (who fights on the very spot of another spawn has not left its home yet)
        if (!sharesSpot && !hasHome && place.IsOnlyOfFights)
            JudgeFighter(place, NoSpawnReason.OnlyInFight, "It was in a fight already when it came into sight", verdict);
        else if (!sharesSpot && !hasHome && place.IsOnlyOfCorpses && livingEntries.Contains(item.Entry))
            JudgeFighter(place, NoSpawnReason.OnlyCorpse, "It was dead already when it came into sight", verdict);
        if (!sharesSpot && !verdict.IsDoubtful && (passers.Find(place) ?? await known.Find(place)) is { } reason)
            verdict.AtMost(ExtractionConfidence.Low, reason);
        if (NextWaveAt(item) is { Count: > 0 } wave)
            verdict.HasNoHome($"A corpse, and {wave.Count} others of the entry appeared around it soon after (packets {wave.First(ShownItems.InNote, one => $"{one.First.FirstPacket}")}): a wave, which a script or a quest sends");
        else if (visitors.Of(item.Entry) is { } visits && $"{visits.Left} of the {visits.All} seen ones left without dying: rather a script or an event brings them, a spawn would stay" is var guests)
        {
            if (item.Moves > 0 && !hasHome)
                verdict.HasNoHome(new NoNewSpawn(NoSpawnReason.OnTheWay), $"{guests}, and this one was under way");
            else
                verdict.AtMost(ExtractionConfidence.Low, guests);
        }
        else if (!hasHome && item.Moves > 0 && SpawnOfSameOne(place) is { } origin)
            verdict.IsKnown($"The entry has a single spawn ({origin.Guid}), {origin.Yards:0} yd away, never two were seen at once, and this one was under way: it is the same one, after a respawn or brought here by a script or a fight");
        else if (SpawnOfSameOne(place) is { Yards: > WanderingDistance } home)
            verdict.AtMost(place.Units.Exists(u => u.Sightings.Exists(s => s.Info.EventCounts.ContainsKey(SniffEventType.Chat))) ? ExtractionConfidence.Low : ExtractionConfidence.Medium,
                $"The entry has a single spawn, {home.Yards:0} yd away, and never two were seen at once: probably it is the same one, which a script or an event brought here");
        else if (item.Moves == 0 && !context.SpawnsOf(item).Any())
            verdict.Lower("The entry has no spawn at all: check that no script or event of the server summons it");
        if (!sharesSpot && critters.Find(place) is { } lodger)
            verdict.AtMost(ExtractionConfidence.Medium, $"The spawn {lodger.Guid} of {database.GetCachedCreatureTemplate(lodger.Entry)?.Name ?? "another critter"} ({lodger.Entry}) wanders over this place, and was not seen while this one was there: " +
                "maybe the server chooses one of them each time, then they need a pool");
        if (!sharesSpot && verdict.Confidence > ExtractionConfidence.Low && stops.Find(place) is { } seconds)
            verdict.AtMost(ExtractionConfidence.Medium, $"It stood, but it was seen for {seconds} s only and most others of the entry walk around: maybe its home is some yards away, and it wanders like them");
    }

    /// <summary>Hardly ever the place of a fight is a home. (2 % of them have a spawn of another database there, of the others 25 %)</summary>
    /// <param name="place">of the fight</param>
    /// <param name="reason">the same in short</param>
    /// <param name="fought">how it was seen</param>
    /// <param name="verdict">gets what speaks against it</param>
    private void JudgeFighter(SeenPlace place, NoSpawnReason reason, string fought, SuggestionVerdict verdict)
    {
        var item = place.Units[0];
        if (Free.Of(place) is { } free)
            verdict.IsKnown(new NoNewSpawn(reason, free.Guid), $"{fought}: probably the spawn {free.Guid}, {free.Distance}, which was not seen elsewhere");
        else if (context.SpawnsOf(item).Any(s => s.Map == item.Map))
            verdict.IsKnown(new NoNewSpawn(reason), $"{fought}, and nobody saw its home: nothing is written for it. The entry has other spawns on the map, it can be one of them");
        else
            verdict.AtMost(ExtractionConfidence.Low, $"{fought}: its home can be somewhere else");
    }

    /// <returns>null = there are several of the entry</returns>
    private FreeSpawn? SpawnOfSameOne(SeenPlace place)
    {
        var item = place.Units[0];
        return context.SpawnsOf(item).ToList() is [var only] && only.Map == item.Map
               && !context.Creatures.Exists(c => c.Entry == item.Entry && !place.Units.Contains(c) && place.Units.Exists(u => SniffExtractionContext.Overlap(u, c)))
            ? new FreeSpawn(only.Guid, Vector3.Distance(only.Position, place.Position), Vector3.Distance(only.Position, place.Position)) : null;
    }

    /// <summary>Whether something of the entry is on the same spot already, or only very far away.</summary>
    public void JudgeSpot(SeenPlace place, SuggestionVerdict verdict)
    {
        var item = place.Units[0];
        if (place.IsTwin || HasSpawnOnTheSpot(item, place.Position))
            verdict.AtMost(ExtractionConfidence.Low, "Another one stood on exactly the same spot at the same time: probably a script adds it, or it is of another phase");

        if (NearestSibling(item, place.Position) is not (> ZoneYards and var far) || context.AgeOf(item) is not { IsNewer: true } age)
            return;
        var note = $"The nearest spawn of the entry is {far:0} yd away: maybe it is only there since a later expansion, the sniff is of a {age.Client}.x client";
        if (age.IsOtherWorld(item.Map))
            verdict.AtMost(ExtractionConfidence.Low, note);
        else
            verdict.Lower(note);
    }

    /// <summary>How far away the entry is on the map, null = it is not on the map.</summary>
    private float? NearestSibling(SniffedObject item, Vector3 position) =>
        context.SpawnsOf(item).Where(s => s.Map == item.Map).Select(s => (float?)Vector3.Distance(s.Position, position)).Min();

    /// <summary>In yards: a home is not exactly where it is in the database.</summary>
    private const float BesideArea = 15;

    private float WanderDistanceOf(uint entry, uint guid) => context.CreatureSpawns[entry].FirstOrDefault(s => s.Guid == guid) is { MovementType: MovementType.Random } spawn ? spawn.WanderDistance : 0;

    /// <summary>The spawns which were not seen, for the ones without a spawn.</summary>
    private FreeSpawns Free => field ??= FindFree();

    private FreeSpawns FindFree()
    {
        var free = new FreeSpawns(item => context.SpawnsOf(item).Where(s => s.Map == item.Map && item.CanBeIn(s.Phases) && !matched.Contains((item.IsGameObject, s.Guid)) && !context.IsSpotTakenFrom(item, s.Position)), WanderingDistance);
        foreach (var ofEntry in context.Creatures.Concat(context.GameObjects).Where(o => o.DatabaseGuid == null && !o.IsSummon && !o.IsPassenger && o.Position != null).GroupBy(o => (o.IsGameObject, o.Entry, o.Map)))
            free.Add(ofEntry);
        return free;
    }

    /// <summary>How far away another object of the entry was, which was never there together with this one. null = there is none: so
    /// close to each other both would have been seen.</summary>
    private float? InTurnWith(SniffedObject item, Vector3 position)
    {
        if (!item.IsGameObject)
            return null;
        float? nearest = null;
        foreach (var other in context.GameObjects)
        {
            if (other.Entry != item.Entry || other.Map != item.Map || other.IsSummon || other.Position is not { } at)
                continue;
            var distance = Vector3.Distance(at, position);
            if (distance is <= SniffExtractionContext.MatchDistance or > WanderingDistance)
                continue;
            if (SniffExtractionContext.Overlap(other, item))
                return null;
            nearest = Math.Min(nearest ?? distance, distance);
        }
        return nearest;
    }

    /// <param name="Yards">from the new one</param>
    /// <param name="AfterMs">the new one came</param>
    private readonly record struct TakenObject(float Yards, long AfterMs);

    /// <summary>The object was not there at first, and came soon after a player took another one somewhere else.</summary>
    private TakenObject? AppearedFor(SeenPlace place)
    {
        if (place.Units[0] is not { IsGameObject: true } item || !IsUsedUp(database.GetCachedGameObjectTemplate(item.Entry)?.Type) || !place.Units.TrueForAll(u => u.Sightings.TrueForAll(s => s.Info.Spawned)))
            return null;
        TakenObject? last = null;
        foreach (var unit in place.Units)
            foreach (var (sniff, info) in unit.Sightings)
                foreach (var other in context.GameObjects)
                {
                    if (other.Entry != item.Entry || other.Map != item.Map || other.IsSummon || other.Position is not { } at || Vector3.Distance(at, place.Position) is var yards && yards <= SniffExtractionContext.MatchDistance)
                        continue;
                    foreach (var (otherSniff, taken) in other.Sightings)
                        if (otherSniff == sniff && taken.DespawnPacket is { } gone && gone <= info.FirstPacket && context.Sniffs[sniff].Events is var events
                            && events.TimeOfPacket(info.FirstPacket) - events.TimeOfPacket(gone) is { } after and <= SoonMs && after < (last?.AfterMs ?? long.MaxValue))
                            last = new TakenObject(yards, after);
                }
        return last;
    }

    /// <summary>Longer than that another one comes by its own respawn time.</summary>
    private const long SoonMs = 30_000;

    private bool HasSpawnOnTheSpot(SniffedObject item, Vector3 position)
    {
        var seenPhases = SpawnPhases.FoundFor(item);
        bool IsThere(int map, float x, float y, float z, SmallReadOnlyList<int>? phases) => map == item.Map &&
            Vector3.Distance(position, new Vector3(x, y, z)) <= SameSpot && SniffExtractionContext.PhasePenalty(seenPhases, phases) == 0;
        return item.IsGameObject
            ? context.GameObjectSpawns.Of(item.Entry).Any(s => IsThere(s.Map, s.X, s.Y, s.Z, s.PhaseId))
            : context.CreatureSpawns[item.Entry].Any(s => IsThere(s.Map, s.X, s.Y, s.Z, s.PhaseId));
    }
}
