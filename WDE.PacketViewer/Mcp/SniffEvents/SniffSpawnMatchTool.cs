using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.Common.Utils;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

public sealed class SniffSpawnMatchInput
{
    [Description("Index of the packet viewer document (packet_documents)")]
    public int DocumentIndex { get; init; }
    public int? FromPacket { get; init; }
    public int? ToPacket { get; init; }
    [Description("Only this entry")]
    public uint? Entry { get; init; }
    [Description("Max distance in yards between the sniffed position and a database spawn (default 5)")]
    public float Radius { get; init; } = 5;
    [Description("Also check objects that were spawned while watched (summons, respawns) - by default only the ones that were already there")]
    public bool IncludeSpawned { get; init; }
}

public sealed class SpawnMatchDto
{
    public required string SniffGuid { get; init; }
    public uint Entry { get; init; }
    public string? Name { get; init; }
    public required UniversalHighGuid ObjectType { get; init; }
    public bool Spawned { get; init; }
    public float[]? SniffPosition { get; init; }
    public float? SniffOrientation { get; init; }
    public uint? DatabaseGuid { get; init; }
    public float? Distance { get; init; }
    [Description("The phase of the object (one of these), as in sniff_objects")]
    public List<uint>? Phases { get; init; }
}

public sealed class SniffSpawnMatchOutput
{
    public int? Map { get; init; }
    [Description("Sniffed objects with a database spawn of the same entry nearby")]
    public required List<SpawnMatchDto> Matched { get; init; }
    [Description("Sniffed objects without a database spawn nearby - candidates for new spawns (or summons)")]
    public required List<SpawnMatchDto> Missing { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SniffSpawnMatchTool : McpTool<SniffSpawnMatchInput, SniffSpawnMatchOutput>
{
    private readonly IDocumentManager documentManager;
    private readonly SniffEventIndexService index;
    private readonly ICachedDatabaseProvider databaseProvider;

    public SniffSpawnMatchTool(IDocumentManager documentManager, SniffEventIndexService index, ICachedDatabaseProvider databaseProvider)
    {
        this.documentManager = documentManager;
        this.index = index;
        this.databaseProvider = databaseProvider;
    }

    public override string Name => "sniff_spawn_match";
    public override string Description => "Matches the creatures/gameobjects of an open sniff (optionally a packet range) with the spawns in the database: " +
        "same entry, same map, nearest within a radius. Returns the matched pairs (sniff guid -> database guid, " +
        "distance) and the sniffed objects that have no database spawn yet (with their sniffed position, for spawn_create or the spawn tables).";

    protected override async Task<SniffSpawnMatchOutput> Execute(SniffSpawnMatchInput input, CancellationToken token)
    {
        var collector = await SniffQueryHelpers.Load(documentManager, index, input.DocumentIndex, token);
        var objects = collector.Objects.Values
            .Where(o => o.ObjectType is UniversalHighGuid.Creature or UniversalHighGuid.GameObject or UniversalHighGuid.Vehicle &&
                        o.FirstPosition != null && o.Entry != 0 &&
                        (input.IncludeSpawned || !o.Spawned) &&
                        (input.FromPacket is not { } from || o.LastPacket >= from) &&
                        (input.ToPacket is not { } to || o.FirstPacket <= to) &&
                        (input.Entry is not { } entry || o.Entry == entry))
            .ToList();

        var spawns = await LoadSpawns(objects, token);
        var matched = new List<SpawnMatchDto>();
        var missing = new List<SpawnMatchDto>();
        foreach (var o in objects)
        {
            var closest = FindClosest(o, spawns[new SpawnKey(IsGameObject(o), o.Entry)], input.Radius);
            (closest.HasValue ? matched : missing).Add(new SpawnMatchDto
            {
                Phases = o.Phases,
                SniffGuid = o.Guid,
                Entry = o.Entry,
                Name = SniffQueryHelpers.Name(databaseProvider, collector, o.ObjectType, o.Entry),
                ObjectType = o.ObjectType,
                Spawned = o.Spawned,
                SniffPosition = o.FirstPosition,
                SniffOrientation = o.FirstOrientation,
                DatabaseGuid = closest?.Guid,
                Distance = closest?.Distance
            });
        }
        return new SniffSpawnMatchOutput
        {
            Map = objects.Select(o => o.Map).FirstOrDefault(m => m.HasValue),
            Matched = matched,
            Missing = missing
        };
    }

    private readonly record struct SpawnKey(bool IsGameObject, uint Entry);
    private readonly record struct SpawnPlace(uint Guid, int Map, Vector3 Position, SmallReadOnlyList<int>? Phases);
    private readonly record struct ClosestSpawn(uint Guid, float Distance);

    private static bool IsGameObject(SniffObjectInfo o) => o.ObjectType == UniversalHighGuid.GameObject;

    private async Task<ILookup<SpawnKey, SpawnPlace>> LoadSpawns(IReadOnlyList<SniffObjectInfo> objects, CancellationToken token)
    {
        var entries = objects.ToLookup(IsGameObject, o => o.Entry);
        var gameObjectEntries = entries[true].Distinct().ToList();
        var gameObjects = await GameObjectSpawns.Load(databaseProvider, gameObjectEntries, token);
        var places = gameObjectEntries.SelectMany(entry => gameObjects.Of(entry)
            .Select(g => (Key: new SpawnKey(true, entry), Place: new SpawnPlace(g.Guid, g.Map, new Vector3(g.X, g.Y, g.Z), g.PhaseId)))).ToList();
        var choices = (await databaseProvider.GetCreatureSpawnChoicesAsync()).ToLookup(c => c.Entry);
        foreach (var entry in entries[false].Distinct())
        {
            token.ThrowIfCancellationRequested();
            foreach (var c in SpawnChoiceExtensions.WithChoices(entry, await databaseProvider.GetCreaturesByEntryAsync(entry), [.. choices[entry]]))
                places.Add((new SpawnKey(false, entry), new SpawnPlace(c.Guid, c.Map, new Vector3(c.X, c.Y, c.Z), c.PhaseId)));
        }
        return places.ToLookup(p => p.Key, p => p.Place);
    }

    /// <returns>null = there is none in the radius</returns>
    private static ClosestSpawn? FindClosest(SniffObjectInfo o, IEnumerable<SpawnPlace> spawns, float radius)
    {
        ClosestSpawn? closest = null;
        var lowestRank = float.MaxValue;
        var position = new Vector3(o.FirstPosition![0], o.FirstPosition[1], o.FirstPosition[2]);
        foreach (var spawn in spawns)
        {
            if (o.Map.HasValue && spawn.Map != o.Map.Value)
                continue;
            var distance = Vector3.Distance(position, spawn.Position);
            var rank = distance + SniffExtractionContext.PhasePenalty(o.Phases, spawn.Phases);
            if (distance > radius || rank >= lowestRank)
                continue;
            lowestRank = rank;
            closest = new ClosestSpawn(spawn.Guid, distance);
        }
        return closest;
    }
}
