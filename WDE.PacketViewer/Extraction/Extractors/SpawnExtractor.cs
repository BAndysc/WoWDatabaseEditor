using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.IdGenerator;
using WDE.Common.Utils;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Sniffed creatures and gameobjects without a spawn in the database, and how likely each is a real spawn.</summary>
[AutoRegister]
[SingleInstance]
public class SpawnExtractor : ISniffCandidateExtractor
{
    /// <summary>The preview does not take ids of the user's range, and must not touch a real spawn when it is executed.</summary>
    private const uint PreviewGuid = 4000000000;
    /// <summary>A moving creature this close to a spawn of its entry nobody was matched to is probably that spawn.</summary>
    private const float WanderingDistance = 60;
    /// <summary>The phase everybody is in on newer clients.</summary>
    private const uint DefaultPhase = 169;

    private readonly IIdGeneratorService ids;
    private readonly IQueryGenerator<CreatureSpawnModelEssentials> creatures;
    private readonly IQueryGenerator<GameObjectSpawnModelEssentials> gameObjects;

    public SpawnExtractor(IIdGeneratorService ids, IQueryGenerator<CreatureSpawnModelEssentials> creatures,
        IQueryGenerator<GameObjectSpawnModelEssentials> gameObjects)
    {
        this.ids = ids;
        this.creatures = creatures;
        this.gameObjects = gameObjects;
    }

    public string Kind => "spawn";
    public string Description => "Creatures and gameobjects without a spawn in the database (summons and wandering duplicates are told apart)";

    public Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var matched = context.Creatures.Concat(context.GameObjects).Where(o => o.DatabaseGuid.HasValue)
            .Select(o => (o.IsGameObject, o.DatabaseGuid!.Value)).ToHashSet();
        var added = new Dictionary<(bool, uint, int), List<(Vector3 position, List<SniffedObject> units)>>();
        var shifts = context.Sniffs.Select(s => s.Events.Where(e => e.Type == SniffEventType.PhaseShift).ToList()).ToList();

