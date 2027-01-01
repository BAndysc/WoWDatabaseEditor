using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Mcp.SniffEvents;

public sealed class CorrectedWaits
{
    public required IReadOnlyList<string> Changes { get; init; }
    [Description("Like 'score' of the verification, but with the drafts")]
    public required int? Score { get; init; }
    [Description("Arguments for the update tool, all of the list each. The times are of this one play: compare them with other plays when there are some")]
    public required IReadOnlyList<SniffScriptDraft> Drafts { get; init; }
}

/// <summary>Gives the timed lists of an existing script the waits with which it plays the scene like the sniff.</summary>
internal sealed class WaitCorrector(ISniffScriptComposer? composer, ISniffSceneReader? reader, ISniffScriptReader? creatureReader, Lazy<IDbcSpellService> spells)
{
    /// <param name="scene">of the sniff</param>
    /// <param name="scripts">which were compared</param>
    /// <param name="verification">of the one to correct</param>
    /// <returns>null = nothing to correct, or it makes the script no better</returns>
    public async Task<CorrectedWaits?> Correct(SniffScene scene, SceneScripts scripts, SceneVerification verification)
    {
        if (composer == null || reader == null || verification.Origin == ScriptOrigin.Draft)
            return null;
        var lists = new List<CorrectedList>();
        var (tried, after) = (new HashSet<string>(), verification);
        // (a list which another one starts comes later with the new waits of that one: one after the other)
        while (ListWaits.Wrong(after).FirstOrDefault(l => tried.Add(l.Script)) is { } list)
        {
            if (await composer.WithWaits(list) is not { } corrected)
                continue;
            var drafts = ScriptDrafts.Of([.. lists.Select(l => l.Draft), corrected.Draft]);
            var better = (await scene.Compare(reader, creatureReader, scripts with { Drafts = new ScriptDrafts([.. scripts.Drafts.All, .. drafts.All]) }, spells.Value))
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
            Changes = [.. lists.SelectMany(l => l.Waits.Select(w => w.IsSplit ? $"{l.Script}, the later actions of row {w.Row} come {w.After} after the others" : $"{l.Script}, row {w.Row} waits {w.After} instead of {w.Before}")
                .Concat(l.Pauses.Select(p => $"{l.Script}, row {p.Row} pauses the path for {p.After} instead of {p.Before}: it would walk on before the list ends")))], Score = after.Score, Drafts = [.. lists.Select(l => l.Draft)]
        };
    }
}
