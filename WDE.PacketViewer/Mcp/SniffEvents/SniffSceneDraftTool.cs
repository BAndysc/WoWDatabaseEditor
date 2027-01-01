using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Processing.Processors.ActionReaction;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Mcp.SniffEvents;

[AutoRegister]
[SingleInstance]
public class SniffSceneDraftTool : McpTool<SniffSceneDraftInput, SniffSceneDraftOutput>
{
    private readonly Lazy<IDbcSpellService> spells;
    private readonly Lazy<SpellTargetCheck> spellTargets;
    private readonly ICachedDatabaseProvider database;
    private readonly IMcpToolCaller tools;
    private readonly ClickCheck clicks;
    /// <summary>null = the core has no script system</summary>
    private readonly Lazy<Stages>? stages;

    /// <summary>The steps on the way to a draft. (The spells are not loaded before the tool is used.)</summary>
    private sealed record Stages(SceneLoader Loader, SceneStartFinder Starts, KnownSceneScripts KnownScripts, KnownGossipOptions GossipOptions, SceneScriptWriter Writer);

    public SniffSceneDraftTool(ICachedDatabaseProvider database, IDocumentManager documentManager, SniffEventIndexService index, Lazy<IDbcSpellService> spells, Lazy<SpellTargetCheck> spellTargets,
        IEnumerable<ISniffScriptDraftWriter> writers, IEnumerable<ISniffScriptUsageProvider> scriptUsage, IEnumerable<ISniffSceneReader> sceneReaders, IEnumerable<ISniffScriptReader> creatureReaders,
        IEnumerable<ISniffScriptComposer> composers, IEnumerable<ICreatureGossipMenusProvider> gossipMenus, IMcpToolCaller tools, ClickCheck clicks, IEnumerable<IHitScriptsProvider> hitScripts)
    {
        this.tools = tools;
        this.clicks = clicks;
        this.database = database;
        this.spells = spells;
        this.spellTargets = spellTargets;
        var (sceneReader, creatureReader) = (sceneReaders.FirstOrDefault(), creatureReaders.FirstOrDefault());
        if (writers.FirstOrDefault() is { } writer)
            stages = new Lazy<Stages>(() => new Stages(
                new SceneLoader(documentManager, index, database, spells.Value, hitScripts.FirstOrDefault()),
                new SceneStartFinder(database, spells.Value),
                new KnownSceneScripts(scriptUsage.FirstOrDefault(), sceneReader, creatureReader, spells.Value, new WaitCorrector(composers.FirstOrDefault(), sceneReader, creatureReader, spells)),
                new KnownGossipOptions(database, gossipMenus.FirstOrDefault()),
                new SceneScriptWriter(writer, composers.FirstOrDefault(), sceneReader, creatureReader, spells.Value)));
    }

    public override string Name => ScriptTools.SniffSceneDraft;
    public override string Description => "Turns a scene of the sniff (a packet range and its actors) into a script draft with the original pauses: " +
        "an inline action list per actor for smart_script_update, or a relay for dbscript_update on CMaNGOS. " +
        "Texts, emotes, sounds, casts, moves, jumps and despawns are taken over; what happened right before the scene (a quest, a gossip, a click, " +
        "the spawn...) starts it when the core has an event for that, and it needs a review like the targets.";

