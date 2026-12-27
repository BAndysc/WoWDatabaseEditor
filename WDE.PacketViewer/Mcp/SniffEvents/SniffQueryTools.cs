using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Prism.Ioc;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.Common.Utils;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Processing.Processors.Paths;
using WDE.PacketViewer.ViewModels;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>Indexes a sniff once (all packets) and keeps the result while the document is open.</summary>
[AutoRegister]
[SingleInstance]
public class SniffEventIndexService
{
    private readonly IContainerProvider containerProvider;
    private readonly ConditionalWeakTable<PacketDocumentViewModel, Task<SniffEventCollector>> cache = new();

    public SniffEventIndexService(IContainerProvider containerProvider)
    {
        this.containerProvider = containerProvider;
    }

    public Task<SniffEventCollector> Get(PacketDocumentViewModel document)
    {
        lock (cache)
        {
            if (cache.TryGetValue(document, out var task) && !task.IsFaulted && !task.IsCanceled)
                return task;
            var collector = containerProvider.Resolve<SniffEventCollector>();
            task = document.RunOverAllPackets(collector, CancellationToken.None).ContinueWith(t =>
            {
                t.GetAwaiter().GetResult();
                return collector;
            });
            cache.AddOrUpdate(document, task);
            return task;
        }
    }
}

internal static class SniffQueryHelpers
{
    /// <summary>A full guid as sniff_objects lists it, or its last hex digits ("3D397F") when they identify one
    /// object of the sniff.</summary>
    public static string ResolveGuid(SniffEventCollector collector, string guid, uint? entry = null)
    {
        var wanted = guid.Trim();
        if (collector.Objects.Values.Any(o => string.Equals(o.Guid, wanted, StringComparison.OrdinalIgnoreCase)))
            return wanted;
        var suffix = wanted.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? wanted[2..] : wanted;
        if (suffix.Length == 0 || !suffix.All(Uri.IsHexDigit))
            return wanted;
        var matches = collector.Objects.Values.Where(o => o.Guid.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                                                          (entry == null || o.Entry == entry)).ToList();
        if (matches.Count == 1)
            return matches[0].Guid;
        if (matches.Count > 1)
            throw new McpToolException($"'{guid}' matches {matches.Count} objects: " +
                                       string.Join(", ", matches.Take(8).Select(o => $"{o.Guid} (entry {o.Entry})")) +
                                       (matches.Count > 8 ? ", ..." : "") + " - give more digits, the full guid or the entry");
        return wanted;
    }

    public static async Task<(PacketDocumentViewModel, SniffEventCollector)> Load(IDocumentManager documentManager,
        SniffEventIndexService index, int documentIndex, CancellationToken token)
    {
        var document = PacketMcpHelpers.GetPacketDocument(documentManager, documentIndex);
        await PacketMcpHelpers.WaitUntilIdle(document, token);
        var task = index.Get(document);
        var winner = await Task.WhenAny(task, Task.Delay(TimeSpan.FromMinutes(5), token));
        token.ThrowIfCancellationRequested();
        if (winner != task)
            throw new McpToolException("Indexing the sniff takes too long - try again in a moment");
        return (document, await task);
    }

    public static string? Name(ICachedDatabaseProvider db, SniffEventCollector sniff, UniversalHighGuid? objectType, uint? entry)
    {
        if (entry is not { } e || e == 0)
            return null;
        return objectType switch
        {
            UniversalHighGuid.GameObject => db.GetCachedGameObjectTemplate(e)?.Name ?? sniff.GameObjectNames.GetValueOrDefault(e),
            UniversalHighGuid.Player => null,
            _ => db.GetCachedCreatureTemplate(e)?.Name ?? sniff.CreatureNames.GetValueOrDefault(e)
        };
    }
}

// ---- sniff_objects ---------------------------------------------------------------------------------

