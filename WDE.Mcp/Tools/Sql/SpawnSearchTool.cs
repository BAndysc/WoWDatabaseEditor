using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;

namespace WDE.Mcp.Tools.Sql;

public sealed class SpawnSearchInput
{
    [Description("Map id")]
    public required int Map { get; init; }
    [Description("Center X (with y) - omit x/y to search the whole map (then entry is required)")]
    public float? X { get; init; }
    public float? Y { get; init; }
    [Description("Optional center Z: when given, the distance is 3D")]
    public float? Z { get; init; }
    [Description("Radius in yards around x/y (default 30)")]
    public float Radius { get; init; } = 30;
    [Description("Only this creature/gameobject entry")]
    public uint? Entry { get; init; }
    [Description("creature, gameobject or both (default both)")]
    public string Kind { get; init; } = "both";
    [Description("Max results (default 50), nearest first")]
    public int Limit { get; init; } = 50;
}

public sealed record SpawnSearchHit
{
    public required string Kind { get; init; }
    public required uint Guid { get; init; }
    public required uint Entry { get; init; }
    public string? Name { get; init; }
    public required float X { get; init; }
    public required float Y { get; init; }
    public required float Z { get; init; }
    public required float Orientation { get; init; }
    public float? Distance { get; init; }
    public uint? PhaseMask { get; init; }
    public List<int>? PhaseId { get; init; }
    public int? PhaseGroup { get; init; }
    public string? MovementType { get; init; }
    public float? WanderDistance { get; init; }
    public int? SpawnTimeSecs { get; init; }
    [Description("Only when the spawn time is a random one between two")]
    public int? SpawnTimeSecsMax { get; init; }
    [Description("One of these entries appears on the spawn (entry can be 0 then), null = always the same")]
    public List<uint>? OneOfEntries { get; init; }
    [Description("ScriptName of the spawn (C++ AI of this spawn only)")]
    public string? ScriptName { get; init; }
    [Description("The spawn has its own guid SmartScript (entryorguid = -guid)")]
    public bool GuidSmartScript { get; init; }
}

public sealed class SpawnSearchOutput
{
    public required int Total { get; init; }
    public required List<SpawnSearchHit> Spawns { get; init; }
}

/// <summary>Spawns near a point (or all spawns of an entry on a map) from the editor's spawn cache.</summary>
[AutoRegister]
[SingleInstance]
public class SpawnSearchTool : McpTool<SpawnSearchInput, SpawnSearchOutput>
{
    private readonly ICachedDatabaseProvider databaseProvider;
    private readonly IMySqlExecutor worldExecutor;

    public SpawnSearchTool(ICachedDatabaseProvider databaseProvider, IMySqlExecutor worldExecutor)
    {
        this.databaseProvider = databaseProvider;
        this.worldExecutor = worldExecutor;
    }

    public override string Name => "spawn_search";
    public override string Description => "Finds creature/gameobject spawns in the world database near a position (map + x/y [+z] + radius) or all spawns of an entry on a map: guid, entry, name, position, distance, phases (PhaseId/PhaseGroup or phaseMask), movement, spawn time, the spawn's ScriptName and whether it has its own guid SmartScript. Nearest first.";