    protected override async Task<SniffSceneDraftOutput> Execute(SniffSceneDraftInput input, CancellationToken token)
    {
        if (stages == null)
            throw new McpToolException("No script system for this core");
        var (loader, starts, knownScripts, gossipOptions, writer) = stages.Value;
        var scene = await loader.Load(input, token);
        var sameEntry = SceneBuilder.NumberActors(scene.Steps, scene.Content.Actors, scene.MainEntry);
        await loader.FindSpawns(scene, sameEntry, token);
        if (writer.TellsDeaths)
            SceneDeaths.MarkTold(scene.Steps, scene.Sniff.Events, scene.StartMs, writer.TellsDeathsOfSummons);
        var severalActors = sameEntry.Select(s => s.Entry).ToHashSet();
        // (the start leaves out steps which the timeline has)
        List<SceneStep> seen = [.. scene.Steps];

        if (SummonsByPlayer.CallerOf(scene.Steps, scene.StartMs, scene.MainActor, scene.Content.Objects, scene.Sniff.Events) is { } caller)
        {
            var draft = await Execute(input.With([caller, .. scene.Content.Actors.Where(a => a != caller)]), token);
            draft.Notes.Insert(0, $"{scene.MainEntry} only comes because {scene.Content.Objects[caller].Entry} makes the player summon it: {scene.Content.Objects[caller].Entry} is the main actor of this draft");
            return draft;
        }

        await knownScripts.AddNotes(scene);
        AddNotesOfRange(scene);
        var trigger = await starts.Find(scene);
        if (SceneStartFinder.LeaderInsteadOfMain(scene, trigger) is { } leader)
        {
            var draft = await Execute(input.With([leader, .. scene.Content.Actors.Where(a => a != leader)]), token);
            draft.Notes.Insert(0, $"{scene.MainEntry} spawns only after {trigger!.Description}: {trigger.Entry}, which was there, is the main actor of this draft");
            return draft;
        }
        if (SceneStartFinder.OtherPlaysOfMain(scene, trigger) is { Count: > 0 } others)
        {
            var draft = await Execute(input.With([.. scene.Content.Actors.Except(others.Select(o => o.Actor))]), token);
            draft.Notes.Insert(0, $"The player casts {trigger!.Id} on {others.Count} more of {scene.MainEntry} (packets {others.First(ShownItems.InNote, o => o.Packet.ToString())}), and each answers its own hit: they are other plays of the same script, " +
                                  "and no actors of this draft");
            return draft;
        }
        trigger = starts.CompareWithOtherHits(scene, trigger);
        starts.CompareWithOtherPlays(scene, trigger);
        trigger = await loader.WithSpawn(scene, trigger, token);
        if (trigger is { Kind: SceneTriggerKind.Spawn, Before: { } cause } && await NoteOfCalled(scene, cause) is { } calledSpawns)
            scene.Notes.Add(calledSpawns);
        if (trigger != null && await gossipOptions.NoteOf(trigger) is { } otherNumbers)
            scene.Notes.Add(otherNumbers);
        if (trigger is { Kind: SceneTriggerKind.SpellClick, Entry: { } clicked } && await clicks.WhatIsMissing(clicked) is { } missingForClick)
            scene.Notes.Insert(0, DraftQuestion.Of(missingForClick));
        if (trigger != null && scene.Steps.Count > 0)
            GossipCasts.Add(scene.Steps, scene.StartMs, trigger, scene.Sniff.Events, spells.Value, scene.Notes, trigger is { Kind: SceneTriggerKind.SpellClick, Entry: { } withSpells } ? await clicks.SpellsOf(withSpells) : null);
        scene.Notes.AddRange(SpawnAuras.Remove(scene.Steps, scene.Sniff.Events, spells.Value));
        scene.Notes.AddRange(SceneSpawnFlags.Add(scene.Steps, trigger is { Kind: SceneTriggerKind.Spawn } ? trigger.Entry : null, entry => database.GetCachedCreatureTemplate(entry)?.NpcFlags ?? 0));
        scene.QuestsOfOthers = await starts.FindQuestsOfOthers(scene);
        var toPacket = CutAtNextStart(scene, trigger, seen);
        toPacket = CutAtLooseLine(scene, toPacket);
        ShortenBarrages(scene, seen);
        var repeat = SceneStartFinder.FindRepeat(scene, trigger);
        await AddNotesOfSteps(scene, trigger, toPacket, writer.HasEventInQuestFlags);
        scene.Notes.AddRange(SceneLoader.QuestionsOfSeveral(scene, sameEntry));

        var (drafts, verification) = await writer.Write(scene, repeat, trigger, severalActors);
        var serverScripts = new ServerScripts([scene.Sniff], database);
        AddServerScripts(scene, trigger, serverScripts);
        var ofServer = FindServerScripts(drafts, serverScripts);
        var existing = await knownScripts.FindExisting(scene);
        var random = scene.Steps.Where(s => s.Kind == SceneStepKind.Talk).GroupBy(s => s.Entry).Select(lines => RandomOrder.Find(scene.Sniff.Events, lines.Key) is { } order && order.IsIn(lines.Select(l => l.Text)) ? order : null)
            .FirstOrDefault(order => order != null);
        var doNotApply = scene.AlreadyPlayedBy is { } script ? $"{script} plays the scene already: change that script where it differs" : random != null ? RandomOrder.Warning
            : ofServer.Count > 0 ? $"{string.Join(", ", ofServer)}: the server has its own script for it, and runs that one instead of a draft. Compare the script of the server with the timeline; " +
                                   "to replace it, clear creature_template.ScriptName first" : null;
        if (doNotApply != null && !input.DraftsAnyway)
            (drafts, verification) = ([], null);
        else if (doNotApply == null && verification is { IsMostlyWrong: true })
        {
            doNotApply = $"The check of the draft with the sniff failed (score {verification.Score}, {verification.NeverStarts ?? "see the steps in 'verification'"}): it would not play this scene. " +
                         "Take another packet range or other actors, or use only the texts and the times of the timeline";
            if (!input.DraftsAnyway)
                drafts = [];
        }
        var written = ScriptDrafts.Of(drafts);
        List<DraftProblem> problems = [.. await DraftValidator.Validate(tools, written, token), .. DraftedTexts.Check(written, scene.Sniff.Events)];
        var questions = DraftQuestion.In(scene.Notes);
        return new SniffSceneDraftOutput
        {
            State = SceneDraftStates.Of(doNotApply, problems, questions),
            DoNotApply = doNotApply,
            RandomOrder = random,
            Existing = existing,
            Timeline = [.. seen.Select(s => s.Describe(severalActors.Contains(s.Entry), spells.Value))],
            Drafts = drafts,
            OpenQuestions = questions.Count > 0 ? questions : null,
            Notes = [.. scene.Notes.Where(n => !DraftQuestion.Is(n)).Distinct(), .. drafts.Count > 0 ? (string[])[DraftNotes.ScoreIsNoProof] : []],
            Verification = verification == null ? null : scene.Content.WithTrigger(verification).OnlyDoubts(),
            DraftProblems = problems.Count > 0 ? problems : null
        };
    }

