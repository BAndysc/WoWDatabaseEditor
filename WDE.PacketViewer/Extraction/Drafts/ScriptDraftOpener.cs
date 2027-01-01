using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Opens the script editor of the core with a draft added to what the script has already, or instead of it when the draft has that, too. Nothing is saved, and
/// one undo takes the draft away.</summary>
/// <param name="Sql">of what is no script: new texts. Empty = nothing</param>
/// <param name="Notes">what the reader of the draft has to know, the most important ones first</param>
public readonly record struct OpenedDraft(string Sql, IReadOnlyList<string> Notes);

/// <summary>What the user wants although something speaks against the draft.</summary>
public enum DraftChoice
{
    Nothing,
    /// <summary>The scripts as they are in the database, to change them by hand.</summary>
    ExistingScripts,
    /// <summary>Only the lists of them whose waits are wrong, with the waits of the sniff.</summary>
    CorrectedScripts,
    DraftAnyway
}

/// <param name="Why">the draft must not be used as it is</param>
/// <param name="HasScripts">there are scripts to open instead</param>
/// <param name="Corrections">what is another wait in the script which plays the scene already, empty = nothing</param>
public readonly record struct DraftObjection(string Why, bool HasScripts, IReadOnlyList<string> Corrections);

[UniqueProvider]
public interface IScriptDraftOpener
{
    bool CanOpen(SniffCandidate candidate);
    /// <param name="candidate">a candidate with a draft or a scene</param>
    /// <param name="documentIndex">the document with the sniff of the scene</param>
    /// <param name="ask">what to do when something speaks against the draft, e.g. a script plays the scene already</param>
    /// <exception cref="McpToolException">the editor did not take the draft</exception>
    /// <returns>null = the user wants nothing</returns>
    Task<OpenedDraft?> Open(SniffCandidate candidate, int documentIndex, Func<DraftObjection, Task<DraftChoice>> ask);
}

[AutoRegister]
[SingleInstance]
public class ScriptDraftOpener : IScriptDraftOpener
{
    // (a script can ask something while it loads, e.g. whether to merge its timed list)
    private static readonly TimeSpan LoadingPatience = TimeSpan.FromMinutes(2), LoadingCheck = TimeSpan.FromMilliseconds(50);

    private sealed record SceneRequest(int DocumentIndex, int FromPacket, int ToPacket, IReadOnlyList<string> Actors, bool DraftsAnyway);
    private sealed record SceneAnswer(IReadOnlyList<ToolCall> Drafts, string? DoNotApply, IReadOnlyList<string>? OpenQuestions, IReadOnlyList<string>? Notes, ExistingScript? Existing);
    private sealed record ExistingScript(string Script, IReadOnlyList<MissingStep>? Missing, CorrectedLists? CorrectedWaits);
    private sealed record CorrectedLists(IReadOnlyList<string> Changes, IReadOnlyList<ToolCall> Drafts);
    private readonly record struct MissingStep(string What);
    private readonly record struct ToolCall(string Tool, JsonObject Arguments);
    private readonly record struct ChangeAnswer(string? Sql);

    private readonly IMcpToolCaller tools;
    private readonly ScriptToolClient client;
    private readonly IDocumentManager documentManager;

    public ScriptDraftOpener(IMcpToolCaller tools, ScriptToolClient client, IDocumentManager documentManager)
    {
        this.tools = tools;
        this.client = client;
        this.documentManager = documentManager;
    }

    public bool CanOpen(SniffCandidate candidate) => candidate.Scene != null ? tools.Has(ScriptTools.SniffSceneDraft)
        : candidate.Drafts.Count > 0 && candidate.Drafts.All(draft => tools.Has(ScriptTools.IsUpdate(draft.Tool) ? ScriptTools.OpenOf(draft.Tool) : draft.Tool));