    protected override async Task<SpawnSearchOutput> Execute(SpawnSearchInput input, CancellationToken token)
    {
        bool hasCenter = input.X.HasValue && input.Y.HasValue;
        if (!hasCenter && input.Entry == null)
            throw new McpToolException("Give x/y (+ radius) or an entry");
        var kind = input.Kind.Trim().ToLowerInvariant();
        if (kind is not ("both" or "creature" or "gameobject"))
            throw new McpToolException("kind is creature, gameobject or both");

        float? Distance(float x, float y, float z)
        {
            if (!hasCenter)
                return null;
            var dx = x - input.X!.Value;
            var dy = y - input.Y!.Value;
            var dz = input.Z.HasValue ? z - input.Z.Value : 0;
            return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        }
        bool Inside(float? distance) => distance == null || distance <= input.Radius;

        var hits = new List<SpawnSearchHit>();
        if (kind is "both" or "creature")
        {
            var choices = await databaseProvider.GetCreatureSpawnChoicesAsync();
            var entriesOf = choices.ToLookup(c => c.Spawn.Guid, c => c.Entry);
            IEnumerable<ICreature> creatures = input.Entry is { } entry
                ? SpawnChoiceExtensions.WithChoices(entry, await databaseProvider.GetCreaturesByEntryAsync(entry), [.. choices.Where(c => c.Entry == entry)])
                : await databaseProvider.GetCreaturesAsync();
            foreach (var c in creatures)
            {
                if (c.Map != input.Map)
                    continue;
                var distance = Distance(c.X, c.Y, c.Z);
                if (!Inside(distance))
                    continue;
                hits.Add(new SpawnSearchHit
                {
                    Kind = "creature", Guid = c.Guid, Entry = c.Entry, Name = databaseProvider.GetCachedCreatureTemplate(c.Entry)?.Name,
                    X = c.X, Y = c.Y, Z = c.Z, Orientation = c.O, Distance = distance,
                    PhaseMask = c.PhaseMask, PhaseId = c.PhaseId?.ToList(), PhaseGroup = c.PhaseGroup,
                    MovementType = c.MovementType.ToString(), WanderDistance = c.WanderDistance,
                    SpawnTimeSecs = SecondsOf(c.Respawn), SpawnTimeSecsMax = MaxSecondsOf(c.Respawn), OneOfEntries = OneOf((c as ChosenCreature)?.Spawn.Entry ?? c.Entry, entriesOf[c.Guid])
                });
            }
        }
        if (kind is "both" or "gameobject")
        {
            var choices = await databaseProvider.GetGameObjectSpawnChoicesAsync();
            var entriesOf = choices.ToLookup(c => c.Spawn.Guid, c => c.Entry);
            IEnumerable<IGameObject> gameObjects = input.Entry is { } entry
                ? SpawnChoiceExtensions.WithChoices(entry, await databaseProvider.GetGameObjectsByEntryAsync(entry), [.. choices.Where(c => c.Entry == entry)])
                : await databaseProvider.GetGameObjectsAsync();
            foreach (var g in gameObjects)
            {
                if (g.Map != input.Map)
                    continue;
                var distance = Distance(g.X, g.Y, g.Z);
                if (!Inside(distance))
                    continue;
                hits.Add(new SpawnSearchHit
                {
                    Kind = "gameobject", Guid = g.Guid, Entry = g.Entry, Name = databaseProvider.GetCachedGameObjectTemplate(g.Entry)?.Name,
                    X = g.X, Y = g.Y, Z = g.Z, Orientation = g.Orientation, Distance = distance,
                    PhaseMask = g.PhaseMask, PhaseId = g.PhaseId?.ToList(), PhaseGroup = g.PhaseGroup,
                    SpawnTimeSecs = SecondsOf(g.Respawn), SpawnTimeSecsMax = MaxSecondsOf(g.Respawn), OneOfEntries = OneOf((g as ChosenGameObject)?.Spawn.Entry ?? g.Entry, entriesOf[g.Guid])
                });
            }
        }

        var total = hits.Count;
        var page = hits.OrderBy(h => h.Distance ?? 0).ThenBy(h => h.Guid).Take(Math.Clamp(input.Limit, 1, 500)).ToList();
        page = await AddDatabaseDetails(page);
        return new SpawnSearchOutput { Total = total, Spawns = page };
    }

    private static int? SecondsOf(RespawnTime time) => time == default ? null : time.Min;

    private static int? MaxSecondsOf(RespawnTime time) => time.Max > time.Min ? time.Max : null;

    private static List<uint>? OneOf(uint own, IEnumerable<uint> others) =>
        others.Concat(own == 0 ? [] : [own]).Distinct().Order().ToList() is { Count: > 1 } entries ? entries : null;

    // ScriptName / guid SmartScript - columns the spawn cache does not carry; best effort per core
    private async Task<List<SpawnSearchHit>> AddDatabaseDetails(List<SpawnSearchHit> hits)
    {
        if (!worldExecutor.IsConnected || hits.Count == 0)
            return hits;
        var scripts = new Dictionary<(string kind, uint guid), string?>();
        var guidScripts = new HashSet<long>();
        foreach (var (kind, table) in new[] { ("creature", "creature"), ("gameobject", "gameobject") })
        {
            var guids = hits.Where(h => h.Kind == kind).Select(h => h.Guid).ToList();
            if (guids.Count == 0)
                continue;
            try
            {
                var result = await worldExecutor.ExecuteSelectSql($"SELECT `guid`, `ScriptName` FROM `{table}` WHERE `guid` IN ({string.Join(",", guids)})");
                foreach (var row in result)
                    scripts[(kind, Convert.ToUInt32(result.Value(row, 0)))] = result.IsNull(row, 1) ? null : Convert.ToString(result.Value(row, 1));
            }
            catch (Exception)
            {
                // a core without these columns
            }
            try
            {
                var sourceType = kind == "creature" ? 0 : 1;
                var result = await worldExecutor.ExecuteSelectSql($"SELECT DISTINCT `entryorguid` FROM `smart_scripts` WHERE `source_type` = {sourceType} AND `entryorguid` IN ({string.Join(",", guids.Select(g => -(long)g))})");
                foreach (var row in result)
                    guidScripts.Add((kind == "creature" ? 0 : 1L << 40) - Convert.ToInt64(result.Value(row, 0)));
            }
            catch (Exception)
            {
                // no smart_scripts on this core
            }
        }
        return hits.Select(h =>
        {
            var script = scripts.GetValueOrDefault((h.Kind, h.Guid));
            var key = (h.Kind == "creature" ? 0 : 1L << 40) + h.Guid;
            return h with
            {
                Distance = h.Distance is { } distance ? MathF.Round(distance, 2) : null,
                ScriptName = string.IsNullOrEmpty(script) ? null : script, GuidSmartScript = guidScripts.Contains(key)
            };
        }).ToList();
    }
}
