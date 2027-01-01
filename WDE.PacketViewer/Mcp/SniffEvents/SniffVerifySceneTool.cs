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
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Mcp.SniffEvents;

public sealed class DbScriptInput
{
    public required DbScriptTable Type { get; init; }
    public required long Id { get; init; }
}

public sealed class SmartScriptEventInput
{
    [Description("Negative = the guid of a spawn")]
    public required long EntryOrGuid { get; init; }
    public SmartScriptType ScriptType { get; init; } = SmartScriptType.Creature;
    [Description("Index in 'events' of smart_script_get, from 0. Omitted = each of them is compared, the best one is returned")]
    public int? Event { get; init; }
}

public class SniffVerifySceneInput
{
    [Description("Index of the packet viewer document (packet_documents)")]
    public required int DocumentIndex { get; init; }
    [Description("First packet of the scene")]
    public required int FromPacket { get; init; }
    [Description("Last packet of the scene")]
    public required int ToPacket { get; init; }
    [Description("The actors, the same as in sniff_scene_draft: the first one is the main actor")]
    public required List<string> Actors { get; init; }
    [Description("CMaNGOS: the script to compare. Omitted = the drafts, or the scripts with the lines of the scene and the ones which the main actor starts")]
    public DbScriptInput? DbScript { get; init; }
    [Description("Cores with SmartScript: the script to compare. Omitted = the script of the main actor, in the drafts or in the editor")]
    public SmartScriptEventInput? SmartScript { get; init; }
    [Description("Scripts which are not saved yet, they come before the ones of the editor: the 'drafts' of sniff_scene_draft, or your changed version of them")]
    public List<ScriptDraftInput>? Drafts { get; init; }
    [Description("True = without the steps which are right, for a short answer")]
    public bool OnlyProblems { get; init; }
}

public sealed class OtherSceneScript
{
    public required string Script { get; init; }
    public required int? Score { get; init; }
}

public sealed class CorrectedWaits
{
    public required IReadOnlyList<string> Changes { get; init; }
    [Description("Like 'score' of the verification, but with the drafts")]
    public required int? Score { get; init; }
    [Description("Arguments for the update tool, all of the list each. The times are of this one play: compare them with other plays when there are some")]
    public required IReadOnlyList<SniffScriptDraft> Drafts { get; init; }
}

