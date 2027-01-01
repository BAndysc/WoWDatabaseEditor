using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services.IdGenerator;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Mcp.SniffEvents;

// ---- sniff_extract_candidates ------------------------------------------------------------------------

public class SniffExtractCandidatesInput
{
    [Description("The 'index' of the open sniffs in packet_documents, a list. Give all sniffs of the same content together: a path seen only in parts is joined")]
    public required List<int> DocumentIndexes { get; init; }
    /// <summary>All of them, for the description.</summary>
    internal const string KnownKinds = "addon, ambient, areaphase, barspell, combat, coverage, creaturetext, double, equipment, formation, gossip, itemspell, killcredit, loot, missingtext, model, movement, oldquest, pathscript, patrol, phase, questgiver, questspell, questtext, " +
                                       "respawn, scene, spawn, spellclick, spellplace, spelltarget, template, vehicle, vendor, visibility, wander";

    [Description("Only these kinds: " + KnownKinds + ". Omitted = all")]
    public List<string>? Kinds { get; init; }
    [Description("Only this creature/gameobject entry")]
    public uint? Entry { get; init; }
    [Description("Low, Medium or High (default Low = everything)")]
    public ExtractionConfidence MinConfidence { get; init; }
    [Description("Also report what the database has already (existing paths, scripts, spell_area, conditions of phases), to compare or replace")]
    public bool IncludeExisting { get; init; }
    [Description("Add the SQL and the numbers (path points, cast timings) to every candidate - long, use it with 'entry' or a small limit")]
    public bool Details { get; init; }
    [Description("Of the first candidate. The pages after the first one are of the same list, without what changed in the database since: begin with 0 to see that")]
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
    [Description("Input for sniff_scene_draft, which drafts the scripts of this scene")]
    public StorySceneDto? Scene { get; init; }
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
    [Description("What to know about the sniffs before anything of them is used. Omitted = nothing special")]
    public string? Warning { get; init; }
    public required List<SniffCandidateDto> Candidates { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SniffExtractCandidatesTool : McpTool<SniffExtractCandidatesInput, SniffExtractCandidatesOutput>
{
    private readonly IDocumentManager documentManager;
    private readonly SniffEventIndexService index;
    private readonly Lazy<SniffExtractionService> service;
    private readonly CandidateListings listings = new();

    public SniffExtractCandidatesTool(IDocumentManager documentManager, SniffEventIndexService index, Lazy<SniffExtractionService> service)
    {
        this.documentManager = documentManager;
        this.index = index;
        this.service = service;
    }

    /// <summary>Of a creature. (the actors of a scene are all needed for its draft)</summary>
    private const int FewGuids = 3;

    public override string Name => "sniff_extract_candidates";
    public override string Description => "Compares whole sniffs with the world database and proposes changes: " +
        "quest givers, texts and emotes of quest windows, gossip menus, what vendors sell, targets of spells which look for an entry, patrol paths, " +
        "random movement, creature addons, missing spawns, phase auras (spell_area), phases with the quest steps which switch them (phase_area and conditions, " +
        "Cataclysm and newer), drafts of combat scripts and of what creatures repeat outside of combat, and creatures which act but have no script. " +
        "Every candidate has a stable id, a confidence, the source packets and notes on what to check. " +
        "Review them and apply the good ones with sniff_apply_candidates; scripts come as drafts for the script tool of the core.";

    protected override async Task<SniffExtractCandidatesOutput> Execute(SniffExtractCandidatesInput input, CancellationToken token)
    {
        var documents = input.DocumentIndexes.Distinct().ToList();
        var compared = await SniffCandidateHelpers.Load(documentManager, index, documents, token);
        var query = new CandidateQuery(input.Kinds, input.Entry, input.IncludeExisting, input.MinConfidence);
        var window = new CandidatePage(input.Offset, input.Limit);
        var all = listings.Find(compared, query, window) ??
                  (await SniffCandidateHelpers.Extract(compared, service.Value, input.Kinds, input.Entry, input.IncludeExisting, token))
                  .Where(c => c.Confidence >= input.MinConfidence)
                  .OrderBy(c => c.Kind, StringComparer.Ordinal).ThenByDescending(c => c.Confidence).ThenBy(c => c.Entry).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();
        listings.Keep(compared, query, window, all);
        List<IReadOnlyList<SniffEvent>> sniffs = [.. compared.Select(c => c.Events)];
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
                DatabaseGuid = candidate.DatabaseGuid, SniffGuids = candidate.SniffGuids.Count > 0 ? candidate.SniffGuids.Take(input.Details || candidate.Scene != null ? SniffCandidate.MaxGuids : FewGuids).ToList() : null,
                Packets = candidate.Packets.Count > 0 ? candidate.Packets : null, PacketIn = place, Scene = StorySceneDto.Of(candidate, documents), Notes = candidate.Notes.Count > 0 ? candidate.Notes : null,
                CanApply = candidate.CreateQuery != null, Details = input.Details ? candidate.Details : null, Sql = sql,
                Drafts = input.Details && candidate.Drafts.Count > 0 ? candidate.Drafts : null
            });
        }
        return new SniffExtractCandidatesOutput
        {
            Total = all.Count,
            Warning = service.Value.WarningOf(compared),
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
    public override string Description => "Applies chosen candidates of sniff_extract_candidates to the world database, in the order of the ids, " +
        "recorded in the active editor session. Everything is computed again, so a candidate which is already in the database is reported as skipped (use " +
        "sniff_extract_candidates with includeExisting to look at it).";
    public override bool Mutating => true;

    protected override async Task<SniffApplyCandidatesOutput> Execute(SniffApplyCandidatesInput input, CancellationToken token)
    {
        if (input.Ids.Count == 0)
            throw new McpToolException("Give the ids of the candidates to apply");
        var ids = input.Ids.Distinct().ToList();
        var kinds = ids.Select(i => i.Split(':')[0]).Distinct().ToList();
        // one spawn per id is written: the candidates are found in the whole sniff, so the ids are the same as in the review
        var sniffs = await SniffCandidateHelpers.Load(documentManager, index, input.DocumentIndexes, token);
        var candidates = (await SniffCandidateHelpers.Extract(sniffs, service.Value, kinds, null, false, token))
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
                skipped.Add(new SkippedCandidate(id, candidate switch
                {
                    { Drafts: [var draft, ..] } => $"a draft: use {draft.Tool}",
                    { Scene: { } scene } => $"a scene: {ScriptTools.SniffSceneDraft} of the packets {scene.FromPacket} - {scene.ToPacket} makes its scripts",
                    _ => "only a finding, there is nothing to write"
                }));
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
    public static async Task<List<SniffEventCollector>> Load(IDocumentManager documentManager, SniffEventIndexService index, List<int> documentIndexes, CancellationToken token)
    {
        if (documentIndexes.Count == 0)
            throw new McpToolException("Give at least one packet document index");
        var sniffs = new List<SniffEventCollector>();
        foreach (var documentIndex in documentIndexes.Distinct())
            sniffs.Add(await SniffQueryHelpers.Load(documentManager, index, documentIndex, token));
        return sniffs;
    }

    public static Task<List<SniffCandidate>> Extract(IReadOnlyList<SniffEventCollector> sniffs, SniffExtractionService service, List<string>? kinds, uint? entry,
        bool includeExisting, CancellationToken token)
    {
        if (kinds is { Count: 0 })
            kinds = null;
        if (kinds?.FirstOrDefault(k => !service.Extractors.Any(e => string.Equals(e.Kind, k, StringComparison.OrdinalIgnoreCase))) is { } unknown)
            throw new McpToolException($"Unknown kind '{unknown}'. Kinds: " + string.Join("; ", service.Extractors.Select(e => $"{e.Kind} - {e.Description}")));
        return Task.Run(() => service.Extract(sniffs, kinds, entry, includeExisting, token), token);
    }
}
