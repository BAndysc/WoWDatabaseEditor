using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

public sealed class SniffQuestSummaryInput
{
    [Description("Packet viewer document index (packet_documents)")]
    public required int DocumentIndex { get; init; }
    [Description("Quest id: the window is from its accept to its reward (as far as the sniff has them)")]
    public uint? Quest { get; init; }
    [Description("Window start packet instead of / in addition to the quest (e.g. a quest started by an item)")]
    public int? FromPacket { get; init; }
    [Description("Window end packet")]
    public int? ToPacket { get; init; }
}

public sealed class SummaryLine
{
    public required string Text { get; init; }
    public int? ChatType { get; init; }
    public int? Emote { get; init; }
    public required int Count { get; init; }
    [Description("creature_text of the entry has this text; on CMaNGOS: a script says it")]
    public bool InDatabase { get; init; }
    [Description("CMaNGOS: the id in broadcast_text, omitted = the text is not there")]
    public uint? BroadcastTextId { get; init; }
    [Description("CMaNGOS: the scripts which say it")]
    public List<string>? SaidBy { get; init; }
}

public sealed class SummaryCount
{
    public required string What { get; init; }
    public required int Count { get; init; }
}

public sealed class SummaryStep
{
    public required int Packet { get; init; }
    [Description("ms from the start of the window")]
    public required long AtMs { get; init; }
    public required string What { get; init; }
}

public sealed class SummaryObject
{
    public required UniversalHighGuid ObjectType { get; init; }
    public required uint Entry { get; init; }
    public string? Name { get; init; }
    public required int Guids { get; init; }
    [Description("Spawned (summoned / respawned) in sight during the window")]
    public int Spawned { get; init; }
    public int Despawned { get; init; }
    public int Deaths { get; init; }
    public List<SummaryLine>? Lines { get; init; }
    public List<SummaryCount>? SpellsCast { get; init; }
    public List<SummaryCount>? Other { get; init; }
    [Description("What the database has: AIName / ScriptName / creature_text rows, on CMaNGOS the dbscripts instead of the texts")]
    public string? Database { get; init; }
    [Description("Things the database seems to lack")]
    public List<string>? Missing { get; init; }
}

public sealed class SniffQuestSummaryOutput
{
    public uint? Quest { get; init; }
    public required int FromPacket { get; init; }
    public required int ToPacket { get; init; }
    public long DurationMs { get; init; }
    public string? AcceptedFrom { get; init; }
    public int? CompletedPacket { get; init; }
    public int? RewardedPacket { get; init; }
    [Description("Player actions in the window: items used, gameobjects used, spell clicks, areatriggers, gossip options, spells the player cast")]
    public required List<SummaryCount> Player { get; init; }
    [Description("Own spells the player casts also outside of this quest: fights, mounts, auras. Hardly ever a part of the quest")]
    public string? PlayerRoutine { get; init; }
    [Description("How the quest went on, in order: objective credits, scenes and their triggers, movies, phases of the player which came (+) and went (-), other quests taken or rewarded")]
    public required List<SummaryStep> Steps { get; init; }
    [Description("Scenes of the window which scene_template doesn't have")]
    public List<string>? MissingScenes { get; init; }
    [Description("Creatures/gameobjects that did something in the window (talked, cast, spawned, died, gossip...) - most active first")]
    public required List<SummaryObject> Objects { get; init; }
}

/// <summary>
/// What happened during one quest of a sniff, with what the database lacks for it - the first call when scripting a
/// quest from a sniff (then sniff_events / sniff_paths for the details).
/// </summary>
[AutoRegister]
[SingleInstance]
public class SniffQuestSummaryTool : McpTool<SniffQuestSummaryInput, SniffQuestSummaryOutput>
{
    private readonly IDocumentManager documentManager;
    private readonly SniffEventIndexService index;
    private readonly ICachedDatabaseProvider databaseProvider;
    private readonly ISpellService spellService;
    private readonly ISniffScriptUsageProvider? scriptUsage;