public sealed class SniffObjectsInput
{
    [Description("Index of the packet viewer document (packet_documents)")]
    public int DocumentIndex { get; init; }
    [Description("Only objects seen at or after this packet id")]
    public int? FromPacket { get; init; }
    [Description("Only objects seen at or before this packet id")]
    public int? ToPacket { get; init; }
    [Description("Only this creature/gameobject entry")]
    public uint? Entry { get; init; }
    [Description("Only this object type: Creature, GameObject, Player, Vehicle, Pet")]
    public UniversalHighGuid? ObjectType { get; init; }
    [Description("Case-insensitive substring of the creature/gameobject name")]
    public string? Name { get; init; }
    public int Offset { get; init; }
    public const int MaxLimit = 1000;
    [Description("Max objects to return (default 100, at most 1000: page with offset)")]
    public int Limit { get; init; } = 100;
}

public sealed class SniffObjectDto
{
    public required string Guid { get; init; }
    public uint Entry { get; init; }
    public string? Name { get; init; }
    public required UniversalHighGuid ObjectType { get; init; }
    public int? Map { get; init; }
    public int FirstPacket { get; init; }
    public int LastPacket { get; init; }
    public int? DespawnPacket { get; init; }
    [Description("true = spawned while the player watched (summon/respawn), false = already there when it came in range")]
    public bool Spawned { get; init; }
    [Description("Who summoned or created it (guid). Omitted = nobody, as far as the sniff tells")]
    public string? SummonedBy { get; init; }
    [Description("The spell which created it")]
    public uint? CreatedBySpell { get; init; }
    public float[]? FirstPosition { get; init; }
    public float? FirstOrientation { get; init; }
    public long? Faction { get; init; }
    public long? NpcFlags { get; init; }
    public long? DisplayId { get; init; }
    [Description("The phase of the object (one of these): it appeared or disappeared together with the phase of the player. Omitted = nothing tells that it is phased")]
    public List<uint>? Phases { get; init; }
    public required SniffEventCounts EventCounts { get; init; }
}

