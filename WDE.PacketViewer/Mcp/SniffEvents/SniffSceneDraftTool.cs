using WDE.PacketViewer.Extraction.Drafts.Models;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Mcp.SniffEvents;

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
    [Description("Why the drafts must not be applied as they are: a script plays the scene already, with the drafts it would run twice. Omitted = no such script was found")]
    public string? DoNotApply { get; init; }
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
    private const int MaxPlays = 10;
    private const int MsPerSecond = 1000;

    private readonly IDocumentManager documentManager;
    private readonly SniffEventIndexService index;
    private readonly Lazy<IDbcSpellService> spells;
    private readonly Lazy<SpellTargetCheck> spellTargets;
    private readonly IReadOnlyList<ISniffScriptDraftWriter> writers;
    private readonly ISniffScriptUsageProvider? scriptUsage;
    private readonly ISniffSceneReader? sceneReader;
    private readonly ISniffScriptReader? creatureReader;
    private readonly ISniffScriptComposer? composer;
    private readonly ICachedDatabaseProvider database;
    private readonly IMcpToolCaller tools;

    public SniffSceneDraftTool(ICachedDatabaseProvider database, IDocumentManager documentManager, SniffEventIndexService index, Lazy<IDbcSpellService> spells, Lazy<SpellTargetCheck> spellTargets, IEnumerable<ISniffScriptDraftWriter> writers,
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
        this.spellTargets = spellTargets;
        this.writers = writers.ToList();
    }

    public override string Name => "sniff_scene_draft";
    public override string Description => "Turns a scene of the sniff (a packet range and its actors) into a script draft with the original pauses: an inline action list per actor for smart_script_update, or a relay for dbscript_update on CMaNGOS. Texts, emotes, sounds, casts, moves, jumps and despawns are taken over; what happened right before the scene (a quest, a gossip, a click, the spawn...) starts it when the core has an event for that, and it needs a review like the targets.";

    /// <summary>A scene on the way to its draft.</summary>
    /// <param name="Input">of the tool</param>
    /// <param name="Sniff">with the scene</param>
    /// <param name="Content">what the actors do</param>
    /// <param name="Plays">how often the main actor does it</param>
    /// <param name="Notes">for the reader of the draft</param>
    private sealed record DraftedScene(SniffSceneDraftInput Input, SniffEventCollector Sniff, SniffScene Content, IReadOnlyList<SceneBuilder.ScenePlay> Plays, List<string> Notes)
    {
        public List<SceneStep> Steps => Content.Steps;
        /// <summary>The script of the editor which does most of it, null = none.</summary>
        public string? AlreadyPlayedBy { get; set; }
        public string MainActor => Content.Actors[0];
        public uint MainEntry => Content.MainEntry;
        public IReadOnlySet<string> Actors { get; } = Content.Actors.ToHashSet();
        /// <summary>In the time of the sniff.</summary>
        public long StartMs => Content.StartMs;
        /// <summary>Something happens to the player: a timer can't start it.</summary>
        public bool NeedsPlayer => Steps.Any(s => s is { Kind: SceneStepKind.Cast, TargetsPlayer: true } or { Kind: SceneStepKind.KillCredit });
    }

    protected override async Task<SniffSceneDraftOutput> Execute(SniffSceneDraftInput input, CancellationToken token)
    {
        if (writers.Count == 0)
            throw new McpToolException("No script system for this core");
        var scene = await Load(input, token);
        var (steps, notes) = (scene.Steps, scene.Notes);
        var sameEntry = SceneBuilder.NumberActors(steps, scene.Content.Actors, scene.MainEntry);
        await FindSpawns(scene.Sniff, steps, sameEntry, scene.MainEntry, notes, token);
        var severalActors = sameEntry.Select(s => s.Entry).ToHashSet();
        var seen = steps.ToList();

        await AddOtherScripts(scene);
        notes.AddRange(SceneNotes.OfFights(scene.Sniff.Events, scene.Actors, input.FromPacket, input.ToPacket, scene.StartMs));
        notes.AddRange(SceneNotes.OfUnclearLines(scene.Sniff.Events, scene.Actors, input.FromPacket, input.ToPacket, scene.StartMs));
        notes.AddRange(SceneNotes.OfOthersNearby(scene.Sniff.Events, scene.Content.Objects, scene.Actors, input.FromPacket, input.ToPacket, scene.StartMs));
        notes.AddRange(SceneNotes.OfVehicles(scene.Sniff.Events, scene.Actors, input.FromPacket, input.ToPacket, scene.StartMs));
        notes.AddRange(SceneNotes.OfSpawnsBefore(scene.Sniff.Events, scene.Content.Actors, steps, scene.Content.Objects, spells.Value, scene.StartMs));
        notes.AddRange(SceneNotes.OfCastsBefore(scene.Sniff.Events, scene.Actors, input.FromPacket, input.ToPacket, spells.Value));
        notes.AddRange(SceneNotes.OfLaterDespawns(scene.Sniff.Events, steps, scene.Actors, input.ToPacket));
        var trigger = await FindTrigger(scene);
        if (LeaderInsteadOfMain(scene, trigger) is { } leader)
        {
            var draft = await Execute(new SniffSceneDraftInput
            {
                DocumentIndex = input.DocumentIndex, FromPacket = input.FromPacket, ToPacket = input.ToPacket, Actors = [leader, .. scene.Content.Actors.Where(a => a != leader)], OtherDocumentIndexes = input.OtherDocumentIndexes, Skip = input.Skip
            }, token);
            draft.Notes.Insert(0, $"{scene.MainEntry} spawns only after {trigger!.Description}: {trigger.Entry}, which was there, is the main actor of this draft");
            return draft;
        }
        var toPacket = input.ToPacket;
        if (SceneEnd.RemoveNext(steps, scene.Sniff.Events, scene.Content.Actors, trigger, input.ToPacket) is { } next)
        {
            toPacket = next.Packet - 1;
            seen.RemoveAll(s => s.Packet > next.Packet);
            notes.Insert(0, $"{next.What} at packet {next.Packet}, and only then {string.Join(", ", next.Actors)} acts: that is another start, so the draft ends there. Draft what comes then from packet {next.Packet} on, with its own actors");
        }
        var timeline = seen.Select(s => Describe(s, severalActors.Contains(s.Entry))).ToList();
        var repeat = FindRepeat(scene, trigger);
        notes.AddRange(SceneNotes.OfOtherPlaces(scene.Sniff.Events, steps));
        notes.AddRange(SceneNotes.OfSummons(steps));
        notes.AddRange(SceneNotes.OfRepeats(steps));
        notes.AddRange(SceneNotes.OfUnknownSpells(steps, spells.Value));
        notes.AddRange(await spellTargets.Value.NotesOf([scene.Sniff], scene.Content.Casts));
        notes.AddRange(SceneNotes.OfLateActors(steps, scene.Content.Objects, spells.Value));
        notes.AddRange(SceneNotes.OfPlayer(scene.Sniff.Events, scene.Actors, input.FromPacket, toPacket, Math.Max(scene.StartMs, trigger?.TimeMs ?? 0)));
        if (spells.Value.WarningOfMissingData() is { } warning)
            notes.Insert(0, warning);

        var notesOfScene = notes.ToList();
        var drafts = await KeepExisting(await writers[0].Scene(scene.MainEntry, steps, repeat, trigger, notes), notes);
        var verification = await Verify(scene, drafts);
        // the creatures keep the events which they have: what those do in the scene is not written once more
        if (verification?.Steps.Select(s => s.Repeats).OfType<RepeatedStep>().ToList() is { Count: > 0 } repeated &&
            steps.Where(s => !repeated.Any(r => r.Kind == s.Kind && r.Packet == s.Packet)).ToList() is { Count: > 0 } others)
        {
            notes.Clear();
            notes.AddRange(notesOfScene);
            notes.AddRange(steps.Except(others).Select(s => $"Left out, an event which the creature has already does it: {Describe(s, severalActors.Contains(s.Entry)).Trim()}"));
            drafts = await KeepExisting(await writers[0].Scene(scene.MainEntry, others, repeat, trigger, notes), notes);
            verification = await Verify(scene, drafts);
        }
        // all steps of the draft are from the sniff: what did not happen there are events which the creatures had before
        if (verification?.Steps.Where(s => s.Result == VerificationResult.NotSeen && steps.Any(step => s.Place.Script == ScriptedScene.NameOfCreature(step.Entry))).ToList() is { Count: > 0 } kept)
            notes.Insert(0, $"The creatures have events in the database which did not happen in this scene: {string.Join("; ", kept.Select(s => $"{s.Place.Script}, event {s.Place.Row}: {s.What}"))}. They are no part of the draft, but they lower the score of the verification: check if they are wrong");
        // the creature which starts the scene gets a script, too
        foreach (var entry in steps.Select(s => s.Entry).Concat(trigger is { Entry: { } starter, IsGameObject: false } ? [starter] : []).Distinct())
            if (ServerScript.NoteOf(await database.GetCreatureTemplate(entry)) is { } note)
                notes.Insert(0, note);
        var existing = await FindExisting(scene);
        var written = ScriptDrafts.Of(drafts);
        List<DraftProblem> problems = [.. await DraftValidator.Validate(tools, written, token), .. DraftedTexts.Check(written, scene.Sniff.Events)];
        return new SniffSceneDraftOutput
        {
            DoNotApply = scene.AlreadyPlayedBy is { } script ? $"{script} plays the scene already: change that script where it differs" : null,
            Existing = existing, Timeline = timeline, Drafts = drafts, Notes = notes.Distinct().ToList(),
            Verification = verification == null ? null : scene.Content.WithTrigger(verification).OnlyProblems(),
            DraftProblems = problems.Count > 0 ? problems : null
        };
    }

    /// <returns>null = nothing reads the scripts of the core</returns>
    private async Task<SceneVerification?> Verify(DraftedScene scene, IReadOnlyList<SniffScriptDraft> drafts) =>
        sceneReader == null ? null : (await scene.Content.Compare(sceneReader, creatureReader, new SceneScripts(null, null, ScriptDrafts.Of(drafts)), spells.Value)).FirstOrDefault();

    /// <summary>The scene of the packets, with the lines which only other plays have.</summary>
    private async Task<DraftedScene> Load(SniffSceneDraftInput input, CancellationToken token)
    {
        var (_, sniff) = await SniffQueryHelpers.Load(documentManager, index, input.DocumentIndex, token);
        var notes = new List<string>();
        var content = await SniffScene.Load(sniff, input.Actors, input.FromPacket, input.ToPacket, spells.Value, database, notes);
        if (input.Skip is { Count: > 0 } skip)
            content.Steps.RemoveAll(s => skip.Contains(s.Kind));
        if (content.Steps.Count == 0)
            throw new McpToolException("The actors do nothing in this packet range");
        var ofMainActor = SceneBuilder.SceneOf(sniff.Events, content.Actors[0], input.FromPacket, input.ToPacket);
        var plays = SceneBuilder.FindPlays(ofMainActor, sniff.Events, content.Actors[0]);
        if (plays.Count > 1 && SceneFollowers.SaysOnce(ofMainActor, sniff.Events, content.Objects[content.Actors[0]]))
        {
            notes.Add($"{content.MainEntry} is a companion of the player and says each line of the scene only once: something near the player starts it (a place, a creature, an area), and not a timer");
            plays.RemoveAll(p => !p.IsScene);
        }
        var scene = new DraftedScene(input, sniff, content, plays, notes);
        if (input.Skip?.Contains(SceneStepKind.Talk) != true)
            await AddUnheardLines(input, sniff, ofMainActor, plays, content.Steps, scene.StartMs, content.Actors.Select(a => content.Objects[a].Entry).ToHashSet(), notes, token);
        return scene;
    }

    /// <summary>One line of the timeline.</summary>
    private string Describe(SceneStep step, bool hasNumber)
    {
        var text = new StringBuilder($"{step.Time,7} ms  {step.Entry}");
        if (hasNumber)
            text.Append($" #{step.Number}");
        text.Append($": {step.Kind} ");
        if (step.Kind == SceneStepKind.Cast)
            text.Append($"{step.Id} {spells.Value.GetName(step.Id)}");
        else if (step.Id != 0)
            text.Append(step.Kind == SceneStepKind.Talk ? $"with emote {step.Id}: " : step.Id.ToString());
        text.AppendJoin(" | ", step.Texts);
        if (ScenePosition.Of(step.Position) is { } position)
            text.Append($" to {position}");
        if (step.Orientation is { } orientation)
            text.Append($", facing {orientation:0.##}");
        if (step.Runs)
            text.Append(", runs");
        if (step.TargetsPlayer)
            text.Append(" on the player");
        else if (step.Kind != SceneStepKind.Move && step is { TargetEntry: { } target, TargetsSelf: false })
            text.Append($" on {target}");
        return text.ToString();
    }

    /// <summary>Tells which scripts have the actors or say the lines already.</summary>
    private async Task AddOtherScripts(DraftedScene scene)
    {
        if (scriptUsage == null)
            return;
        var acting = scene.Steps.Select(s => s.Entry).Distinct().ToList();
        var otherScripts = await scriptUsage.FindScripts(acting);
        foreach (var entry in acting)
            if (otherScripts.Of(entry) is { Count: > 0 } scripts)
                scene.Notes.Add($"{entry} acts in {string.Join(", ", scripts)}: check that the scene is not there already (dbscript_get)");
        var texts = scene.Steps.Where(s => !string.IsNullOrEmpty(s.Text)).Select(s => s.Text!).Distinct().ToList();
        var usages = await scriptUsage.FindTexts(texts);
        var common = texts.Count > 0 && usages.Count == texts.Count ? usages.Select(u => u.Scripts).Aggregate((a, b) => a.Intersect(b).ToList()) : [];
        if (common.Count > 0)
        {
            scene.AlreadyPlayedBy = string.Join(", ", common);
            scene.Notes.Add($"All lines are said by {scene.AlreadyPlayedBy} already: compare it with this draft");
        }
        else
            foreach (var script in usages.SelectMany(u => u.Scripts.Select(s => (Script: s, u.Text))).GroupBy(u => u.Script, u => u.Text))
                scene.Notes.Add($"{script.Key} says {(script.Count() == 1 ? $"'{script.First()}'" : $"{script.Count()} of the {texts.Count} lines")} already");
    }

    /// <summary>What starts the scene. The steps before it are left out.</summary>
    private async Task<SceneTrigger?> FindTrigger(DraftedScene scene)
    {
        var (events, input, steps, notes) = (scene.Sniff.Events, scene.Input, scene.Steps, scene.Notes);
        var firstLine = events.FirstOrDefault(e => e.Packet >= input.FromPacket && e.Packet <= input.ToPacket && e.Type == SniffEventType.Chat && e.Guid != null && scene.Actors.Contains(e.Guid));
        // who is summoned by the scene does not start it
        var starters = scene.Actors.Except(steps.Select(s => s.SummonedActor).OfType<string>()).ToHashSet();
        // (long before the first line there are other steps)
        if ((SceneTrigger.Find(events, scene.MainActor, starters, firstLine?.TimeMs ?? scene.StartMs) ?? SceneTrigger.Find(events, scene.MainActor, starters, scene.StartMs)) is not { } trigger)
            return null;
        // the player does something all the time: what starts a scene is there in most of the plays
        if (scene.Plays.Count > 1 && !scene.NeedsPlayer &&
            scene.Plays.Count(p => SceneTrigger.Find(events, scene.MainActor, starters, p.TimeMs)?.Description == trigger.Description) * 2 <= scene.Plays.Count)
            return null;
        trigger = await WithGiver(trigger, scene.MainEntry);
        var acting = steps.Select(s => s.Entry).ToHashSet();
        var isSummon = trigger.Kind == SceneTriggerKind.UseItem && spells.Value.SummonedBy(trigger.Id).Any(acting.Contains);
        if (scene.Plays.Count <= 1 && !isSummon && !await trigger.IsAbout(acting, database))
            notes.Add($"Nothing in the sniff links '{trigger.Description}' with the scene, it can be a coincidence: check that the scene has something to do with it before you use this start");
        var delay = scene.StartMs - trigger.TimeMs;
        // what the actors did before it has another reason
        if (delay < -SceneBuilder.SameMomentMs && steps.RemoveAll(s => s.Time < -delay) is > 0 and var before)
            notes.Add($"The first {before} steps of the timeline happened before {trigger.Description} (packet range from {input.FromPacket}): the draft starts with the first one after it");
        if (trigger.Kind == SceneTriggerKind.Spawn && trigger.Entry == scene.MainEntry && CountSilentSpawns(events, scene.MainEntry, steps) is > 0 and var silent)
            notes.Add($"{silent} other creatures {scene.MainEntry} were spawned without the scene, but with the draft every one starts it: use the script of a spawn, a condition, or let the event which spawns it start the relay");
        return trigger with
        {
            DelayMs = Math.Abs(delay) < SceneBuilder.SameMomentMs ? 0 : delay, SummonedByPlayer = SceneTrigger.IsSummonOfPlayer(scene.Content.Objects[scene.MainActor], events, trigger.TimeMs)
        };
    }

    /// <summary>A script can't belong to a creature which is not there when the scene starts.</summary>
    /// <returns>the guid of the actor which gets the trigger, null = the main actor is right</returns>
    private static string? LeaderInsteadOfMain(DraftedScene scene, SceneTrigger? trigger) =>
        trigger is { Entry: { } starter, IsGameObject: false } && starter != scene.MainEntry && scene.Content.Places.SpawnOf(scene.MainEntry) is { } spawn && spawn + scene.StartMs > trigger.TimeMs &&
        scene.Content.Places.SpawnOf(starter) == null ? scene.Content.Actors.FirstOrDefault(a => scene.Content.Objects[a].Entry == starter) : null;

    /// <summary>The packet of a quest has no quest giver.</summary>
    private async Task<SceneTrigger> WithGiver(SceneTrigger trigger, uint mainEntry)
    {
        if (trigger is not { Entry: null, Kind: SceneTriggerKind.QuestReward or SceneTriggerKind.QuestAccept })
            return trigger;
        var givers = trigger.Kind == SceneTriggerKind.QuestReward ? await database.GetQuestEnders(trigger.Id) : await database.GetQuestStarters(trigger.Id);
        return (givers.FirstOrDefault(g => g.Type == QuestRelationObjectType.Creature && g.Entry == mainEntry) ?? givers.FirstOrDefault()) is { } giver
            ? trigger with { Entry = giver.Entry, IsGameObject = giver.Type == QuestRelationObjectType.GameObject } : trigger;
    }

    /// <returns>null = it is played once, or a timer can't start it</returns>
    private static SceneRepeat? FindRepeat(DraftedScene scene, SceneTrigger? trigger)
    {
        SceneRepeat? repeat = null;
        if (scene.Plays.Count > 1)
        {
            var pauses = scene.Plays.Zip(scene.Plays.Skip(1), (a, b) => (int)(b.TimeMs - a.TimeMs)).ToList();
            var (min, max) = (pauses.Min() / MsPerSecond, pauses.Max() / MsPerSecond);
            repeat = new SceneRepeat(min * MsPerSecond, (pauses.Max() + MsPerSecond - 1) / MsPerSecond * MsPerSecond);
            scene.Notes.Add($"The scene is played {scene.Plays.Count} times, it starts at packets {string.Join(", ", scene.Plays.Take(MaxPlays).Select(p => p.Packet))}, every {min} - {max} s: " +
                            (trigger == null && !scene.NeedsPlayer ? "the draft starts it with a timer. " : "") + "Compare the plays, one can have a step the others don't have");
        }
        if (trigger != null || !scene.NeedsPlayer)
            return repeat;
        scene.Notes.Add("Something in the scene happens to the player, but what the player did to start it was not found: start the script with an event which has the player as its target");
        return null;
    }

    /// <summary>The drafts with the events which the creatures have already.</summary>
    private async Task<IReadOnlyList<SniffScriptDraft>> KeepExisting(IReadOnlyList<SniffScriptDraft> written, List<string> notes)
    {
        if (composer == null)
            return written;
        var (drafts, kept) = await composer.KeepExisting(written);
        foreach (var (entry, count, replaced) in kept)
        {
            if (count > 0)
                notes.Add($"The draft of {entry} begins with the {count} events which it has already: an update replaces the whole script");
            if (replaced > 0)
                notes.Add($"The draft of {entry} lacks {replaced} events which it has now: they only do what the scene does as well, when the same happens");
        }
        return drafts;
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

    private async Task<ExistingSceneScript?> FindExisting(DraftedScene drafted)
    {
        var scene = drafted.Content;
        if (sceneReader == null || (await scene.Compare(sceneReader, creatureReader, new SceneScripts(null, null, ScriptDrafts.None), spells.Value)).FirstOrDefault() is not { Matched: >= MinMatched } best)
            return null;
        var missing = best.Missing.Where(m => m.DoneBy == null).ToList();
        var done = scene.Steps.Count - missing.Count;
        // the lines tell which scene it is: the rest can be other steps to the same end
        var lines = scene.Steps.Count(s => s.Kind == SceneStepKind.Talk);
        var saidLines = lines - missing.Count(m => m.Kind == SceneStepKind.Talk);
        if (done * 2 >= scene.Steps.Count || saidLines >= MinMatched && saidLines * 2 > lines)
        {
            drafted.AlreadyPlayedBy = best.Script;
            drafted.Notes.Insert(0, $"{best.Script} does {done} of the {scene.Steps.Count} steps already. With the draft the scene would run twice: change that script instead (sniff_verify_scene tells where it differs)");
        }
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

    private async Task AddUnheardLines(SniffSceneDraftInput input, SniffEventCollector sniff, IReadOnlyList<SniffEvent> scene, IReadOnlyList<SceneBuilder.ScenePlay> plays,
        List<SceneStep> steps, long sceneStart, HashSet<uint> entries, List<string> notes, CancellationToken token)
    {
        if (scene.Count == 0)
            return;
        foreach (var play in plays)
            foreach (var line in SceneBuilder.AddUnheardLines(steps, sceneStart, play, sniff.Events, entries, scene[0].Entry!.Value))
                notes.Add($"'{line.Lines.Last().Text}' is from the play at packet {play.Packet}");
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
                        notes.Add($"'{line.Lines.Last().Text}' is from the play at packet {play.Packet} of document {other}");
                }
            notes.Add($"Document {other} has the scene {playsThere} times");
        }
        foreach (var entry in entries)
            if (steps.Count(s => s.Entry == entry && s.Kind == SceneStepKind.Emote && s.Id is 1 or 5 or 6) > steps.Count(s => s.Entry == entry && s.Kind == SceneStepKind.Talk))
                notes.Add($"{entry} makes more gestures of talking than it says lines: the player was too far away to hear it? Another sniff may have the lines (otherDocumentIndexes)");
    }
}
