using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services;
using WDE.Common.Services.IdGenerator;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

// ---- sniff_extract_candidates ------------------------------------------------------------------------

public class SniffExtractCandidatesInput
{
    [Description("The 'index' of the open sniffs in packet_documents, a list. Give all sniffs of the same content together: a path seen only in parts is joined")]
    public required List<int> DocumentIndexes { get; init; }
    [Description("Only these kinds: addon, ambient, areaphase, combat, coverage, gossip, loot, patrol, phase, questgiver, questtext, scene, spawn, vendor, visibility, wander. Omitted = all")]
    public List<string>? Kinds { get; init; }
    [Description("Only this creature/gameobject entry")]
    public uint? Entry { get; init; }
    [Description("Low, Medium or High (default Low = everything)")]
    public ExtractionConfidence MinConfidence { get; init; }
    [Description("Also report what the database has already (existing paths, scripts, spell_area, conditions of phases), to compare or replace")]
    public bool IncludeExisting { get; init; }
    [Description("Add the SQL and the numbers (path points, cast timings) to every candidate - long, use it with 'entry' or a small limit")]
    public bool Details { get; init; }
    public int Offset { get; init; }
    [Description("Max candidates to return (default 50)")]
    public int Limit { get; init; } = 50;
}

public sealed class SniffCandidateDto
{
    [Description("For sniff_apply_candidates")]
    public required string Id { get; init; }
    public required string Kind { get; init; }
    public required string Title { get; init; }
    public required string Confidence { get; init; }
    public uint? Entry { get; init; }
    public uint? DatabaseGuid { get; init; }
    public List<string>? SniffGuids { get; init; }
    public List<int>? Packets { get; init; }
    [Description("Only when several documents are compared: where to look, since the numbers in 'packets' are of any of them. Omitted = it can't be told")]
    public SniffPacketPlace? PacketIn { get; init; }
    public List<string>? Notes { get; init; }
    [Description("False = only a finding or a draft, sniff_apply_candidates can't apply it")]
    public bool CanApply { get; init; }
    public object? Details { get; init; }
    public string? Sql { get; init; }
    [Description("Inputs for the named script tools. Drafts: review, merge with the existing scripts, then call the tools yourself")]
    public IReadOnlyList<SniffScriptDraft>? Drafts { get; init; }
}

public sealed class SniffPacketPlace
{
    public required int DocumentIndex { get; init; }
    public required int Packet { get; init; }
}

public sealed record CandidateCount(string Kind, ExtractionConfidence Confidence, int Count);