    /// <summary>The database lets creatures stand there all the time though the player has to call them.</summary>
    private async Task<string?> NoteOfCalled(DraftedScene scene, SceneTrigger cause)
    {
        var objects = scene.Content.Objects;
        var first = scene.Content.Actors.Select(a => objects[a]).DistinctBy(o => o.Entry).ToDictionary(o => o.Entry);
        List<uint> permanent = [];
        var sent = cause.Kind == SceneTriggerKind.UseItem ? spells.Value.EventOf(cause.Id) : null;
        var called = CalledSpawns.Find(scene.Sniff.Events, first.Keys.ToHashSet(), cause, sent != null);
        foreach (var entry in called.Keys)
            if (ScenePosition.Of(first[entry].FirstPosition) is { } place && await SummonFinder.IsInDatabase(database, entry, first[entry].Map, place))
                permanent.Add(entry);
        if (permanent.Count == 0)
            return null;
        return DraftQuestion.Of($"The database has permanent spawns of {string.Join(", ", permanent)}, but in the sniff they came {called.Values.Max().Times()} right after {cause.Description}, and never before it. " +
            "As they are now they stand there all the time, and the scene is played with every respawn. Take these spawns away and summon the creatures" +
            (sent != null ? $" by a script of the event {sent}, which the spell {cause.Id} sends" : " when that happens"));
    }

