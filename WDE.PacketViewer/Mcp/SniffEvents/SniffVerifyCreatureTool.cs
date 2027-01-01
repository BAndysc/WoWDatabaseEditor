using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Mcp.SniffEvents;

public sealed class ScriptDraftInput
{
    [Description("The tool it is for: eventai_update, dbscript_update, smart_script_update or table_change")]
    public required string Tool { get; init; }
    [Description("The arguments for this tool")]
    public required JsonElement Arguments { get; init; }

    public static ScriptDrafts Read(IReadOnlyList<ScriptDraftInput>? drafts) => drafts is { Count: > 0 } ? new ScriptDrafts([.. drafts.Select(d => new ToolCall(d.Tool, d.Arguments))]) : ScriptDrafts.None;
}

public class SniffVerifyCreatureInput
{
    [Description("The 'index' of the open sniffs in packet_documents, a list. More sniffs with the creature = more fights to compare with")]
    public required List<int> DocumentIndexes { get; init; }
    [Description("Creature entries to check, with all details. Omitted = all creatures which fought, spoke or died in the sniffs, only with what is wrong, the worst first")]
    public List<uint>? Entries { get; init; }
    [Description("Check the script of this spawn instead of the one of the entry (with exactly one entry)")]
    public uint? SpawnGuid { get; init; }
    [Description("Scripts which are not saved yet, checked instead of the ones in the editor: the 'drafts' of sniff_extract_candidates, or your changed version of them")]
    public List<ScriptDraftInput>? Drafts { get; init; }
    [Description("Scripts as SQL (INSERT, UPDATE and DELETE of the script, text and path tables), e.g. your whole finished file: compared instead of the ones in the editor. Nothing is run")]
    public string? Sql { get; init; }
    [Description("Without entries: also the creatures without a script")]
    public bool IncludeWithoutScript { get; init; }
    [Description("Without entries: max creatures to return (default 30)")]
    public int Limit { get; init; } = 30;
}

public sealed class VerifiedCreatureDto
{
    public required uint Entry { get; init; }
    public string? Name { get; init; }
    public required CreatureVerification Verification { get; init; }
    [Description("With entries: the scripts which start by a quest, a gossip option, a spell, a spawn..., compared at every place of the sniffs where that happened. Omitted = there are none")]
    public PlayedScripts? Scenes { get; init; }
}