    public async Task<OpenedDraft?> Open(SniffCandidate candidate, int documentIndex, Func<DraftObjection, Task<DraftChoice>> ask)
    {
        var drafts = candidate.Drafts.Select(draft => new ToolCall(draft.Tool, draft.ToJson())).ToList();
        var notes = new List<string>();
        if (candidate.Scene is { } scene)
        {
            var answer = DraftJson.Read<SceneAnswer>(await tools.Call(ScriptTools.SniffSceneDraft, new SceneRequest(documentIndex, scene.FromPacket, scene.ToPacket, scene.Actors, DraftsAnyway: true)));
            drafts.AddRange(answer.Drafts);
            if (answer.DoNotApply is { } why)
            {
                var existing = await ExistingOf(drafts);
                var corrected = answer.Existing?.CorrectedWaits ?? new CorrectedLists([], []);
                var choice = await ask(new DraftObjection(why, existing.Count > 0, corrected.Changes));
                switch (choice)
                {
                    case DraftChoice.Nothing:
                        return null;
                    case DraftChoice.ExistingScripts or DraftChoice.CorrectedScripts:
                        if (choice == DraftChoice.CorrectedScripts)
                            // only these: the script which calls a list can have it merged into itself, then two documents would write the same rows
                            foreach (var (tool, list) in corrected.Drafts)
                                await Open(tool, list, true);
                        else
                            foreach (var (tool, script) in existing)
                                await OpenEditor(tool, script);
                        var told = choice == DraftChoice.CorrectedScripts ? "Corrected with the times of the sniff, not saved yet" : "Another time in the sniff";
                        return new OpenedDraft("", [.. corrected.Changes.Select(change => $"{told}: {change}"), .. answer.Existing is { Missing: { Count: > 0 } missing } known ? missing.Select(step => $"In the sniff, but not in {known.Script}: {step.What}") : [], .. answer.Notes ?? []]);
                }
                notes.Add(DraftQuestion.Of(why));
            }
            notes.AddRange((answer.OpenQuestions ?? []).Select(DraftQuestion.Of));
            notes.AddRange(answer.Notes ?? []);
        }
        var sql = new StringBuilder();
        foreach (var (tool, arguments) in drafts)
        {
            if (ScriptTools.IsUpdate(tool))
                // the AI scripts of a scene have the events which are there already
                await Open(tool, arguments, candidate.HasWholeScripts || candidate.Scene != null && tool != ScriptTools.DbScriptUpdate);
            else // without 'execute' it only answers with the SQL
                sql.AppendLine(DraftJson.Read<ChangeAnswer>(await tools.Call(tool, arguments)).Sql?.Trim());
        }
        return new OpenedDraft(sql.ToString(), notes);
    }

    /// <summary>The scripts of the drafts which the database has.</summary>
    private async Task<List<ToolCall>> ExistingOf(IEnumerable<ToolCall> drafts)
    {
        var existing = new List<ToolCall>();
        foreach (var (tool, arguments) in drafts.Where(d => ScriptTools.IsUpdate(d.Tool)))
            if (ScriptToolClient.WithoutScript(arguments) is var script && await client.HasScript(tool, script))
                existing.Add(new ToolCall(tool, script));
        return existing;
    }

    private async Task Open(string tool, JsonObject arguments, bool isMerged)
    {
        var script = ScriptToolClient.WithoutScript(arguments);
        await OpenEditor(tool, script);
        if (!isMerged)
            AddTo(await client.LinesOf(tool, script), arguments);
        await tools.Call(tool, arguments);
    }

    private async Task OpenEditor(string tool, JsonObject script)
    {
        await tools.Call(ScriptTools.OpenOf(tool), script);
        // the document becomes active, its script comes later
        for (var start = Environment.TickCount64; documentManager.ActiveDocument is not ISolutionItemDocument { IsLoading: false };)
        {
            if (Environment.TickCount64 - start > LoadingPatience.TotalMilliseconds)
                throw new McpToolException("The script takes too long to load, try again when it is there.");
            await Task.Delay(LoadingCheck);
        }
    }

    /// <summary>The draft goes after what is there: an update replaces the whole script.</summary>
    public static void AddTo(JsonArray? existing, JsonObject draft)
    {
        var lines = ScriptToolClient.LinesOf(draft)!;
        for (int i = 0; i < (existing?.Count ?? 0); ++i)
            lines.Insert(i, existing![i]?.DeepClone());
    }
}