public sealed class SniffExtractCandidatesOutput
{
    public required int Total { get; init; }
    [Description("Number of candidates per kind and confidence")]
    public required IReadOnlyList<CandidateCount> Counts { get; init; }
    public required List<SniffCandidateDto> Candidates { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SniffExtractCandidatesTool : McpTool<SniffExtractCandidatesInput, SniffExtractCandidatesOutput>
{
    private readonly IDocumentManager documentManager;
    private readonly SniffEventIndexService index;
    private readonly Lazy<SniffExtractionService> service;

    public SniffExtractCandidatesTool(IDocumentManager documentManager, SniffEventIndexService index, Lazy<SniffExtractionService> service)
    {
        this.documentManager = documentManager;
        this.index = index;
        this.service = service;
    }

    public override string Name => "sniff_extract_candidates";
    public override string Description => "Compares whole sniffs with the world database and proposes changes: quest givers, texts and emotes of quest windows, gossip menus, what vendors sell, patrol paths, random movement, creature addons, missing spawns, phase auras (spell_area), phases with the quest steps which switch them (phase_area and conditions, Cataclysm and newer), drafts of combat scripts and of what creatures repeat outside of combat, and creatures which act but have no script. Every candidate has a stable id, a confidence, the source packets and notes on what to check. Review them and apply the good ones with sniff_apply_candidates; scripts come as drafts for the script tool of the core.";

    protected override async Task<SniffExtractCandidatesOutput> Execute(SniffExtractCandidatesInput input, CancellationToken token)
    {
        var all = (await SniffCandidateHelpers.Extract(documentManager, index, service.Value, input.DocumentIndexes, input.Kinds, input.Entry, input.IncludeExisting, token))
            .Where(c => c.Confidence >= input.MinConfidence)
            .OrderBy(c => c.Kind, StringComparer.Ordinal).ThenByDescending(c => c.Confidence).ThenBy(c => c.Entry).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();
        var documents = input.DocumentIndexes.Distinct().ToList();
        var sniffs = new List<IReadOnlyList<SniffEvent>>();
        if (documents.Count > 1)
            foreach (var document in documents)
                sniffs.Add((await SniffQueryHelpers.Load(documentManager, index, document, token)).Item2.Events);
        var page = new List<SniffCandidateDto>();
        foreach (var candidate in all.Skip(input.Offset).Take(input.Limit))
        {
            var sql = input.Details && candidate.CreateQuery != null ? (await candidate.CreateQuery(false))?.QueryString : null;
            SniffPacketPlace? place = null;
            if (documents.Count > 1 && candidate.Packets.Count > 0 && SniffCandidatePackets.Find(sniffs, candidate) is ({ } sniff, var packet))
                place = new SniffPacketPlace { DocumentIndex = documents[sniff], Packet = packet };
            page.Add(new SniffCandidateDto
            {
                Id = candidate.Id, Kind = candidate.Kind, Title = candidate.Title, Confidence = candidate.Confidence.ToString(), Entry = candidate.Entry,
                DatabaseGuid = candidate.DatabaseGuid, SniffGuids = candidate.SniffGuids.Count > 0 ? candidate.SniffGuids.Take(input.Details ? 20 : 3).ToList() : null,
                Packets = candidate.Packets.Count > 0 ? candidate.Packets : null, PacketIn = place, Notes = candidate.Notes.Count > 0 ? candidate.Notes : null,
                CanApply = candidate.CreateQuery != null, Details = input.Details ? candidate.Details : null, Sql = sql,
                Drafts = input.Details && candidate.Drafts.Count > 0 ? candidate.Drafts : null
            });
        }
        return new SniffExtractCandidatesOutput
        {
            Total = all.Count,
            Counts = all.CountBy(c => (c.Kind, c.Confidence)).Select(c => new CandidateCount(c.Key.Kind, c.Key.Confidence, c.Value)).ToList(),
            Candidates = page
        };
    }
}

// ---- sniff_apply_candidates --------------------------------------------------------------------------

public class SniffApplyCandidatesInput
{
    [Description("The same documents as in sniff_extract_candidates")]
    public required List<int> DocumentIndexes { get; init; }
    [Description("Ids of the candidates to apply")]
    public required List<string> Ids { get; init; }
    [Description("True = execute (recorded in the active editor session as the editors' items); false (default) = only return the SQL for review")]
    public bool Execute { get; init; }
}

public sealed class SniffAppliedCandidate
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Sql { get; init; }
    public List<string>? SessionWarnings { get; init; }
}

public sealed record SkippedCandidate(string Id, string Why);

public sealed class SniffApplyCandidatesOutput
{
    public required bool Executed { get; init; }
    public required List<SniffAppliedCandidate> Applied { get; init; }
    [Description("The ones which were not applied. Omitted = none")]
    public IReadOnlyList<SkippedCandidate>? Skipped { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SniffApplyCandidatesTool : McpTool<SniffApplyCandidatesInput, SniffApplyCandidatesOutput>
{
    private readonly IDocumentManager documentManager;
    private readonly SniffEventIndexService index;
    private readonly Lazy<SniffExtractionService> service;
    private readonly Lazy<IMySqlExecutor> executor;
    private readonly Lazy<IMcpWriteRecorder> writeRecorder;

    public SniffApplyCandidatesTool(IDocumentManager documentManager, SniffEventIndexService index, Lazy<SniffExtractionService> service,
        Lazy<IMySqlExecutor> executor, Lazy<IMcpWriteRecorder> writeRecorder)
    {
        this.documentManager = documentManager;
        this.index = index;
        this.service = service;
        this.executor = executor;
        this.writeRecorder = writeRecorder;
    }

    public override string Name => "sniff_apply_candidates";
    public override string Description => "Applies chosen candidates of sniff_extract_candidates to the world database, in the order of the ids, recorded in the active editor session. Everything is computed again, so a candidate which is already in the database is reported as skipped (use sniff_extract_candidates with includeExisting to look at it).";
    public override bool Mutating => true;

    protected override async Task<SniffApplyCandidatesOutput> Execute(SniffApplyCandidatesInput input, CancellationToken token)
    {
        if (input.Ids.Count == 0)
            throw new McpToolException("Give the ids of the candidates to apply");
        var ids = input.Ids.Distinct().ToList();
        var kinds = ids.Select(i => i.Split(':')[0]).Distinct().ToList();
        // one spawn per id is written: the candidates are found in the whole sniff, so the ids are the same as in the review
        var candidates = (await SniffCandidateHelpers.Extract(documentManager, index, service.Value, input.DocumentIndexes, kinds, null, false, token))
            .ToDictionary(c => c.Id);

        var applied = new List<SniffAppliedCandidate>();
        var skipped = new List<SkippedCandidate>();
        foreach (var id in ids)
        {
            token.ThrowIfCancellationRequested();
            if (!candidates.TryGetValue(id, out var candidate))
            {
                skipped.Add(new SkippedCandidate(id, "not found: a wrong id, or the database has it already"));
                continue;
            }
            if (candidate.CreateQuery == null)
            {
                skipped.Add(new SkippedCandidate(id, candidate.Drafts.Count > 0 ? $"a draft: use {candidate.Drafts[0].Tool}" : "only a finding, there is nothing to write"));
                continue;
            }
            IReadOnlyList<string>? warnings = null;
            string sql;
            try
            {
                var query = await candidate.CreateQuery(input.Execute);
                if (query == null || string.IsNullOrWhiteSpace(query.QueryString))
                {
                    skipped.Add(new SkippedCandidate(id, "not supported on this core"));
                    continue;
                }
                sql = query.QueryString;
                if (input.Execute)
                    warnings = await writeRecorder.Value.ExecuteAndRecord(candidate.Title, query, () => executor.Value.ExecuteSql(query));
            }
            catch (Exception e) when (e is IMySqlExecutor.DatabaseExecutorException or IdSourceNotConfiguredException or NoMoreIdsException)
            {
                throw new McpToolException($"'{id}' failed: {e.InnerException?.Message ?? e.Message}" +
                                           (applied.Count > 0 && input.Execute ? $" (applied before it: {string.Join(", ", applied.Select(a => a.Id))})" : ""));
            }
            applied.Add(new SniffAppliedCandidate { Id = id, Title = candidate.Title, Sql = sql, SessionWarnings = warnings is { Count: > 0 } ? warnings.ToList() : null });
        }
        return new SniffApplyCandidatesOutput { Executed = input.Execute, Applied = applied, Skipped = skipped.Count > 0 ? skipped : null };
    }
}

internal static class SniffCandidateHelpers
{
    public static async Task<List<SniffCandidate>> Extract(IDocumentManager documentManager, SniffEventIndexService index, SniffExtractionService service,
        List<int> documentIndexes, List<string>? kinds, uint? entry, bool includeExisting, CancellationToken token)
    {
        if (documentIndexes.Count == 0)
            throw new McpToolException("Give at least one packet document index");
        if (kinds is { Count: 0 })
            kinds = null;
        if (kinds?.FirstOrDefault(k => !service.Extractors.Any(e => string.Equals(e.Kind, k, StringComparison.OrdinalIgnoreCase))) is { } unknown)
            throw new McpToolException($"Unknown kind '{unknown}'. Kinds: " + string.Join("; ", service.Extractors.Select(e => $"{e.Kind} - {e.Description}")));
        var sniffs = new List<SniffEventCollector>();
        foreach (var documentIndex in documentIndexes.Distinct())
            sniffs.Add((await SniffQueryHelpers.Load(documentManager, index, documentIndex, token)).Item2);
        return await Task.Run(() => service.Extract(sniffs, kinds, entry, includeExisting, token), token);
    }
}

// ---- sniff_scene_draft -------------------------------------------------------------------------------

public class SniffSceneDraftInput
{
    [Description("Index of the packet viewer document (packet_documents)")]
    public required int DocumentIndex { get; init; }
    [Description("First packet of the scene")]
    public required int FromPacket { get; init; }
    [Description("Last packet of the scene")]
    public required int ToPacket { get; init; }
    [Description("The actors: full guids of sniff_objects, their last hex digits, or the entry when only one creature of it acts in these packets. Take one guid per actor. The first one is the main actor")]
    public required List<string> Actors { get; init; }
    [Description("The 'index' of other open sniffs with the same scene: lines which the player of this sniff did not hear are taken from them")]
    public List<int>? OtherDocumentIndexes { get; init; }
    [Description("Leave out steps of these kinds")]
    public List<SceneStepKind>? Skip { get; init; }
}

/// <summary>A script which does a part of the scene already.</summary>
public sealed class ExistingSceneScript
{
    public required string Script { get; init; }
    [Description("How many of the steps of the timeline it does")]
    public required int Steps { get; init; }
    [Description("Like in sniff_verify_scene, in percent")]
    public required int? Score { get; init; }
    [Description("What happened in the sniff and the script does not do, in ms from the start of the scene")]
    public required IReadOnlyList<MissingSceneStep> Missing { get; init; }
}

public sealed class SniffSceneDraftOutput
{
    [Description("The script of the editor which is the most like this scene: when it does most of the steps change it, don't add the draft. Omitted = there is none")]
    public ExistingSceneScript? Existing { get; init; }
    [Description("What happens, with milliseconds from the start of the scene")]
    public required List<string> Timeline { get; init; }
    [Description("Inputs for the named script tools. They are drafts: set the trigger, check the targets and add safety nets")]
    public required IReadOnlyList<SniffScriptDraft> Drafts { get; init; }
    [Description("The drafts, compared with the scene like sniff_verify_scene does it: only the steps with a problem. Verify again after your changes")]
    public SceneVerification? Verification { get; init; }
    [Description("What the script editor finds wrong in the drafts. Omitted = nothing")]
    public IReadOnlyList<DraftProblem>? DraftProblems { get; init; }
    public required List<string> Notes { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SniffSceneDraftTool : McpTool<SniffSceneDraftInput, SniffSceneDraftOutput>
{
    /// <summary>One step can be the same by chance.</summary>
    private const int MinMatched = 2;
    private const int MaxMissing = 20;

    private readonly IDocumentManager documentManager;
    private readonly SniffEventIndexService index;
    private readonly Lazy<IDbcSpellService> spells;
    private readonly IReadOnlyList<ISniffScriptDraftWriter> writers;
    private readonly ISniffScriptUsageProvider? scriptUsage;
    private readonly ISniffSceneReader? sceneReader;
    private readonly ISniffScriptReader? creatureReader;
    private readonly ISniffScriptComposer? composer;
    private readonly ICachedDatabaseProvider database;
    private readonly IMcpToolCaller tools;

    public SniffSceneDraftTool(ICachedDatabaseProvider database, IDocumentManager documentManager, SniffEventIndexService index, Lazy<IDbcSpellService> spells, IEnumerable<ISniffScriptDraftWriter> writers,
        IEnumerable<ISniffScriptUsageProvider> scriptUsage, IEnumerable<ISniffSceneReader> sceneReaders, IEnumerable<ISniffScriptReader> creatureReaders, IEnumerable<ISniffScriptComposer> composers, IMcpToolCaller tools)
    {
        this.tools = tools;
        this.database = database;
        this.scriptUsage = scriptUsage.FirstOrDefault();
        sceneReader = sceneReaders.FirstOrDefault();
        creatureReader = creatureReaders.FirstOrDefault();
        composer = composers.FirstOrDefault();
        this.documentManager = documentManager;
        this.index = index;
        this.spells = spells;
        this.writers = writers.ToList();
    }

    public override string Name => "sniff_scene_draft";
    public override string Description => "Turns a scene of the sniff (a packet range and its actors) into a script draft with the original pauses: an inline action list per actor for smart_script_update, or a relay for dbscript_update on CMaNGOS. Texts, emotes, sounds, casts, moves, jumps and despawns are taken over; what happened right before the scene (a quest, a gossip, a click, the spawn...) starts it when the core has an event for that, and it needs a review like the targets.";

    protected override async Task<SniffSceneDraftOutput> Execute(SniffSceneDraftInput input, CancellationToken token)
    {
        if (writers.Count == 0)
            throw new McpToolException("No script system for this core");
        var (_, sniff) = await SniffQueryHelpers.Load(documentManager, index, input.DocumentIndex, token);
        var notes = new List<string>();
        var content = await SniffScene.Load(sniff, input.Actors, input.FromPacket, input.ToPacket, spells.Value, database, notes);
        var (actors, objects, steps) = (content.Actors, content.Objects, content.Steps);
        if (input.Skip is { Count: > 0 } skip)
            steps.RemoveAll(s => skip.Contains(s.Kind));
        if (steps.Count == 0)
            throw new McpToolException("The actors do nothing in this packet range");

        var scene = SceneBuilder.SceneOf(sniff.Events, actors[0], input.FromPacket, input.ToPacket);
        var plays = SceneBuilder.FindPlays(scene, sniff.Events, actors[0]);
        if (input.Skip?.Contains(SceneStepKind.Talk) != true)
            await AddUnheardLines(input, sniff, scene, plays, steps, SceneBuilder.StartOf(sniff.Events, actors.ToHashSet(), input.FromPacket, input.ToPacket),
                actors.Select(a => objects[a].Entry).ToHashSet(), notes, token);

        var mainEntry = objects[actors[0]].Entry;
        var sameEntry = SceneBuilder.NumberActors(steps, actors, mainEntry);
        await FindSpawns(sniff, steps, sameEntry, mainEntry, notes, token);
        var severalActors = sameEntry.Select(s => s.Entry).ToHashSet();

        var timeline = steps.Select(s => $"{s.Time,7} ms  {s.Entry}{(severalActors.Contains(s.Entry) ? $" #{s.Number}" : "")}: {s.Kind} {(s.Kind == SceneStepKind.Cast ? $"{s.Id} {spells.Value.GetName(s.Id)}" : s.Id != 0 ? s.Kind == SceneStepKind.Talk ? $"with emote {s.Id}: " : s.Id : "")}" +
                                         $"{string.Join(" | ", (s.OtherTexts ?? new()).Prepend(s.Text))}{(s.Position is { } p ? $" to {p[0]:0.##} {p[1]:0.##} {p[2]:0.##}" : "")}{(s.Orientation is { } o ? $", facing {o:0.##}" : "")}{(s.Runs ? ", runs" : "")}" +
                                         (s.TargetsPlayer ? " on the player" : s.Kind != SceneStepKind.Move && s.TargetEntry is { } t && !s.TargetsSelf ? $" on {t}" : "")).ToList();
        if (scriptUsage != null)
        {
            var acting = steps.Select(s => s.Entry).Distinct().ToList();
            var otherScripts = await scriptUsage.FindScripts(acting);
            foreach (var entry in acting)
                if (otherScripts.Of(entry) is { Count: > 0 } scripts)
                    notes.Add($"{entry} acts in {string.Join(", ", scripts)}: check that the scene is not there already (dbscript_get)");
            var texts = steps.Where(s => !string.IsNullOrEmpty(s.Text)).Select(s => s.Text!).Distinct().ToList();
            var usages = await scriptUsage.FindTexts(texts);
            var common = texts.Count > 0 && usages.Count == texts.Count ? usages.Select(u => u.Scripts).Aggregate((a, b) => a.Intersect(b).ToList()) : [];
            if (common.Count > 0)
                notes.Add($"All lines are said by {string.Join(", ", common)} already: compare it with this draft");
            else
                foreach (var script in usages.SelectMany(u => u.Scripts.Select(s => (script: s, text: u.Text))).GroupBy(u => u.script, u => u.text))
                    notes.Add($"{script.Key} says {(script.Count() == 1 ? $"'{script.First()}'" : $"{script.Count()} of the {texts.Count} lines")} already");
        }
        var actorSet = actors.ToHashSet();
        var startMs = SceneBuilder.StartOf(sniff.Events, actorSet, input.FromPacket, input.ToPacket);
        notes.AddRange(SceneNotes.OfFights(sniff.Events, actorSet, input.FromPacket, input.ToPacket, startMs));
        notes.AddRange(SceneNotes.OfSpawnsBefore(sniff.Events, actors, steps, objects, spells.Value, startMs));
        var firstLine = sniff.Events.FirstOrDefault(e => e.Packet >= input.FromPacket && e.Packet <= input.ToPacket && e.Type == SniffEventType.Chat && e.Guid != null && actorSet.Contains(e.Guid));
        // who is summoned by the scene does not start it
        var starters = actorSet.Except(steps.Select(s => s.SummonedActor).OfType<string>()).ToHashSet();
        var trigger = SceneTrigger.Find(sniff.Events, actors[0], starters, firstLine?.TimeMs ?? startMs);
        // the player does something all the time: what starts a scene is there in most of the plays
        var needsPlayer = steps.Any(s => s is { Kind: SceneStepKind.Cast, TargetsPlayer: true } or { Kind: SceneStepKind.KillCredit });
        if (trigger != null && plays.Count > 1 && !needsPlayer &&
            plays.Count(p => SceneTrigger.Find(sniff.Events, actors[0], starters, p.TimeMs)?.Description == trigger.Description) * 2 <= plays.Count)
            trigger = null;
        // the packet has no quest giver
        if (trigger is { Entry: null, Kind: SceneTriggerKind.QuestReward or SceneTriggerKind.QuestAccept })
        {
            var givers = trigger.Kind == SceneTriggerKind.QuestReward ? await database.GetQuestEnders(trigger.Id) : await database.GetQuestStarters(trigger.Id);
            if ((givers.FirstOrDefault(g => g.Type == QuestRelationObjectType.Creature && g.Entry == objects[actors[0]].Entry) ?? givers.FirstOrDefault()) is { } giver)
                trigger = trigger with { Entry = giver.Entry, IsGameObject = giver.Type == QuestRelationObjectType.GameObject };
        }
        if (trigger != null)
        {
            if (plays.Count <= 1 && !await trigger.IsAbout(steps.Select(s => s.Entry).ToHashSet(), database))
                notes.Add($"Nothing in the sniff links '{trigger.Description}' with the scene, it can be a coincidence: check that the scene has something to do with it before you use this start");
            var delay = startMs - trigger.TimeMs;
            // what the actors did before it has another reason
            if (delay < -SceneBuilder.SameMomentMs && steps.RemoveAll(s => s.Time < -delay) is > 0 and var before)
                notes.Add($"The first {before} steps of the timeline happened before {trigger.Description} (packet range from {input.FromPacket}): the draft starts with the first one after it");
            trigger = trigger with { DelayMs = Math.Abs(delay) < SceneBuilder.SameMomentMs ? 0 : delay, SummonedByPlayer = SceneTrigger.IsSummonOfPlayer(objects[actors[0]], sniff.Events, trigger.TimeMs) };
        }
        if (trigger is { Kind: SceneTriggerKind.Spawn } && trigger.Entry == mainEntry && CountSilentSpawns(sniff.Events, mainEntry, steps) is > 0 and var silent)
            notes.Add($"{silent} other creatures {mainEntry} were spawned without the scene, but with the draft every one starts it: use the script of a spawn, a condition, or let the event which spawns it start the relay");
        SceneRepeat? repeat = null;
        if (plays.Count > 1)
        {
            var pauses = plays.Zip(plays.Skip(1), (a, b) => (int)(b.TimeMs - a.TimeMs)).ToList();
            repeat = new SceneRepeat(pauses.Min() / 1000 * 1000, (pauses.Max() + 999) / 1000 * 1000);
            notes.Add($"The scene is played {plays.Count} times, it starts at packets {string.Join(", ", plays.Take(10).Select(p => p.Packet))}, every {pauses.Min() / 1000} - {pauses.Max() / 1000} s: " +
                      (trigger == null && !needsPlayer ? "the draft starts it with a timer. " : "") + "Compare the plays, one can have a step the others don't have");
        }
        if (trigger == null && needsPlayer)
        {
            repeat = null; // a timer has no player
            notes.Add("Something in the scene happens to the player, but what the player did to start it was not found: start the script with an event which has the player as its target");
        }
        notes.AddRange(SceneNotes.OfSummons(steps));
        notes.AddRange(SceneNotes.OfLateActors(steps, objects, spells.Value));
        notes.AddRange(SceneNotes.OfPlayer(sniff.Events, actorSet, input.FromPacket, input.ToPacket, Math.Max(startMs, trigger?.TimeMs ?? 0)));
        if (spells.Value.WarningOfMissingData() is { } warning)
            notes.Insert(0, warning);
        var drafts = await writers[0].Scene(mainEntry, steps, repeat, trigger, notes);
        if (composer != null)
        {
            (drafts, var kept) = await composer.KeepExisting(drafts);
            foreach (var (entry, count, replaced) in kept)
            {
                if (count > 0)
                    notes.Add($"The draft of {entry} begins with the {count} events which it has already: an update replaces the whole script");
                if (replaced > 0)
                    notes.Add($"The draft of {entry} lacks {replaced} events which it has now: they only say lines which the scene says at the same time");
            }
        }
        // the creature which starts the scene gets a script, too
        foreach (var entry in steps.Select(s => s.Entry).Concat(trigger is { Entry: { } starter, IsGameObject: false } ? [starter] : []).Distinct())
            if (ServerScript.NoteOf(await database.GetCreatureTemplate(entry)) is { } note)
                notes.Insert(0, note);
        var existing = await FindExisting(content, notes);
        var written = ScriptDrafts.Of(drafts);
        var verification = sceneReader == null ? null : (await content.Compare(sceneReader, creatureReader, new SceneScripts(null, null, written), spells.Value)).FirstOrDefault();
        return new SniffSceneDraftOutput
        {
            Existing = existing, Timeline = timeline, Drafts = drafts, Notes = notes.Distinct().ToList(),
            Verification = verification == null ? null : content.WithTrigger(verification, sniff, input.FromPacket, input.ToPacket).OnlyProblems(),
            DraftProblems = await DraftValidator.Validate(tools, written, token) is { Count: > 0 } problems ? problems : null
        };
    }

    /// <summary>The creatures which appear in sight and don't say what the main actor says.</summary>
    private static int CountSilentSpawns(IReadOnlyList<SniffEvent> events, uint entry, IReadOnlyList<SceneStep> steps)
    {
        var lines = steps.Where(s => s.Entry == entry).SelectMany(s => s.Texts).ToHashSet();
        if (lines.Count == 0)
            return 0;
        var spawned = new HashSet<string>();
        foreach (var e in events)
            if (e.Entry != entry || e.Guid == null)
                continue;
            else if (e.Type == SniffEventType.Spawn)
                spawned.Add(e.Guid);
            else if (e is { Type: SniffEventType.Chat, Text: { } text } && lines.Contains(text))
                spawned.Remove(e.Guid);
        return spawned.Count;
    }

    private async Task<ExistingSceneScript?> FindExisting(SniffScene scene, List<string> notes)
    {
        if (sceneReader == null || (await scene.Compare(sceneReader, creatureReader, new SceneScripts(null, null, ScriptDrafts.None), spells.Value)).FirstOrDefault() is not { Matched: >= MinMatched } best)
            return null;
        var missing = best.Missing.Where(m => m.DoneBy == null).ToList();
        var done = scene.Steps.Count - missing.Count;
        if (done * 2 >= scene.Steps.Count)
            notes.Insert(0, $"{best.Script} does {done} of the {scene.Steps.Count} steps already. With the draft the scene would run twice: change that script instead (sniff_verify_scene tells where it differs)");
        return new ExistingSceneScript { Script = best.Script, Steps = done, Score = best.Score, Missing = missing.Take(MaxMissing).ToList() };
    }

    /// <summary>The closest creature of an entry can't be told apart from the others: such actors are started by their spawn.</summary>
    private async Task FindSpawns(SniffEventCollector sniff, IReadOnlyList<SceneStep> steps, IReadOnlyList<SceneStep> sameEntry, uint mainEntry, List<string> notes, CancellationToken token)
    {
        foreach (var actors in sameEntry.GroupBy(s => s.Entry))
        {
            var context = await SniffExtractionContext.Create(new[] { sniff }, database, null, actors.Key, false, token);
            var spawns = context.Creatures.Where(c => c.DatabaseGuid.HasValue).ToDictionary(c => c.GuidString, c => c.DatabaseGuid!.Value);
            // (a line of another play has only the number)
            foreach (var actor in actors)
                if (spawns.TryGetValue(actor.Actor!, out var spawn))
                    foreach (var step in steps)
                        if (step.Entry == actor.Entry && step.Number == actor.Number)
                            step.SpawnGuid = spawn;
            notes.Add($"Several actors have the entry {actors.Key}, each has its own part: " +
                      string.Join(", ", actors.Select(a => $"#{a.Number} = {(a.SpawnGuid is { } guid ? $"spawn {guid}" : a.Actor)}")));
            if (actors.Any(a => a.SpawnGuid == null && (a.Entry != mainEntry || a.Number != 1)))
                notes.Add($"Some of the actors {actors.Key} are not spawns of the database (summons?): the draft takes the closest creature of the entry for them, fix the targets");
            if (actors.Key == mainEntry)
                notes.Add($"Every creature {mainEntry} would start the scene: give the script to the guid of the main actor, or add a condition");
        }
    }

    private async Task AddUnheardLines(SniffSceneDraftInput input, SniffEventCollector sniff, List<SniffEvent> scene, List<SceneBuilder.ScenePlay> plays,
        List<SceneStep> steps, long sceneStart, HashSet<uint> entries, List<string> notes, CancellationToken token)
    {
        if (scene.Count == 0)
            return;
        foreach (var play in plays)
            foreach (var line in SceneBuilder.AddUnheardLines(steps, sceneStart, play, sniff.Events, entries, scene[0].Entry!.Value))
                notes.Add($"'{line.OtherTexts?[^1] ?? line.Text}' is from the play at packet {play.Packet}");
        foreach (var other in input.OtherDocumentIndexes ?? new())
        {
            if (other == input.DocumentIndex)
                continue;
            var (_, otherSniff) = await SniffQueryHelpers.Load(documentManager, index, other, token);
            int playsThere = 0;
            foreach (var guid in otherSniff.Objects.Values.Where(o => o.Entry == scene[0].Entry).Select(o => o.Guid).Distinct())
                foreach (var play in SceneBuilder.FindPlays(scene, otherSniff.Events, guid))
                {
                    playsThere++;
                    foreach (var line in SceneBuilder.AddUnheardLines(steps, sceneStart, play, otherSniff.Events, entries, scene[0].Entry!.Value))
                        notes.Add($"'{line.OtherTexts?[^1] ?? line.Text}' is from the play at packet {play.Packet} of document {other}");
                }
            notes.Add($"Document {other} has the scene {playsThere} times");
        }
        foreach (var entry in entries)
            if (steps.Count(s => s.Entry == entry && s.Kind == SceneStepKind.Emote && s.Id is 1 or 5 or 6) > steps.Count(s => s.Entry == entry && s.Kind == SceneStepKind.Talk))
                notes.Add($"{entry} makes more gestures of talking than it says lines: the player was too far away to hear it? Another sniff may have the lines (otherDocumentIndexes)");
    }
}
