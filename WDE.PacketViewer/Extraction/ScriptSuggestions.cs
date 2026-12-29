using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using WDE.Common;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction;

/// <summary>The scripts of creatures as suggestions for people: one for each creature, also for the ones whose scripts do something in another way than the sniffs.</summary>
[AutoRegister]
[SingleInstance]
public class ScriptSuggestions(CreatureDrafter drafter, ScriptToolClient client)
{
    /// <summary>The creature has no script yet.</summary>
    public const string NewScript = "script";
    /// <summary>It has one, which can be made better.</summary>
    public const string Correction = "scriptfix";

    /// <summary>The kind of the suggestion which the candidate belongs to.</summary>
    public static string KindOf(SniffCandidate candidate) => CreatureDrafter.Kinds.Contains(candidate.Kind) ? NewScript : candidate.Kind;

    /// <param name="sniffs">the events</param>
    /// <param name="candidates">of all kinds. Those which are only a part of a script are replaced</param>
    /// <param name="token">cancels it</param>
    public async Task<List<SniffCandidate>> Join(IReadOnlyList<SniffEventCollector> sniffs, IReadOnlyList<SniffCandidate> candidates, CancellationToken token)
    {
        if (!drafter.IsSupported)
            return [.. candidates];
        // the ones without a draft stay: their notes tell what was seen
        var result = candidates.Where(c => c.Drafts.Count == 0 || !CreatureDrafter.Kinds.Contains(c.Kind)).ToList();
        var drafts = await drafter.Draft(sniffs, new CreatureDraftRequest(null), token);
        foreach (var creature in drafts.Creatures.Where(c => !c.HasServerScript))
            result.Add(await Suggest(creature));
        return result;
    }

    private async Task<SniffCandidate> Suggest(CreatureDraft creature)
    {
        var drafts = creature.Drafts ?? [];
        // the old values under the new ones
        List<string> summary = creature.Changes.Count > 0 ? [.. creature.Changes.Select(c => c.Replace(CreatureDraft.Before, "\nBefore: ").Replace(CreatureDraft.Because, "\nWhy: "))] : WhatIsWrong(creature.Verification);
        var title = creature.ShortChanges.Count > 0 ? creature.ShortChanges : summary;
        var before = client.CanMakeSql(drafts) ? await client.ScriptsOf(drafts) : null;
        return new SniffCandidate
        {
            Id = $"script:{creature.Entry}", Kind = creature.Existing == ScriptOrigin.None ? NewScript : Correction, Entry = creature.Entry,
            Title = $"{creature.Name} ({creature.Entry}): {string.Join("; ", title)}", Confidence = creature.Confidence,
            SniffGuids = [.. creature.SniffGuids], Packets = [.. creature.Packets], Notes = [.. (creature.OpenQuestions ?? []).Select(DraftQuestion.Of), .. creature.Notes],
            Summary = summary, Drafts = drafts, HasWholeScripts = true,
            CreateQuery = before == null ? null : isExecuted => MakeSql(creature, drafts, isExecuted ? before : null)
        };
    }

    /// <returns>null = it has no drafts, or no tool makes SQL of them</returns>
    public async Task<string?> SqlOfDrafts(SniffCandidate candidate)
    {
        if (!client.CanMakeSql(candidate.Drafts))
            return null;
        try
        {
            return await client.SqlOf(candidate.Drafts);
        }
        catch (McpToolException e)
        {
            LOG.LogWarning(e, "No SQL for the drafts of {candidate}", candidate.Id);
            return null;
        }
    }

    private static List<string> WhatIsWrong(CreatureVerification verification) =>
        [.. verification.OnlyProblems().Checks.Select(c => $"{c.What}: {c.Why}"), .. verification.Missing.Select(m => $"Missing: {m.What}")];

    /// <param name="creature">whose script it is</param>
    /// <param name="drafts">of the whole script</param>
    /// <param name="before">the script which the drafts were made from, null = it does not matter</param>
    private async Task<IQuery?> MakeSql(CreatureDraft creature, IReadOnlyList<SniffScriptDraft> drafts, string? before)
    {
        if (before != null && await client.ScriptsOf(drafts) != before)
            throw new McpToolException($"The script of {creature.Name} ({creature.Entry}) was changed in the meantime, and this would replace it. Compare the sniff again first.");
        return Queries.Raw(DataDatabaseType.World, await client.SqlOf(drafts));
    }
}