    public SniffQuestSummaryTool(IDocumentManager documentManager, SniffEventIndexService index,
        ICachedDatabaseProvider databaseProvider, ISpellService spellService, IEnumerable<ISniffScriptUsageProvider> scriptUsage)
    {
        this.documentManager = documentManager;
        this.index = index;
        this.databaseProvider = databaseProvider;
        this.spellService = spellService;
        this.scriptUsage = scriptUsage.FirstOrDefault();
    }

    public override string Name => "sniff_quest_summary";
    public override string Description => "Summarizes one quest of an open sniff (from its accept to its reward, or a packet range): " +
        "what the player did (items, gameobjects, spell clicks, areatriggers, gossip options, own casts), its steps in order (objective credits, scenes, " +
        "phase changes, other quests), and every creature/gameobject that talked, cast spells, spawned, " +
        "died or showed gossip - with what the database has for it (AI, ScriptName, creature_text) and what it seems to lack (lines not in creature_text or, " +
        "on CMaNGOS, not said by any script, an NPC that talks or casts without any AI). The first call when scripting a quest from a sniff.";

    private static readonly HashSet<SniffEventType> ActiveTypes = new()
    {
        SniffEventType.Chat, SniffEventType.Emote, SniffEventType.SpellCast, SniffEventType.SpellCastStart, SniffEventType.Spawn, SniffEventType.Despawn,
        SniffEventType.Death, SniffEventType.GossipHello, SniffEventType.GossipMenu,
        SniffEventType.QuestAccept, SniffEventType.VehicleEnter, SniffEventType.VehicleExit, SniffEventType.AuraApplied, SniffEventType.NpcFlagsChanged,
        SniffEventType.FactionChanged, SniffEventType.DisplayChanged, SniffEventType.Jump
    };