        foreach (var item in context.Creatures.Concat(context.GameObjects))
        {
            token.ThrowIfCancellationRequested();
            if (item.DatabaseGuid.HasValue || item.IsSummon || item.IsPassenger || !item.WasAlreadyThere || item.Position is not { } position)
                continue;
            // a respawn, or the same unit seen again with another guid
            if (!added.TryGetValue((item.IsGameObject, item.Entry, item.Map), out var places))
                places = added[(item.IsGameObject, item.Entry, item.Map)] = new();
            if (SamePlace(places, item, position) is { } same)
            {
                same.Add(item);
                continue;
            }
            places.Add((position, new List<SniffedObject> { item }));

            var notes = new List<string>();
            var confidence = ExtractionConfidence.High;
            var nearest = NearestFreeSpawn(context, item, position, matched);
            if (item.Moves > 0)
            {
                confidence = ExtractionConfidence.Medium;
                notes.Add("It was moving: the first seen position is not its home");
                if (nearest is { distance: <= WanderingDistance } free)
                {
                    confidence = ExtractionConfidence.Low;
                    notes.Add($"Probably the spawn {free.guid}, {free.distance:0} yd away, which was not seen elsewhere");
                }
            }
            else if (nearest is { distance: <= WanderingDistance } other)
            {
                confidence = ExtractionConfidence.Medium;
                notes.Add($"The spawn {other.guid} of the entry, {other.distance:0} yd away, was not seen: maybe it only has a wrong position");
            }
            if (item.Sightings.Any(s => s.info.Spawned))
                notes.Add("It was also seen appearing (a respawn, or a script spawns it)");

            var phases = Phases(shifts, item);
            if (phases.Count > 0)
            {
                notes.Add(FoundPhases(item) != null
                    ? $"It appeared or disappeared together with phase {string.Join(", ", phases)}" + (phases.Count > 1 ? ": choose one" : "")
                    : $"The player was in phase {string.Join(", ", phases)}" + (phases.Count > 1 ? ". It didn't come or go with one of them: choose one, or maybe it has none" : ""));
                if (phases.Count > 1 && confidence == ExtractionConfidence.High)
                    confidence = ExtractionConfidence.Medium;
            }

            // each has its own: the previews of several can be run together
            var previewGuid = PreviewGuid + (uint)result.Count;
            result.Add(new SniffCandidate
            {
                Id = $"spawn:{item.GuidString}", Kind = Kind, Entry = item.Entry, SniffGuids = new List<string> { item.GuidString },
                Packets = new List<int> { item.First.FirstPacket }, Notes = notes, Confidence = confidence,
                Title = $"{(item.IsGameObject ? "Gameobject" : "Creature")} {item.Name} ({item.Entry}) is not in the database ({position.X:0} {position.Y:0} {position.Z:0}, map {item.Map})",
                Details = new { map = item.Map, x = position.X, y = position.Y, z = position.Z, o = item.First.FirstOrientation, phases },
                CreateQuery = execute => CreateQuery(item, position, phases, execute ? null : previewGuid),
                Preview = MakePreview(item, position, phases)
            });
        }
        return Task.CompletedTask;
    }

    /// <summary>The closest place whose creature this one can be. The ones of a pack stand close together, but they are
    /// there at the same time.</summary>
    public static List<SniffedObject>? SamePlace(List<(Vector3 position, List<SniffedObject> units)> places, SniffedObject item, Vector3 position)
    {
        List<SniffedObject>? best = null;
        var bestDistance = SniffExtractionContext.MatchDistance;
        foreach (var (at, units) in places)
        {
            var distance = Vector3.Distance(at, position);
            if (distance > bestDistance || units.Any(u => SniffExtractionContext.Overlap(u, item)))
                continue;
            best = units;
            bestDistance = distance;
        }
        return best;
    }

    private static (uint guid, float distance)? NearestFreeSpawn(SniffExtractionContext context, SniffedObject item, Vector3 position, HashSet<(bool, uint)> matched)
    {
        IEnumerable<(uint guid, float distance)> spawns = item.IsGameObject
            ? context.GameObjectSpawns.Of(item.Entry).Where(s => s.Map == item.Map).Select(s => (s.Guid, Vector3.Distance(position, new Vector3(s.X, s.Y, s.Z))))
            : context.CreatureSpawns[item.Entry].Where(s => s.Map == item.Map).Select(s => (s.Guid, Vector3.Distance(position, new Vector3(s.X, s.Y, s.Z))));
        return spawns.Where(s => !matched.Contains((item.IsGameObject, s.guid))).OrderBy(s => s.distance).Select(s => ((uint, float)?)s).FirstOrDefault();
    }

    private static List<uint>? FoundPhases(SniffedObject item) =>
        item.Sightings.Select(s => s.info.Phases).Where(p => p != null).MinBy(p => p!.Count);

    private static List<uint> Phases(List<List<SniffEvent>> shifts, SniffedObject item)
    {
        if (FoundPhases(item) is { } found)
            return found;
        var (sniff, info) = item.Sightings[0];
        var shift = shifts[sniff].LastOrDefault(e => e.Packet <= info.FirstPacket);
        return shift?.Phases?.Where(p => p != 0 && p != DefaultPhase).Distinct().ToList() ?? new List<uint>();
    }

    private static SniffPreview MakePreview(SniffedObject item, Vector3 position, List<uint> phases)
    {
        Quaternion? rotation = item.IsGameObject && item.First.Rotation is { } r ? new Quaternion(r[0], r[1], r[2], r[3]) : null;
        var orientation = item.First.FirstOrientation ?? (rotation is { } q ? 2 * MathF.Atan2(q.Z, q.W) : 0);
        return new SniffPreview.Spawn(item.Map, item.Entry, !item.IsGameObject, position, orientation, rotation, phases.Count == 1 ? phases[0] : null);
    }

    private async Task<IQuery?> CreateQuery(SniffedObject item, Vector3 position, List<uint> phases, uint? previewGuid)
    {
        var guid = previewGuid ?? (uint)await ids.GetNext(item.IsGameObject ? new GameObjectGuidIdType { Entry = item.Entry } : new CreatureGuidIdType { Entry = item.Entry });
        var phaseId = phases.Count == 1 ? new SmallReadOnlyList<uint>(phases[0]) : default;

        var query = Queries.BeginTransaction(DataDatabaseType.World);
        if (item.IsGameObject)
        {
            var rotation = item.First.Rotation;
            var orientation = item.First.FirstOrientation ?? 0;
            var spawn = new GameObjectSpawnModelEssentials
            {
                Guid = guid, Entry = item.Entry, Map = item.Map, SpawnMask = 1, PhaseMask = 1, PhaseId = phaseId,
                X = position.X, Y = position.Y, Z = position.Z,
                Rotation0 = rotation?[0] ?? 0, Rotation1 = rotation?[1] ?? 0,
                Rotation2 = rotation?[2] ?? MathF.Sin(orientation / 2), Rotation3 = rotation?[3] ?? MathF.Cos(orientation / 2),
                State = item.First.GameObjectState ?? 1, AnimProgress = 100, __comment = item.Name
            };
            query.Add(gameObjects.TryDelete(spawn));
            query.Add(gameObjects.TryInsert(spawn));
        }
        else
        {
            var spawn = new CreatureSpawnModelEssentials
            {
                Guid = guid, Entry = item.Entry, Map = item.Map, SpawnMask = 1, PhaseMask = 1, PhaseId = phaseId,
                X = position.X, Y = position.Y, Z = position.Z, O = item.First.FirstOrientation ?? 0, __comment = item.Name
            };
            query.Add(creatures.TryDelete(spawn));
            query.Add(creatures.TryInsert(spawn));
        }
        return query.Close();
    }
}
