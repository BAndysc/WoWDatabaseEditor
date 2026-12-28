using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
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

        var matched = new List<SpawnMatchDto>();
        var missing = new List<SpawnMatchDto>();
        var spawnCache = new Dictionary<(bool, uint), IReadOnlyList<(uint guid, int map, float x, float y, float z, SmallReadOnlyList<int>? phases)>>();
        var gameObjectEntries = objects.Where(o => o.ObjectType == UniversalHighGuid.GameObject).Select(o => o.Entry).Distinct().ToList();
        var gameObjectSpawns = await GameObjectSpawns.Load(databaseProvider, gameObjectEntries, token);
        foreach (var entry in gameObjectEntries)
            spawnCache[(true, entry)] = gameObjectSpawns.Of(entry).Select(g => (g.Guid, g.Map, g.X, g.Y, g.Z, g.PhaseId)).ToList();
        var choices = (await databaseProvider.GetCreatureSpawnChoicesAsync()).ToLookup(c => c.Entry);
        foreach (var o in objects)
        {
            token.ThrowIfCancellationRequested();
            bool isGo = o.ObjectType == UniversalHighGuid.GameObject;
            if (!spawnCache.TryGetValue((isGo, o.Entry), out var spawns))
            {
                spawns = SpawnChoiceExtensions.WithChoices(o.Entry, await databaseProvider.GetCreaturesByEntryAsync(o.Entry), [.. choices[o.Entry]]).Select(c => (c.Guid, c.Map, c.X, c.Y, c.Z, c.PhaseId)).ToList();
                spawnCache[(isGo, o.Entry)] = spawns;
            }
            var p = o.FirstPosition!;
            (uint guid, float dist, float rank)? best = null;
            foreach (var s in spawns)
            {
                if (o.Map.HasValue && s.map != o.Map.Value)
                    continue;
                var dx = s.x - p[0];
                var dy = s.y - p[1];
                var dz = s.z - p[2];
                var dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                var rank = dist + SniffExtractionContext.PhasePenalty(o.Phases, s.phases);
                if (dist <= input.Radius && (best == null || rank < best.Value.rank))
                    best = (s.guid, dist, rank);
            }
            var dto = new SpawnMatchDto
            {
                Phases = o.Phases,
                SniffGuid = o.Guid,
                Entry = o.Entry,
                Name = SniffQueryHelpers.Name(databaseProvider, collector, o.ObjectType, o.Entry),
                ObjectType = o.ObjectType,
                Spawned = o.Spawned,
                SniffPosition = o.FirstPosition,
                SniffOrientation = o.FirstOrientation,
                DatabaseGuid = best?.guid,
                Distance = best?.dist
            };
            (best.HasValue ? matched : missing).Add(dto);
        }
        return new SniffSpawnMatchOutput
        {
            Map = objects.Select(o => o.Map).FirstOrDefault(m => m.HasValue),
            Matched = matched,
            Missing = missing
        };
    }
}