    protected override async Task<SniffQuestSummaryOutput> Execute(SniffQuestSummaryInput input, CancellationToken token)
    {
        var (_, collector) = await SniffQueryHelpers.Load(documentManager, index, input.DocumentIndex, token);
        var events = collector.Events;

        int from = input.FromPacket ?? 0, to = input.ToPacket ?? int.MaxValue;
        string? acceptedFrom = null;
        int? completed = null, rewarded = null;
        if (input.Quest is { } quest)
        {
            var accept = events.FirstOrDefault(e => e.Type == SniffEventType.QuestAccept && e.Quest == quest && e.Packet >= from);
            if (accept == null && input.FromPacket == null)
                throw new McpToolException($"Quest {quest} is not accepted in this sniff - give fromPacket/toPacket (e.g. from the 'Quest packet ranges' dumper)");
            if (accept != null)
            {
                from = input.FromPacket ?? accept.Packet;
                if (accept.Entry is { } giver)
                    acceptedFrom = $"{accept.ObjectType} {giver} {NameOf(collector, accept.ObjectType, giver)}".Trim();
            }
            completed = events.FirstOrDefault(e => e.Type == SniffEventType.QuestObjectivesComplete && e.Quest == quest && e.Packet >= from)?.Packet;
            rewarded = events.FirstOrDefault(e => e.Type == SniffEventType.QuestReward && e.Quest == quest && e.Packet >= from)?.Packet;
            to = input.ToPacket ?? rewarded ?? events.LastOrDefault()?.Packet ?? from;
        }
        else if (input.FromPacket == null || input.ToPacket == null)
            throw new McpToolException("Give a quest or fromPacket + toPacket");

        var window = events.Where(e => e.Packet >= from && e.Packet <= to).ToList();
        var playerGuid = collector.PlayerGuid is { } pg ? Utils.GuidExtensions.ToHexString(ref pg) : null;

        string SpellName(uint? spell) => spell is { } id && spellService.Exists(id) ? $"{id} {spellService.GetName(id)}" : spell?.ToString() ?? "?";

        // the player
        var player = new List<string>();
        var routine = RoutineCasts(events, playerGuid, from, to);
        var routineCasts = new List<string>();
        foreach (var e in window)
        {
            switch (e.Type)
            {
                case SniffEventType.PlayerUseItem: player.Add($"use item -> spell {SpellName(e.Spell)}"); break;
                case SniffEventType.PlayerUseGameobject: player.Add($"use gameobject {e.Entry} {NameOf(collector, UniversalHighGuid.GameObject, e.Entry ?? 0)}".TrimEnd()); break;
                case SniffEventType.PlayerSpellClick: player.Add($"spell click on {e.Entry} {NameOf(collector, UniversalHighGuid.Creature, e.Entry ?? 0)}".TrimEnd()); break;
                case SniffEventType.PlayerEnterAreatrigger: player.Add($"enter areatrigger {e.Id}"); break;
                case SniffEventType.PlayerLeaveAreatrigger: break;
                case SniffEventType.GossipSelect: player.Add($"gossip option \"{e.Text}\" (menu {e.Id}) on {e.Entry} {NameOf(collector, e.ObjectType, e.Entry ?? 0)}".TrimEnd()); break;
                case SniffEventType.SpellCast when e.Guid != null && e.Guid == playerGuid: (routine.Contains(e.Spell ?? 0) ? routineCasts : player).Add($"cast {SpellName(e.Spell)}"); break;
            }
        }

        await databaseProvider.WaitForCache();
        var usages = scriptUsage == null ? null : await scriptUsage.FindTexts(window.Where(e => e.Type == SniffEventType.Chat && e.Text != null).Select(e => e.Text!).Distinct().ToList());

        var otherScripts = scriptUsage == null ? null
            : await scriptUsage.FindScripts(window.Where(e => e.ObjectType == UniversalHighGuid.Creature && e.Entry is > 0).Select(e => e.Entry!.Value).Distinct().ToList());

        var (steps, missingScenes) = await FindSteps(window, input.Quest);

        // creatures / gameobjects that did something
        var objects = new List<SummaryObject>();
        foreach (var group in window.Where(e => e.Entry is not null && e.Guid != playerGuid && e.ObjectType is UniversalHighGuid.Creature
            or UniversalHighGuid.GameObject && ActiveTypes.Contains(e.Type))
                     .GroupBy(e => (e.ObjectType!.Value, e.Entry!.Value)))
        {
            var (objectType, entry) = group.Key;
            var list = group.ToList();
            var isCreature = objectType == UniversalHighGuid.Creature;
            var texts = isCreature && usages == null ? await databaseProvider.GetCreatureTextsByEntryAsync(entry) : Array.Empty<ICreatureText>();

            var lines = list.Where(e => e.Type == SniffEventType.Chat && e.Text != null)
                .GroupBy(e => e.Text!)
                .Select(g =>
                {
                    var usage = usages?.Of(g.Key);
                    return new SummaryLine
                    {
                        Text = g.Key, ChatType = g.First().ChatType, Emote = g.First().Emote, Count = g.Count(),
                        InDatabase = usages != null ? usage?.Scripts.Count > 0 : texts.Any(t => SceneText.Same(t.Text, g.Key)),
                        BroadcastTextId = usage?.BroadcastTextId, SaidBy = usage?.Scripts is { Count: > 0 } scripts ? [.. scripts.Select(s => s.ToString())] : null
                    };
                }).ToList();
            var spells = list.Where(e => e.Type == SniffEventType.SpellCast)
                .GroupBy(e => e.Spell)
                .Select(g => new SummaryCount { What = SpellName(g.Key) + (g.Any(e => e.Target == playerGuid || (e.Targets?.Contains(playerGuid!) ?? false))
                    ? " (on the player)" : ""), Count = g.Count() })
                .ToList();
            var other = list.Where(e => e.Type is SniffEventType.GossipMenu or SniffEventType.Emote or SniffEventType.VehicleEnter or SniffEventType.VehicleExit
                or SniffEventType.NpcFlagsChanged or SniffEventType.FactionChanged or SniffEventType.DisplayChanged or SniffEventType.Jump
                or SniffEventType.QuestAccept)
                .GroupBy(e => e.Type.ToName() + (e.Type == SniffEventType.GossipMenu ? $" {e.Id}/text {e.TextId}" : e.Type == SniffEventType.Emote
                    ? $" {e.Emote}" : e.Type == SniffEventType.QuestAccept ? $" {e.Quest}" : ""))
                .Select(g => new SummaryCount { What = g.Key, Count = g.Count() }).ToList();

            string? database = null;
            var missing = new List<string>();
            if (isCreature)
            {
                var template = databaseProvider.GetCachedCreatureTemplate(entry);
                database = template == null
                    ? "no creature_template"
                    : $"AIName '{template.AIName}', ScriptName '{template.ScriptName}'" + (usages == null ? $", {texts.Count} creature_text rows" : "") +
                      (otherScripts?.Of(entry) is { Count: > 0 } scripts ? ", " + string.Join(", ", scripts) : "");
                var unknownLines = lines.Where(l => !l.InDatabase && l.Text != "%s attempts to run away in fear!").ToList();
                if (usages == null)
                {
                    if (unknownLines.Count > 0)
                        missing.Add($"{unknownLines.Count} line(s) not in creature_text (packet_dump_apply 'Creature text (diff)')");
                }
                else
                {
                    if (unknownLines.Count(l => l.BroadcastTextId == null) is > 0 and var noText)
                        missing.Add($"{noText} line(s) not in broadcast_text");
                    // the texts of a C++ script can't be seen here
                    if (string.IsNullOrEmpty(template?.ScriptName) && unknownLines.Count(l => l.BroadcastTextId != null) is > 0 and var unused)
                        missing.Add($"{unused} line(s) which no EventAI script and no dbscript says (sniff_scene_draft, eventai_update, dbscript_update)");
                }
                if (template != null && string.IsNullOrEmpty(template.AIName) && string.IsNullOrEmpty(template.ScriptName) &&
                    otherScripts?.Of(entry) is not { Count: > 0 } && (lines.Count > 0 || spells.Count > 0))
                    missing.Add("talks/casts but has no AIName/ScriptName (a spawn ScriptName may still drive it - spawn_search)");
            }

            objects.Add(new SummaryObject
            {
                ObjectType = objectType,
                Entry = entry,
                Name = NameOf(collector, objectType, entry),
                Guids = list.Select(e => e.Guid).Distinct().Count(),
                Spawned = list.Count(e => e.Type == SniffEventType.Spawn),
                Despawned = list.Count(e => e.Type == SniffEventType.Despawn),
                Deaths = list.Count(e => e.Type == SniffEventType.Death),
                Lines = lines.Count > 0 ? lines : null,
                SpellsCast = spells.Count > 0 ? spells : null,
                Other = other.Count > 0 ? other : null,
                Database = database,
                Missing = missing.Count > 0 ? missing : null
            });
        }

        return new SniffQuestSummaryOutput
        {
            Quest = input.Quest,
            FromPacket = from,
            ToPacket = to,
            DurationMs = window.Count > 0 ? window[^1].TimeMs - window[0].TimeMs : 0,
            AcceptedFrom = acceptedFrom,
            CompletedPacket = completed,
            RewardedPacket = rewarded,
            Player = player.GroupBy(p => p).Select(g => new SummaryCount { What = g.Key, Count = g.Count() }).ToList(),
            PlayerRoutine = routineCasts.Count == 0 ? null : string.Join(", ", routineCasts.GroupBy(p => p).Select(g => $"{g.Key["cast ".Length..]} x{g.Count()}")),
            Steps = steps,
            MissingScenes = missingScenes.Count > 0 ? missingScenes : null,
            Objects = objects
                .OrderByDescending(o => (o.Missing?.Count ?? 0) * 1000 + (o.Lines?.Sum(l => l.Count) ?? 0) + (o.SpellsCast?.Sum(s => s.Count) ?? 0) + o.Spawned + o.Deaths)
                .ToList()
        };
    }