public sealed class SniffObjectsOutput
{
    public string? PlayerGuid { get; init; }
    public int Total { get; init; }
    public required List<SniffObjectDto> Objects { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SniffObjectsTool : McpTool<SniffObjectsInput, SniffObjectsOutput>
{
    private readonly IDocumentManager documentManager;
    private readonly SniffEventIndexService index;
    private readonly ICachedDatabaseProvider databaseProvider;

    public SniffObjectsTool(IDocumentManager documentManager, SniffEventIndexService index, ICachedDatabaseProvider databaseProvider)
    {
        this.documentManager = documentManager;
        this.index = index;
        this.databaseProvider = databaseProvider;
    }

    public override string Name => "sniff_objects";
    public override string Description => "Lists the creatures/gameobjects/players seen in an open sniff (optionally in a packet range, e.g. " +
        "a quest's range from the 'Quest packet ranges' dumper): guid, entry, name, first/last packet, whether it was spawned (summon) or already there, " +
        "who summoned it and with which spell, first position, faction/npcflags/display and how many events of each type it has (see sniff_events). " +
        "The sniff is indexed once on the first call (all packets, the filter doesn't apply).";

    protected override async Task<SniffObjectsOutput> Execute(SniffObjectsInput input, CancellationToken token)
    {
        var (_, collector) = await SniffQueryHelpers.Load(documentManager, index, input.DocumentIndex, token);
        var all = collector.Objects.Values
            .Where(o => (input.FromPacket is not { } from || o.LastPacket >= from) &&
                        (input.ToPacket is not { } to || o.FirstPacket <= to) &&
                        (input.Entry is not { } entry || o.Entry == entry) &&
                        (input.ObjectType == null || o.ObjectType == input.ObjectType))
            .Select(o => (o, name: SniffQueryHelpers.Name(databaseProvider, collector, o.ObjectType, o.Entry)))
            .Where(p => input.Name == null || (p.name?.Contains(input.Name, StringComparison.OrdinalIgnoreCase) ?? false))
            .OrderBy(p => p.o.FirstPacket)
            .ToList();
        return new SniffObjectsOutput
        {
            PlayerGuid = collector.PlayerGuid is { } player
                ? collector.Objects.Values.FirstOrDefault(o => o.ObjectType == UniversalHighGuid.Player
                && o.Guid == Utils.GuidExtensions.ToHexString(ref player))?.Guid ?? Utils.GuidExtensions.ToHexString(ref player) : null,
            Total = all.Count,
            Objects = all.Skip(Math.Max(0, input.Offset)).Take(Math.Clamp(input.Limit, 1, SniffObjectsInput.MaxLimit)).Select(p => new SniffObjectDto
            {
                Guid = p.o.Guid,
                Entry = p.o.Entry,
                Name = p.name,
                ObjectType = p.o.ObjectType,
                Map = p.o.Map,
                FirstPacket = p.o.FirstPacket,
                LastPacket = p.o.LastPacket,
                DespawnPacket = p.o.DespawnPacket,
                Spawned = p.o.Spawned,
                SummonedBy = p.o.SummonedBy,
                CreatedBySpell = p.o.CreatedBySpell,
                FirstPosition = p.o.FirstPosition,
                FirstOrientation = p.o.FirstOrientation,
                Faction = p.o.Faction,
                NpcFlags = p.o.NpcFlags,
                DisplayId = p.o.DisplayId,
                Phases = p.o.Phases,
                EventCounts = p.o.EventCounts
            }).ToList()
        };
    }
}

// ---- sniff_events ----------------------------------------------------------------------------------

public sealed class SniffEventsInput
{
    [Description("Index of the packet viewer document (packet_documents)")]
    public int DocumentIndex { get; init; }
    public int? FromPacket { get; init; }
    public int? ToPacket { get; init; }
    [Description("Only events of this object - as the actor, or as a target. The full guid as returned by sniff_objects, or its last hex digits (e.g. 3D397F) when they identify one object")]
    public string? Guid { get; init; }
    [Description("Only events of objects with this entry, as the actor")]
    public uint? Entry { get; init; }
    [Description("With entry: also what others do to these objects, e.g. the spells which a player casts on them")]
    public bool IncludeTargets { get; init; }
    [Description("Only these event types: chat, emote, sound, object_sound, music, scene_play (id = scene, 0 or none = started by its script package), scene_trigger (text = name of the event of the scene), scene_complete, scene_skipped (by the player), scene_cancel (by the server), cinematic, movie, anim_kit_oneshot, anim_kit_set, spell_visual_kit, spell_visual (of a spell without its cast, position = where it goes), spell_cast_start, spell_cast, spell_cast_failed, aura_applied, aura_removed, gossip_hello, gossip_menu, gossip_select, vendor_list (count = items), loot (id = 1 corpse, 2 pickpocketing, 3 fishing, 6 skinning, value = copper, options = items), quest_details (the window which offers a quest), quest_offer_reward (the window of the reward, with its text), quest_accept, quest_objectives_complete, quest_reward, quest_failed, quest_kill_credit, player_use_gameobject, player_spell_click, player_use_item, player_enter_areatrigger, player_leave_areatrigger, phase_shift, move, move_random, turn (only the facing changes), jump, vehicle_enter, vehicle_exit, spawn, in_range, despawn, out_of_range, death, combat_enter, combat_exit, ai_reaction (Hostile = the moment of aggro), gameobject_state (a door opens, something is used), gameobject_custom_anim, gameobject_anim_kit, quest_mark (the ! or ? above a quest giver changed), world_state (only changes), weather, npc_flags_changed, faction_changed, display_changed, stand_state (sits, kneels, sleeps...), emote_state (an emote which stays)")]
    public List<SniffEventType>? Types { get; init; }
    [Description("Drop path points from move events (only start/end), for a compact overview")]
    public bool NoPathPoints { get; init; }
    public int Offset { get; init; }
    public const int MaxLimit = 2000;
    [Description("Max events to return (default 200, at most 2000: page with offset)")]
    public int Limit { get; init; } = 200;
}

public sealed class SniffEventDto
{
    public required SniffEvent Event { get; init; }
    public string? Name { get; init; }
    public string? SpellName { get; init; }
    public string? TargetName { get; init; }
    public string? QuestName { get; init; }
}

public sealed class SniffEventsOutput
{
    public int Total { get; init; }
    public bool Truncated { get; init; }
    public required List<SniffEventDto> Events { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SniffEventsTool : McpTool<SniffEventsInput, SniffEventsOutput>
{
    private readonly IDocumentManager documentManager;
    private readonly SniffEventIndexService index;
    private readonly ICachedDatabaseProvider databaseProvider;
    private readonly ISpellService spellService;

    public SniffEventsTool(IDocumentManager documentManager, SniffEventIndexService index,
        ICachedDatabaseProvider databaseProvider, ISpellService spellService)
    {
        this.documentManager = documentManager;
        this.index = index;
        this.databaseProvider = databaseProvider;
        this.spellService = spellService;
    }

    public override string Name => "sniff_events";
    public override string Description => "Returns what happened in an open sniff as structured events (JSON), filtered by packet range, " +
        "object guid/entry and event types, paged: chat lines (with emote/sound), spell casts (caster, targets, destination), aura changes, " +
        "gossip menus/selections, quest accept/kill credit/complete/reward, player interactions (use gameobject/item, spell click, area triggers), paths (from, " +
        "points, waits, duration; not what a creature walks or turns while it fights: packet_get shows these packets), spawns/despawns (position, despawn timer), " +
        "deaths, combat and aggro, marks of quest givers, world states, weather, npcflags/faction/display changes, " +
        "phase shifts (with the phases which came and went). Use it to turn a sniff into scripts: e.g. a quest's packet range + the quest giver's guid. " +
        "Time is ms from the start of the sniff.";

    protected override async Task<SniffEventsOutput> Execute(SniffEventsInput input, CancellationToken token)
    {
        var (_, collector) = await SniffQueryHelpers.Load(documentManager, index, input.DocumentIndex, token);
        var wantedGuid = input.Guid == null ? null : SniffQueryHelpers.ResolveGuid(collector, input.Guid, input.Entry);
        var types = input.Types?.ToHashSet();
        var entryByGuid = collector.Objects.Values.ToDictionary(o => o.Guid, o => (o.Entry, o.ObjectType));
        var filtered = collector.Events
            .Where(e => (input.FromPacket is not { } from || e.Packet >= from) &&
                        (input.ToPacket is not { } to || e.Packet <= to) &&
                        (types == null || types.Contains(e.Type)) &&
                        (input.Entry is not { } entry || e.Entry == entry || input.IncludeTargets && IsTargeted(e, entry)) &&
                        (wantedGuid == null || string.Equals(e.Guid, wantedGuid, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(e.Target, wantedGuid, StringComparison.OrdinalIgnoreCase) ||
                         (e.Targets?.Any(t => string.Equals(t, wantedGuid, StringComparison.OrdinalIgnoreCase)) ?? false)))
            .ToList();
        bool IsTargeted(SniffEvent e, uint entry) => IsOf(e.Target, entry) || (e.Targets?.Any(t => IsOf(t, entry)) ?? false);
        bool IsOf(string? guid, uint entry) => guid != null && entryByGuid.TryGetValue(guid, out var target) && target.Entry == entry;

        var limit = Math.Clamp(input.Limit, 1, SniffEventsInput.MaxLimit);
        var page = filtered.Skip(Math.Max(0, input.Offset)).Take(limit).Select(e =>
        {
            var ev = e;
            if (input.NoPathPoints && e.Points is { Count: > 2 })
                ev = e.WithPoints([e.Points[0], e.Points[^1]]);
            string? targetName = null;
            if (e.Target != null && entryByGuid.TryGetValue(e.Target, out var target))
                targetName = SniffQueryHelpers.Name(databaseProvider, collector, target.ObjectType, target.Entry);
            return new SniffEventDto
            {
                Event = ev,
                Name = SniffQueryHelpers.Name(databaseProvider, collector, e.ObjectType, e.Entry),
                SpellName = e.Spell is { } spell && spellService.Exists(spell) ? spellService.GetName(spell) : null,
                TargetName = targetName,
                QuestName = e.Quest is { } quest ? databaseProvider.GetCachedQuestTemplate(quest)?.Name : null
            };
        }).ToList();
        return new SniffEventsOutput
        {
            Total = filtered.Count,
            Truncated = input.Offset + page.Count < filtered.Count,
            Events = page
        };
    }
}

// ---- sniff_paths -----------------------------------------------------------------------------------

public sealed class SniffPathsInput
{
    [Description("Index of the packet viewer document (packet_documents)")]
    public int DocumentIndex { get; init; }
    [Description("Guid of the creature (sniff_objects) or its last hex digits (e.g. 3D397F) when they identify one object")]
    public required string Guid { get; init; }
    [Description("Optional: also export the paths as SQL in this format (exporter id, see the error for the list), e.g. for the core's waypoint table")]
    public string? ExportFormat { get; init; }
    [Description("First path number used by the SQL export (default 1)")]
    public int BasePathNumber { get; init; } = 1;
    [Description("Narrows a short guid to the object of this entry")]
    public uint? Entry { get; init; }
    [Description("With exportFormat: also execute the exported SQL - recorded in the active editor session as the editors' items (the waypoint path tables), like the 3D waypoint editor's save. Preview first (false).")]
    public bool Execute { get; init; }
}

public sealed class SniffPathDto
{
    public int FirstPacket { get; init; }
    public uint DurationMs { get; init; }
    public bool FirstAfterSpawn { get; init; }
    public bool DespawnsAfterPath { get; init; }
    [Description("Where it stood before the first point")]
    public required float[] From { get; init; }
    [Description("Points in order; wait = ms the creature stood still before moving on from the previous point")]
    public required List<SniffPathPoint> Points { get; init; }
}

public sealed class SniffPathPoint
{
    public required float[] Position { get; init; }
    public uint? WaitMs { get; init; }
    public float? Orientation { get; init; }
    [Description("Yards per second on the way to this point and the next ones, only at the first point of each move packet")]
    public float? Speed { get; init; }
}

public sealed class SniffPathsOutput
{
    public float RandomMovementRatio { get; init; }
    public required List<SniffPathDto> Paths { get; init; }
    public string? Sql { get; init; }
    public bool Executed { get; init; }
    public List<string>? SessionWarnings { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SniffPathsTool : McpTool<SniffPathsInput, SniffPathsOutput>
{
    private readonly IDocumentManager documentManager;
    private readonly SniffEventIndexService index;
    private readonly IEnumerable<ISniffWaypointsExporter> exporters;
    private readonly Lazy<IMySqlExecutor> executor;
    private readonly Lazy<IMcpWriteRecorder> writeRecorder;

    public SniffPathsTool(IDocumentManager documentManager, SniffEventIndexService index, IEnumerable<ISniffWaypointsExporter> exporters,
        Lazy<IMySqlExecutor> executor, Lazy<IMcpWriteRecorder> writeRecorder)
    {
        this.documentManager = documentManager;
        this.index = index;
        this.exporters = exporters;
        this.executor = executor;
        this.writeRecorder = writeRecorder;
    }

    public override string Name => "sniff_paths";
    public override string Description => "Returns the movement paths of one creature in an open sniff (points, waits, durations, " +
        "whether it moved randomly) and optionally exports them as SQL for a waypoint table (the same exporters as the 'Creature waypoints dump') - with " +
        "execute=true the export is written to the database and recorded in the editor session.";

    protected override async Task<SniffPathsOutput> Execute(SniffPathsInput input, CancellationToken token)
    {
        var (_, collector) = await SniffQueryHelpers.Load(documentManager, index, input.DocumentIndex, token);
        var wantedGuid = SniffQueryHelpers.ResolveGuid(collector, input.Guid, input.Entry);
        var guid = collector.Waypoints.State.Keys.FirstOrDefault(g => string.Equals(Utils.GuidExtensions.ToHexString(ref g), wantedGuid, StringComparison.OrdinalIgnoreCase));
        if (!collector.Waypoints.State.TryGetValue(guid, out var state))
            throw new McpToolException($"No movement of {input.Guid} in this sniff");

        var paths = state.Paths.Select(p => new SniffPathDto
        {
            FirstPacket = p.FirstPacketNumber,
            DurationMs = p.TotalMoveTime,
            FirstAfterSpawn = p.IsFirstPathAfterSpawn,
            DespawnsAfterPath = p.DestroysAfterPath,
            From = p.Segments is [var first, ..] ? [first.InitialNpcPosition.X, first.InitialNpcPosition.Y, first.InitialNpcPosition.Z] : [],
            Points = p.Segments.SelectMany(s => s.Waypoints.Select((w, i) => new SniffPathPoint
            {
                Position = new[] { w.X, w.Y, w.Z },
                WaitMs = i == 0 && s.Wait.HasValue ? (uint)s.Wait.Value.TotalMilliseconds : null,
                Orientation = i == s.Waypoints.Count - 1 ? s.FinalOrientation : null,
                Speed = i == 0 && s.MoveTime > 0 ? MathF.Round(s.FinalLength() / s.MoveTime * 1000, 2) : null
            })).ToList()
        }).ToList();

        string? sql = null;
        if (input.ExportFormat != null)
        {
            var exporter = exporters.FirstOrDefault(e => string.Equals(e.Id, input.ExportFormat, StringComparison.OrdinalIgnoreCase));
            if (exporter == null)
                throw new McpToolException($"Unknown export format '{input.ExportFormat}'. Formats: {string.Join(", ", exporters.Select(e => $"{e.Id} ({e.Name})"))}");
            var sb = new StringBuilder();
            await exporter.Export(sb, input.BasePathNumber, guid, state, collector.RandomMovement.RandomMovementPacketRatio(guid));
            sql = sb.ToString();
        }

        IReadOnlyList<string>? sessionWarnings = null;
        if (input.Execute)
        {
            if (sql == null)
                throw new McpToolException("execute needs exportFormat (the waypoint table format to write)");
            var query = WDE.SqlQueryGenerator.Queries.Raw(DataDatabaseType.World, sql);
            try
            {
                sessionWarnings = await writeRecorder.Value.ExecuteAndRecord($"sniff path of {wantedGuid} ({input.ExportFormat})", query,
                    () => executor.Value.ExecuteSql(query));
            }
            catch (IMySqlExecutor.DatabaseExecutorException e)
            {
                throw new McpToolException("Executing the path SQL failed: " + (e.InnerException?.Message ?? e.Message));
            }
        }

        return new SniffPathsOutput
        {
            RandomMovementRatio = collector.RandomMovement.RandomMovementPacketRatio(guid),
            Paths = paths,
            Sql = sql,
            Executed = input.Execute,
            SessionWarnings = sessionWarnings is { Count: > 0 } ? sessionWarnings.ToList() : null
        };
    }
}

// ---- sniff_spawn_match -----------------------------------------------------------------------------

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
        var (_, collector) = await SniffQueryHelpers.Load(documentManager, index, input.DocumentIndex, token);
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
        foreach (var o in objects)
        {
            token.ThrowIfCancellationRequested();
            bool isGo = o.ObjectType == UniversalHighGuid.GameObject;
            if (!spawnCache.TryGetValue((isGo, o.Entry), out var spawns))
            {
                spawns = (await databaseProvider.GetCreaturesByEntryAsync(o.Entry)).Select(c => (c.Guid, c.Map, c.X, c.Y, c.Z, c.PhaseId)).ToList();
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
