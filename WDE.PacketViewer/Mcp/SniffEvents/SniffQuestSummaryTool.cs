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
using WDE.PacketViewer.Extraction;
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

    /// <summary>Each once, in the order of the first ones.</summary>
    internal static List<SummaryCount> Of(IEnumerable<string> all) => [.. all.GroupBy(what => what).Select(same => new SummaryCount { What = same.Key, Count = same.Count() })];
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
    [Description("The same quest for other classes or races, from the same giver: a script for this one has to work with all of them")]
    public IReadOnlyList<uint>? CopiesForOthers { get; init; }
    [Description("Who takes the quest back by the word of the server, also when the player didn't hand it in")]
    public List<string>? TakenBackBy { get; init; }
    public int? CompletedPacket { get; init; }
    public int? RewardedPacket { get; init; }
    public string? Note { get; init; }
    [Description("Player actions in the window: items used, gameobjects used, spell clicks, areatriggers, gossip options, spells the player cast")]
    public required List<SummaryCount> Player { get; init; }
    [Description("Own spells the player casts also outside of this quest: fights, mounts, auras. Hardly ever a part of the quest")]
    public string? PlayerRoutine { get; init; }
    [Description("How the quest went on, in order: objective credits, scenes and their triggers, movies, phases of the player which came (+) and went (-), other quests taken or rewarded")]
    public required List<SummaryStep> Steps { get; init; }
    [Description("Scenes of the window which scene_template doesn't have")]
    public List<string>? MissingScenes { get; init; }
    [Description("What the quest wants by the database, with the credits of the window")]
    public List<string>? Objectives { get; init; }
    [Description("Creatures/gameobjects that did something in the window (talked, cast, spawned, died, gossip...): first the ones of the quest, then the most active ones")]
    public required List<SummaryObject> Objects { get; init; }
    [Description("Who did the same also outside of the window, and is none of the quest: the people who live there. sniff_events shows what they do")]
    public string? Bystanders { get; init; }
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

    protected override async Task<SniffQuestSummaryOutput> Execute(SniffQuestSummaryInput input, CancellationToken token)
    {
        var collector = await SniffQueryHelpers.Load(documentManager, index, input.DocumentIndex, token);
        var range = QuestRange.Find(input, collector.Events);
        var window = collector.Events.Where(e => e.Packet >= range.From && e.Packet <= range.To).ToList();
        var playerGuid = collector.PlayerGuid is { } guid ? Utils.GuidExtensions.ToHexString(ref guid) : null;
        var (player, routine) = PlayerActions(collector, window, playerGuid, range);

        await databaseProvider.WaitForCache();
        var (steps, missingScenes) = await FindSteps(window, input.Quest);
        var objects = await SummaryObjects.Load(window, databaseProvider, scriptUsage, spellService);

        var objectives = input.Quest is { } wanted ? await databaseProvider.GetQuestObjectives(wanted) : [];
        var ofQuest = input.Quest is { } id ? QuestCompany.Find(collector, window, id, objectives, databaseProvider.GetCachedCreatureTemplate) : null;
        var summary = await objects.Summarize(collector, playerGuid, ofQuest);

        return new SniffQuestSummaryOutput
        {
            Quest = input.Quest,
            FromPacket = range.From,
            ToPacket = range.To,
            DurationMs = window.Count > 0 ? window[^1].TimeMs - window[0].TimeMs : 0,
            AcceptedFrom = range.Accept is { Entry: { } giver } accept ? $"{accept.ObjectType} {giver} {NameOf(collector, accept.ObjectType, giver)}".Trim() : null,
            CopiesForOthers = input.Quest is { } copied && await databaseProvider.CopiesOf(copied) is { Count: > 0 } copies ? copies : null,
            TakenBackBy = TakenBackBy(collector, input.Quest),
            CompletedPacket = range.Completed,
            RewardedPacket = range.Rewarded,
            Note = input.Quest != null ? range.Note : null,
            Player = SummaryCount.Of(player),
            PlayerRoutine = routine.Count == 0 ? null : string.Join(", ", SummaryCount.Of(routine).Select(r => $"{r.What} x{r.Count}")),
            Steps = steps,
            MissingScenes = missingScenes.Count > 0 ? missingScenes : null,
            Objectives = objectives.Count == 0 ? null : [.. objectives.Select(o => Describe(collector, window, input.Quest!.Value, o))],
            Objects = summary.Objects,
            Bystanders = summary.Bystanders.Count == 0 ? null : string.Join(", ", summary.Bystanders)
        };
    }

    private string Describe(SniffEventCollector collector, IReadOnlyList<SniffEvent> window, uint quest, IQuestObjective objective)
    {
        UniversalHighGuid? type = objective.Type switch
        {
            QuestObjectiveType.Monster or QuestObjectiveType.TalkTo => UniversalHighGuid.Creature,
            QuestObjectiveType.GameObject => UniversalHighGuid.GameObject,
            _ => null
        };
        var name = objective.Description ?? (type == null ? null : NameOf(collector, type, (uint)objective.ObjectId));
        var credits = window.Count(e => e.Type == SniffEventType.QuestKillCredit && e.Quest == quest && e.Id == objective.ObjectId);
        var received = objective.Type != QuestObjectiveType.Item ? 0 : window.Where(e => e.Type == SniffEventType.ItemReceived && e.Id == objective.ObjectId).Sum(e => e.Count ?? 1);
        var others = type != UniversalHighGuid.Creature ? [] : QuestCompany.CountingFor((uint)objective.ObjectId, collector.Events, databaseProvider.GetCachedCreatureTemplate);
        return $"{objective.Type} {objective.ObjectId}{(name == null ? "" : $" {name}")} x{objective.Amount}: {(objective.Type == QuestObjectiveType.Item ? $"got {received} in the window" : credits == 0 ? "no credit in the window" : $"credit {credits.Times()} in the window")}" +
               (others.Count == 0 ? "" : $", {string.Join(", ", others.Select(o => $"{NameOf(collector, UniversalHighGuid.Creature, o)} ({o})"))} count for it, too");
    }

    private List<string>? TakenBackBy(SniffEventCollector collector, uint? quest)
    {
        List<string> enders = [.. collector.QuestEnders.Where(e => e.Quest == quest)
            .Select(e => (Type: e.IsGameObject ? UniversalHighGuid.GameObject : UniversalHighGuid.Creature, e.Entry)).Distinct()
            .Select(e => $"{e.Type} {e.Entry} {NameOf(collector, e.Type, e.Entry)}".TrimEnd())];
        return enders.Count > 0 ? enders : null;
    }

    /// <returns>what the player did, and apart from it the spells which it casts all the time</returns>
    private (List<string> Actions, List<string> Routine) PlayerActions(SniffEventCollector collector, IReadOnlyList<SniffEvent> window, string? playerGuid, QuestRange range)
    {
        var routine = RoutineCasts(collector.Events, playerGuid, range.From, range.To);
        List<string> actions = [], routineCasts = [];
        foreach (var e in window)
            if (e.Type == SniffEventType.SpellCast && e.Guid != null && e.Guid == playerGuid)
            {
                if (routine.Contains(e.Spell ?? 0))
                    routineCasts.Add(spellService.NumberAndName(e.Spell));
                else
                    actions.Add($"cast {spellService.NumberAndName(e.Spell)}");
            }
            else if (e.Type switch
                     {
                         SniffEventType.PlayerUseItem => $"use item -> spell {spellService.NumberAndName(e.Spell)}",
                         SniffEventType.PlayerUseGameobject => $"use gameobject {e.Entry} {NameOf(collector, UniversalHighGuid.GameObject, e.Entry ?? 0)}".TrimEnd(),
                         SniffEventType.PlayerSpellClick => $"spell click on {e.Entry} {NameOf(collector, UniversalHighGuid.Creature, e.Entry ?? 0)}".TrimEnd(),
                         SniffEventType.PlayerEnterAreatrigger => $"enter areatrigger {e.Id}",
                         SniffEventType.GossipSelect => $"gossip option \"{e.Text}\" (menu {e.Id}) on {e.Entry} {NameOf(collector, e.ObjectType, e.Entry ?? 0)}".TrimEnd(),
                         _ => null
                     } is { } action)
                actions.Add(action);
        return (actions, routineCasts);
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

        var repeated = RepeatedCredits.Of(window, windowQuest);
        foreach (var e in window)
        {
            if (repeated.IsHidden(e))
                continue;
            string? what = e.Type switch
            {
                SniffEventType.QuestKillCredit when e.Quest != null => await Credit(e) + repeated.RestOf(e),
                SniffEventType.QuestPlaceExplored => $"the player comes to the place which quest {QuestName(e.Quest)} wants",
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