    /// <summary>What the player casts all the time (fights, mounts, own auras) says nothing about the quest: the spells
    /// which are cast also outside of the range, and not through an item.</summary>
    public static HashSet<uint> RoutineCasts(IEnumerable<SniffEvent> events, string? player, int from, int to)
    {
        const int casts = 3;
        var outside = new Dictionary<uint, int>();
        var ofItems = new HashSet<uint>();
        foreach (var e in events)
        {
            if (e.Spell is not { } spell)
                continue;
            if (e.Type == SniffEventType.PlayerUseItem)
                ofItems.Add(spell);
            else if (e.Type == SniffEventType.SpellCast && e.Guid != null && e.Guid == player && (e.Packet < from || e.Packet > to))
                outside[spell] = outside.GetValueOrDefault(spell) + 1;
        }
        return outside.Where(o => o.Value >= casts && !ofItems.Contains(o.Key)).Select(o => o.Key).ToHashSet();
    }

    private async Task<(List<SummaryStep> steps, List<string> missingScenes)> FindSteps(List<SniffEvent> window, uint? windowQuest)
    {
        var steps = new List<SummaryStep>();
        var missingScenes = new List<string>();
        var objectives = new Dictionary<uint, IReadOnlyList<IQuestObjective>>();
        // null = the core has no scenes
        var scenes = window.Any(e => e.Type == SniffEventType.ScenePlay) ? (await databaseProvider.GetSceneTemplatesAsync())?.ToDictionary(s => s.SceneId) : null;

        string QuestName(uint? quest) => $"{quest} {(quest is { } id ? databaseProvider.GetCachedQuestTemplate(id)?.Name : null)}".TrimEnd();

        async Task<string> Credit(SniffEvent e)
        {
            var quest = e.Quest!.Value;
            if (!objectives.TryGetValue(quest, out var list))
                objectives[quest] = list = await databaseProvider.GetQuestObjectives(quest);
            var objective = list.FirstOrDefault(o => o.ObjectId == e.Id);
            var name = objective == null ? null : string.IsNullOrEmpty(objective.Description) ? $" (objective {objective.ObjectiveId})"
                : $" (objective {objective.ObjectiveId}: {objective.Description})";
            return $"credit {e.Id}{name} {e.Count}/{e.Required}{(quest != windowQuest ? $" of quest {QuestName(quest)}" : "")}";
        }

        string Scene(SniffEvent e)
        {
            if (e.Id is not > 0)
                return $"scene ({e.Text})";
            if (scenes == null)
                return $"scene {e.Id} ({e.Text})";
            if (scenes.TryGetValue(e.Id.Value, out var template))
                return $"scene {e.Id} ({e.Text}; ScriptName '{template.ScriptName}')";
            var scene = $"scene {e.Id} ({e.Text})";
            if (!missingScenes.Contains(scene))
                missingScenes.Add(scene);
            return scene;
        }

        foreach (var e in window)
        {
            string? what = e.Type switch
            {
                SniffEventType.QuestKillCredit when e.Quest != null => await Credit(e),
                SniffEventType.QuestObjectivesComplete => $"quest {QuestName(e.Quest)} complete",
                SniffEventType.QuestReward => $"quest {QuestName(e.Quest)} rewarded",
                SniffEventType.QuestAccept => $"quest {QuestName(e.Quest)} taken",
                SniffEventType.QuestFailed => $"quest {QuestName(e.Quest)} failed",
                SniffEventType.ScenePlay => "plays " + Scene(e),
                SniffEventType.SceneTrigger => $"scene {e.Id} triggers {e.Text}",
                SniffEventType.SceneComplete => $"scene {e.Id} ends",
                SniffEventType.SceneSkipped => $"scene {e.Id} is skipped",
                SniffEventType.SceneCancel => $"scene {e.Id} is cancelled by the server",
                SniffEventType.Movie or SniffEventType.Cinematic => $"{e.Type} {e.Id}",
                SniffEventType.PhaseShift when e.PhasesAdded != null || e.PhasesRemoved != null => "phases " +
                    string.Join(" ", (e.PhasesAdded ?? new()).Select(p => $"+{p}").Concat((e.PhasesRemoved ?? new()).Select(p => $"-{p}"))),
                _ => null
            };
            if (what != null)
                steps.Add(new SummaryStep { Packet = e.Packet, AtMs = e.TimeMs - window[0].TimeMs, What = what });
        }
        return (steps, missingScenes);
    }

    private string? NameOf(SniffEventCollector collector, UniversalHighGuid? objectType, uint entry) =>
        SniffQueryHelpers.Name(databaseProvider, collector, objectType, entry);
}