    /// <summary>What else happens in the packets, and is no step.</summary>
    private void AddNotesOfRange(DraftedScene scene)
    {
        var (input, events, actors, notes) = (scene.Input, scene.Sniff.Events, scene.Actors, scene.Notes);
        notes.AddRange(SceneNotes.OfFights(events, scene.Steps, actors, input.FromPacket, input.ToPacket, scene.StartMs, e => scene.Content.Objects[e.Guid!].IsControlledAt(e.TimeMs)));
        notes.AddRange(SceneNotes.OfFlagsAfterFights(events, scene.Steps, actors, input.FromPacket, input.ToPacket, scene.StartMs));
        notes.AddRange(SceneNotes.OfCompletedQuests(events, scene.Steps, input.FromPacket, input.ToPacket, scene.StartMs));
        notes.AddRange(SceneNotes.OfUnclearLines(events, actors, input.FromPacket, input.ToPacket, scene.StartMs));
        notes.AddRange(SceneNotes.OfLinesOfPlayer(events, input.FromPacket, input.ToPacket, scene.StartMs));
        notes.AddRange(SceneNotes.OfOthersNearby(events, scene.Content.Objects, actors, input.FromPacket, input.ToPacket, scene.StartMs));
        if (scene.Steps.Find(s => s.Actor != null) is { } step && events.FirstOrDefault(e => e.Packet == step.Packet && e.Guid == step.Actor) is { } first)
            notes.AddRange(SceneNotes.OfMissingSummons(SceneSummons.Find(RelatedSceneFinder.Of(scene.Sniff), events, scene.Content.Objects, actors, first, scene.StartMs + scene.Steps[^1].Time), scene.StartMs));
        notes.AddRange(SceneNotes.OfTransports(scene.Steps));
        notes.AddRange(SceneNotes.OfVehicles(events, actors, input.FromPacket, input.ToPacket, scene.StartMs));
        notes.AddRange(SceneNotes.OfCarriers(events, scene.Content.Objects, actors, input.FromPacket, input.ToPacket, scene.StartMs));
        notes.AddRange(SceneNotes.OfFalls(events, actors, input.FromPacket, input.ToPacket, scene.StartMs));
        notes.AddRange(SceneTeleports.NotesOf(events, input.FromPacket, input.ToPacket, scene.StartMs, spells.Value));
        notes.AddRange(SceneNotes.OfLooks(events, actors, input.FromPacket, input.ToPacket, scene.StartMs));
        notes.AddRange(new SceneObjects(events, scene.Content.Objects, spells.Value, database).NotesOf(scene.Steps, scene.Content.Actors, input.FromPacket, input.ToPacket, scene.StartMs));
        notes.AddRange(SceneNotes.OfCastsBefore(events, actors, input.FromPacket, input.ToPacket, spells.Value));
        notes.AddRange(SceneNotes.OfLaterDespawns(events, scene.Steps, actors, input.FromPacket, input.ToPacket));
    }

    /// <summary>What the reader has to know about the steps which are written.</summary>
    private async Task AddNotesOfSteps(DraftedScene scene, SceneTrigger? trigger, int toPacket, bool hasEventInQuestFlags)
    {
        var (steps, events, notes) = (scene.Steps, scene.Sniff.Events, scene.Notes);
        // (the draft can cast what summons them)
        notes.AddRange(SceneNotes.OfSpawnsBefore(events, scene.Content.Actors, steps, scene.Content.Objects, spells.Value, scene.StartMs, trigger));
        notes.AddRange(SceneNotes.OfOwnStarts(events, steps, scene.Content.Actors, trigger, scene.StartMs).Select(own => own.Describe(trigger!.Id)));
        notes.AddRange(SceneNotes.OfAreaTriggers(events, steps, scene.StartMs).Select(DraftQuestion.Of));
        notes.AddRange(SceneSteering.NotesOf(events, scene.Content.Objects, steps, scene.StartMs));
        notes.AddRange(SceneNotes.OfSummons(steps));
        notes.AddRange(SceneDeaths.DescribeTimed(steps, events, scene.Actors, scene.StartMs));
        notes.AddRange(SceneNotes.OfRepeats(steps));
        foreach (var quest in steps.Where(s => s.Kind == SceneStepKind.CompleteQuest).Select(s => s.Id).Distinct().ToList())
            if (await database.GetQuestTemplate(quest) is { } template && QuestCompletions.NoteOfFlag(template, hasEventInQuestFlags) is { } flag)
                notes.Add(flag);
        if (trigger == null && SceneRoutine.Find(steps) is { } routine)
            notes.Insert(0, routine);
        notes.AddRange(SceneNotes.OfUnknownSpells(steps, trigger, spells.Value));
        notes.AddRange(SceneNotes.OfPlaces(steps, spells.Value));
        notes.AddRange(await spellTargets.Value.NotesOf([scene.Sniff], scene.Content.Casts));
        // (without its target such a spell summons nobody, and nothing of the scene happens)
        var summoning = scene.Content.Actors.Select(a => scene.Content.Objects[a]).Where(a => a is { Spawned: true, CreatedBySpell: > 0 }).Select(a => a.CreatedBySpell!.Value).Except(scene.Content.Casts);
        notes.AddRange((await spellTargets.Value.NotesOf([scene.Sniff], summoning)).Select(n => DraftQuestion.Of($"A spell summons an actor, without this the scene never happens: {n}")));
        notes.AddRange(SceneNotes.OfLateActors(events, steps, scene.Content.Objects, spells.Value).Select(DraftQuestion.Of));
        notes.AddRange(SceneNotes.OfPlayer(events, scene.Actors, scene.Input.FromPacket, toPacket, Math.Max(scene.StartMs, trigger?.TimeMs ?? 0),
            steps.Select(s => s.Hit?.Spell).OfType<uint>().ToHashSet()));
        if (spells.Value.WarningOfMissingData() is { } warning)
            notes.Insert(0, warning);
    }