public sealed class SniffVerifySceneOutput
{
    [Description("What the script editor finds wrong in the drafts: a reference which does not exist, a missing parameter, an argument which the update tool refuses, and texts whose type, sound or emote is another one in the sniff. The score does not count them. Omitted = nothing")]
    public IReadOnlyList<DraftProblem>? DraftProblems { get; init; }
    [Description("The script which is the most like the scene. Omitted = there is no script to compare")]
    public SceneVerification? Verification { get; init; }
    [Description("The timed lists of the script with the waits of the sniff, when only that makes it more like the scene. Other things which differ are not changed. Omitted = no wait is wrong, or the script is a draft")]
    public CorrectedWaits? CorrectedWaits { get; init; }
    [Description("Other scripts which were compared, too")]
    public IReadOnlyList<OtherSceneScript>? Others { get; init; }
    public required IReadOnlyList<string> Notes { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SniffVerifySceneTool : McpTool<SniffVerifySceneInput, SniffVerifySceneOutput>
{
    private const int MaxOthers = 5;

    private readonly ICachedDatabaseProvider database;
    private readonly IDocumentManager documentManager;
    private readonly SniffEventIndexService index;
    private readonly Lazy<IDbcSpellService> spells;
    private readonly Lazy<SpellTargetCheck> spellTargets;
    private readonly ISniffSceneReader? reader;
    private readonly ISniffScriptReader? creatureReader;
    private readonly ISniffScriptComposer? composer;
    private readonly IMcpToolCaller tools;

    public SniffVerifySceneTool(ICachedDatabaseProvider database, IDocumentManager documentManager, SniffEventIndexService index, Lazy<IDbcSpellService> spells,
        Lazy<SpellTargetCheck> spellTargets, IEnumerable<ISniffSceneReader> readers, IEnumerable<ISniffScriptReader> creatureReaders, IEnumerable<ISniffScriptComposer> composers, IMcpToolCaller tools)
    {
        this.tools = tools;
        this.database = database;
        this.documentManager = documentManager;
        this.index = index;
        this.spells = spells;
        this.spellTargets = spellTargets;
        reader = readers.FirstOrDefault();
        creatureReader = creatureReaders.FirstOrDefault();
        composer = composers.FirstOrDefault();
    }

    public override string Name => "sniff_verify_scene";
    public override string Description => "Checks a scripted scene (a dbscript with its relays, " +
        "or an event of a SmartScript with its timed lists and the scripts it starts by data or by summoning) against a scene of the sniff: " +
        "a packet range and its actors. The steps are paired, and each step of the script is Confirmed, Differs (another time, place, run or walk, facing), " +
        "NotSeen or CantTell; 'missing' is what happened in the sniff and the script does not do. " +
        "Times are compared after the starts of both are laid over each other, and a wrong pause is reported only at the step after it. " +
        "Use it after sniff_scene_draft to check a draft or your changed version of it, and to find out how an existing script differs from the sniff: " +
        "'correctedWaits' has its timed lists with the waits of the sniff then.";

    protected override async Task<SniffVerifySceneOutput> Execute(SniffVerifySceneInput input, CancellationToken token)
    {
        if (reader == null)
            throw new McpToolException("No script system for this core");
        var sniff = await SniffQueryHelpers.Load(documentManager, index, input.DocumentIndex, token);
        var notes = new List<string>();
        var scene = await SniffScene.Load(sniff, input.Actors, input.FromPacket, input.ToPacket, spells.Value, database, notes);
        if (scene.Steps.Count == 0)
            throw new McpToolException("The actors do nothing in this packet range");
        AddLinesOfOtherPlays(input, sniff, scene);

        var drafts = ScriptDraftInput.Read(input.Drafts);
        List<DraftProblem> problems = [.. await DraftValidator.Validate(tools, drafts, token), .. DraftedTexts.Check(drafts, sniff.Events)];
        var scripts = new SceneScripts(input.DbScript is { } db ? new DbScriptReference(db.Type, db.Id) : null,
            input.SmartScript is { } smart ? new SmartSceneReference(smart.EntryOrGuid, smart.ScriptType, smart.Event) : null, drafts);
        var results = (await scene.Compare(reader, creatureReader, scripts, spells.Value)).ToList();
        // a script which was only found by one of its lines
        if (input.DbScript == null && input.SmartScript == null && results.All(r => r.Origin != ScriptOrigin.Draft))
            results.RemoveAll(r => r.Matched == 0);
        if (results.Count == 0)
            notes.Add(drafts.All.Count > 0
                ? "The drafts have no step which can be compared: nothing in them is done by an actor. " +
                    "Check the source, the target and the buddy of each row, also of the ones which start another script"
                : await DescribeOtherScripts(scene) ?? "No script was found: draft one with sniff_scene_draft, or give the script");
        else
        {
            results[0] = scene.WithTrigger(results[0]);
            if (results[0].Trigger == null)
                notes.Add($"What starts {results[0].Script} is not known, or nothing which a sniff shows: the score is only about its steps. Check on your own that something starts it");
            notes.AddRange(scene.NotSummoned(results, spells.Value));
            notes.AddRange(await spellTargets.Value.NotesOf([sniff], scene.Casts));
        }
        return new SniffVerifySceneOutput
        {
            DraftProblems = problems.Count > 0 ? problems : null,
            Verification = input.OnlyProblems ? results.FirstOrDefault()?.OnlyProblems() : results.FirstOrDefault(),
            CorrectedWaits = results.Count > 0 ? await CorrectWaits(scene, scripts, results[0]) : null,
            Others = results.Count > 1 ? results.Skip(1).Take(MaxOthers).Select(r => new OtherSceneScript { Script = r.Script, Score = r.Score }).ToList()
            : null, Notes = notes
        };
    }

    /// <returns>null = nothing to correct, or it makes the script no better</returns>
    private async Task<CorrectedWaits?> CorrectWaits(SniffScene scene, SceneScripts scripts, SceneVerification verification)
    {
        if (composer == null || verification.Origin == ScriptOrigin.Draft)
            return null;
        var lists = new List<CorrectedList>();
        var (tried, after) = (new HashSet<long>(), verification);
        // (a list which another one starts comes later with the new waits of that one: one after the other)
        while (ListWaits.Wrong(after).FirstOrDefault(l => tried.Add(l.Id)) is { } list)
        {
            if (await composer.WithWaits(list) is not { } corrected)
                continue;
            var drafts = ScriptDrafts.Of([.. lists.Select(l => l.Draft), corrected.Draft]);
            var better = (await scene.Compare(reader!, creatureReader, scripts with { Drafts = new ScriptDrafts([.. scripts.Drafts.All, .. drafts.All]) }, spells.Value))
                .Where(r => r.Script == verification.Script).Select(scene.WithTrigger).FirstOrDefault();
            if (better == null || !(better.Score > after.Score))
                continue;
            lists.Add(corrected);
            after = better;
        }
        // (a script which has hardly anything of the scene is another one: its waits only fit by chance)
        if (lists.Count == 0 || after.IsMostlyWrong)
            return null;
        return new CorrectedWaits
        {
            Changes = [.. lists.SelectMany(l => l.Waits.Select(w => $"List {l.Id}, event {w.Row} waits {w.After} instead of {w.Before}")
                .Concat(l.Pauses.Select(p => $"List {l.Id}, event {p.Row} pauses the path for {p.After} instead of {p.Before}: it would walk on before the list ends")))], Score = after.Score, Drafts = [.. lists.Select(l => l.Draft)]
        };
    }

    /// <summary>E.g. one which only follows another actor.</summary>
    /// <returns>null = no actor has a script</returns>
    private async Task<string?> DescribeOtherScripts(SniffScene scene)
    {
        var scripted = new List<string>();
        foreach (var entry in scene.Actors.Select(a => scene.Objects[a]).Where(a => a.IsCreature).Select(a => a.Entry).Distinct())
            if (await database.GetCreatureTemplate(entry) is { } template && (template.AIName, template.ScriptName) is not ("" or null, "" or null))
                scripted.Add($"{template.Name} ({entry})");
        return scripted.Count == 0 ? null
            : $"No script does what the actors do in this packet range. But the database has a script for {scripted.First(ShownItems.InNote)}: " +
              "it can wait for another moment, or let the creature follow somebody. Add who starts the scene to the actors, and read the script before you write another one";
    }

    /// <summary>A random line is another one in other plays, and one play can have lines which the player did not hear.</summary>
    private static void AddLinesOfOtherPlays(SniffVerifySceneInput input, SniffEventCollector sniff, SniffScene scene)
    {
        var events = SceneBuilder.SceneOf(sniff.Events, scene.Actors[0], input.FromPacket, input.ToPacket);
        if (events.Count == 0)
            return;
        var entries = scene.Actors.Select(a => scene.Objects[a].Entry).ToHashSet();
        var plays = SceneBuilder.FindPlays(events, sniff.Events, scene.Actors[0]);
        SceneBuilder.RemoveOtherQuests(plays, events, sniff.Events);
        foreach (var play in plays)
            SceneBuilder.AddUnheardLines(scene.Steps, scene.StartMs, play, sniff.Events, entries, scene.MainEntry, scene.Places);
    }
}