public sealed class SniffVerifyCreatureOutput
{
    [Description("What the script editor finds wrong in the drafts: a reference which does not exist, a missing parameter, an argument which the update tool refuses, and texts whose type, sound or emote is another one in the sniff. The score does not count them. Omitted = nothing")]
    public IReadOnlyList<DraftProblem>? DraftProblems { get; init; }
    [Description("How many creatures were checked")]
    public required int Checked { get; init; }
    [Description("In how many of them something is wrong or missing")]
    public required int WithProblems { get; init; }
    [Description("What makes all results less reliable. Omitted = nothing")]
    public string? Warning { get; init; }
    [Description("What of the SQL was not read. Omitted = nothing, or no SQL was given")]
    public IReadOnlyList<string>? SqlNotes { get; init; }
    [Description("The entries which could not be checked, and why. Omitted = none")]
    public IReadOnlyList<string>? Skipped { get; init; }
    public required IReadOnlyList<VerifiedCreatureDto> Creatures { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SniffVerifyCreatureTool : McpTool<SniffVerifyCreatureInput, SniffVerifyCreatureOutput>
{
    private readonly ICachedDatabaseProvider database;
    private readonly IDocumentManager documentManager;
    private readonly SniffEventIndexService index;
    private readonly Lazy<IDbcSpellService> spells;
    private readonly EmoteNames emotes;
    private readonly Lazy<SpellTargetCheck> spellTargets;
    private readonly ISniffScriptReader? reader;
    private readonly ISniffSceneReader? sceneReader;
    private readonly IMcpToolCaller tools;
    private readonly ISniffScriptUsageProvider? scriptUsage;
    private readonly ICurrentCoreVersion core;
    private readonly IHitScriptsProvider? hitScripts;
    private readonly SqlDrafts sqlDrafts;

    public SniffVerifyCreatureTool(ICachedDatabaseProvider database, IDocumentManager documentManager, SniffEventIndexService index,
        Lazy<IDbcSpellService> spells, EmoteNames emotes, Lazy<SpellTargetCheck> spellTargets, IEnumerable<ISniffScriptReader> readers, IEnumerable<ISniffSceneReader> sceneReaders,
        IEnumerable<ISniffScriptUsageProvider> scriptUsage, IMcpToolCaller tools, ICurrentCoreVersion core, IEnumerable<IHitScriptsProvider> hitScripts, SqlDrafts sqlDrafts)
    {
        this.sqlDrafts = sqlDrafts;
        this.hitScripts = hitScripts.FirstOrDefault();
        this.core = core;
        this.tools = tools;
        this.scriptUsage = scriptUsage.FirstOrDefault();
        this.database = database;
        this.documentManager = documentManager;
        this.index = index;
        this.spells = spells;
        this.emotes = emotes;
        this.spellTargets = spellTargets;
        reader = readers.FirstOrDefault();
        sceneReader = sceneReaders.FirstOrDefault();
    }

    public override string Name => "sniff_verify_creature";
    public override string Description => "Checks the scripts of creatures (SmartScript, or EventAI and spell lists) against what the creatures did in the " +
        "sniffs: which spells they cast in fights and when, on whom, at which health, what they say at the beginning of a fight and when they die, " +
        "running for help, and what they repeat outside of combat. Every part of the script is Confirmed, " +
        "Plausible (nothing is against it, but it was seen too few times to tell that it is right), " +
        "Differs (with the reason and the times which were seen), NotSeen (it had to happen but never did) or CantTell (the sniff has no occasion for it); " +
        "'missing' is what the sniff shows and the script lacks. Use it after sniff_extract_candidates to check a draft, or your finished SQL (sql), before saving it, " +
        "to find mistakes in existing scripts, and again after each fix until nothing is wrong. A sniff has few and short fights: " +
        "prefer times which hold for all fights over the exact ones of a single fight, and look at the packets with sniff_events when in doubt. " +
        "Drafts are checked by the script editor of the core, too (draftProblems).";

    protected override async Task<SniffVerifyCreatureOutput> Execute(SniffVerifyCreatureInput input, CancellationToken token)
    {
        if (reader == null)
            throw new McpToolException("No script system for this core");
        if (input.DocumentIndexes.Count == 0)
            throw new McpToolException("Give at least one packet document index");
        var entries = input.Entries is { Count: > 0 } ? input.Entries.Distinct().ToList() : null;
        if (input.SpawnGuid.HasValue && entries is not { Count: 1 })
            throw new McpToolException("spawnGuid needs exactly one entry, the one of the spawn");

        var documents = new List<SniffDocument>();
        foreach (var document in input.DocumentIndexes.Distinct())
            documents.Add(new SniffDocument(document, await SniffQueryHelpers.Load(documentManager, index, document, token)));
        List<SniffEventCollector> sniffs = [.. documents.Select(d => d.Sniff)];
        await database.WaitForCache();
        var checker = await CreatureChecker.Create(sniffs, entries is [var single] ? single : null, database, spells.Value, emotes, reader, scriptUsage, core, token);
        var skipped = new List<string>();
        if (entries != null)
        {
            skipped.AddRange(entries.Where(e => !checker.WasSeen(e)).Select(e => $"The creature {e} is not in the sniffs"));
            skipped.AddRange(entries.Where(e => checker.WasSeen(e) && database.GetCachedCreatureTemplate(e) == null).Select(e => $"The database has no creature {e}"));
            if (skipped.Count == entries.Count)
                throw new McpToolException(string.Join("; ", skipped));
        }

        var given = ScriptDraftInput.Read(input.Drafts);
        var (drafts, sqlNotes) = await sqlDrafts.Join(input.Sql, given, token);
        // the scripts of a spawn have no scenes of their own
        var plays = entries != null && input.SpawnGuid == null && sceneReader != null ? new ScriptPlays(sceneReader, reader, database, spells.Value, hitScripts) : null;
        var creatures = new List<VerifiedCreatureDto>();
        foreach (var entry in entries ?? checker.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (database.GetCachedCreatureTemplate(entry) is not { } template || !checker.WasSeen(entry) && entries != null)
                continue;
            var script = await checker.Read(entry, input.SpawnGuid, drafts);
            if (entries == null && !input.IncludeWithoutScript && script.IsEmpty)
                continue;
            if (entries != null)
                script.Notes.AddRange(await spellTargets.Value.NotesOf(sniffs, script.AllCasts));
            var scenes = plays == null ? null : await plays.Verify(entry, documents, drafts, token);
            var verification = checker.Verify(entry, script);
            if (entries != null && input.SpawnGuid == null)
                verification = await SpawnScripts.Explain(database, checker, entry, verification);
            // the score is about the fights and the timers
            if (scenes?.DescribeWrong() is { } wrongScenes)
                verification = verification with { Notes = [wrongScenes, .. verification.Notes] };
            creatures.Add(new VerifiedCreatureDto { Entry = entry, Name = template.Name, Verification = verification, Scenes = scenes });
        }

        var wrong = creatures.Where(c => c.Verification.HasProblems || c.Scenes?.DescribeWrong() != null).ToList();
        List<DraftProblem> problems = [.. await DraftValidator.Validate(tools, given, token), .. DraftedTexts.Check(drafts, documents.SelectMany(d => d.Sniff.Events))];
        return new SniffVerifyCreatureOutput
        {
            DraftProblems = problems.Count > 0 ? problems : null, Skipped = skipped.Count > 0 ? skipped : null,
            SqlNotes = sqlNotes.Count > 0 ? sqlNotes : null, Warning = spells.Value.WarningOfMissingData(), Checked = creatures.Count, WithProblems = wrong.Count,
            Creatures = entries != null ? creatures : wrong.OrderBy(c => c.Verification.Score).ThenBy(c => c.Entry).Take(input.Limit)
                .Select(c => new VerifiedCreatureDto { Entry = c.Entry, Name = c.Name, Verification = c.Verification.OnlyProblems() }).ToList()
        };
    }
}