    /// <summary>Leaves out what something else starts later.</summary>
    /// <param name="scene">loses the steps</param>
    /// <param name="trigger">of the scene, null = not known</param>
    /// <param name="seen">the timeline, loses them too</param>
    /// <returns>the last packet of the scene</returns>
    private static int CutAtNextStart(DraftedScene scene, SceneTrigger? trigger, List<SceneStep> seen)
    {
        if (SceneEnd.RemoveNext(scene.Steps, scene.Sniff.Events, scene.Content.Actors, trigger, scene.Input.ToPacket, scene.QuestsOfOthers) is not { } next)
            return scene.Input.ToPacket;
        seen.RemoveAll(s => s.Packet > next.Packet);
        scene.Notes.Insert(0, $"{next.What} at packet {next.Packet}, and only then {string.Join(", ", next.Actors)} acts: that is another start, so the draft ends there. " +
                              $"Draft what comes then from packet {next.Packet} on, with its own actors");
        return next.Packet - 1;
    }

    /// <summary>The other plays show that a line does not belong to what comes before it. The timeline keeps it.</summary>
    /// <returns>the last packet of the scene</returns>
    private static int CutAtLooseLine(DraftedScene scene, int toPacket)
    {
        foreach (var loose in new LooseLineFinder(scene.Sniff.Events, scene.Sniff.EventsByGuid).Find([.. scene.Steps]))
        {
            if (!loose.IsSeldom)
            {
                scene.Notes.Insert(0, DraftQuestion.Of($"{loose.Describe()}. The draft has the pause of this play"));
                continue;
            }
            var rest = LooseLineFinder.CutAt(scene.Steps, loose);
            var first = rest.Where(s => s.Packet > 0).Select(s => s.Packet).DefaultIfEmpty(loose.Line.Packet).Min();
            scene.Notes.Insert(0, DraftQuestion.Of($"{loose.Describe()}. The draft ends before it, at packet {first} of the timeline ({rest.Count} steps are left out): find out what starts them, and draft them from there"));
            return Math.Min(toPacket, first - 1);
        }
        return toPacket;
    }

    private void ShortenBarrages(DraftedScene scene, List<SceneStep> seen)
    {
        foreach (var barrage in SceneBarrage.Find(scene.Steps))
        {
            var rest = barrage.Rest.ToHashSet();
            scene.Steps.RemoveAll(rest.Contains);
            seen.RemoveAll(rest.Contains);
            scene.Notes.Insert(0, barrage.Describe(spells.Value));
        }
    }

    /// <summary>The creatures whose draft the server would never run.</summary>
    private List<string> FindServerScripts(IReadOnlyList<SniffScriptDraft> drafts, ServerScripts serverScripts)
    {
        var found = new List<string>();
        foreach (var draft in drafts)
            if (CreatureOf(draft) is { } entry && serverScripts.NameOf(entry) is { } script)
                found.Add($"{database.GetCachedCreatureTemplate(entry)?.Name} ({entry}, '{script}')");
        return found;

        static uint? CreatureOf(SniffScriptDraft draft) => draft.Arguments switch
        {
            SmartScriptDraft { ScriptType: SmartScriptType.Creature, EntryOrGuid: > 0 and var entry } => (uint)entry,
            EventAiDraft { EntryOrGuid: > 0 and var entry } => (uint)entry,
            _ => null
        };
    }

    /// <summary>A script of the server runs instead of the one of the database. (The creature which starts the scene gets a script, too.)</summary>
    private static void AddServerScripts(DraftedScene scene, SceneTrigger? trigger, ServerScripts serverScripts)
    {
        IEnumerable<uint> starter = trigger is { Entry: { } entry, IsGameObject: false } ? [entry] : [];
        foreach (var creature in scene.Steps.Select(s => s.Entry).Concat(starter).Distinct())
            if (serverScripts.NoteOf(creature) is { } note)
                scene.Notes.Insert(0, note);
    }
}
