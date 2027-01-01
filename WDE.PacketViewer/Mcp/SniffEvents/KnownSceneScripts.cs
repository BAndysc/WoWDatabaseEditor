using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>What the scripts of the database do of a scene already.</summary>
internal sealed class KnownSceneScripts(ISniffScriptUsageProvider? scriptUsage, ISniffSceneReader? sceneReader, ISniffScriptReader? creatureReader, IDbcSpellService spells, WaitCorrector waits)
{
    /// <summary>One step can be the same by chance, but no line.</summary>
    private const int MinMatched = 2;
    private const int MaxMissing = 20, MaxDifferences = 20;

    /// <summary>Tells which scripts have the actors or say the lines already.</summary>
    public async Task AddNotes(DraftedScene scene)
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
        var ofActors = acting.SelectMany(otherScripts.Of).Concat(acting.Select(entry => new SniffScriptUse(null, entry))).ToHashSet();
        if (usages.Count == texts.Count && ScriptsOfAllLines([.. usages.Select(u => u.Scripts)], ofActors) is { Count: > 0 } players)
        {
            scene.AlreadyPlayedBy = string.Join(", ", players);
            scene.Notes.Add($"All lines are said by {scene.AlreadyPlayedBy} already{(players.Count > 1 ? ", together or each on its own" : "")}");
        }
        else
            foreach (var script in usages.SelectMany(u => u.Scripts.Select(s => (Script: s, u.Text))).GroupBy(u => u.Script, u => u.Text))
                scene.Notes.Add($"{script.Key} says {(script.Count() == 1 ? $"'{script.First()}'" : $"{script.Count()} of the {texts.Count} lines")} already");
    }

    /// <param name="ofLines">the scripts which say each of the lines</param>
    /// <param name="ofActors">the scripts in which the actors do something: others can have the same text for somebody else</param>
    /// <returns>the scripts which say all the lines, each of them, or those of the actors together. Empty = there are none</returns>
    internal static IReadOnlyList<SniffScriptUse> ScriptsOfAllLines(IReadOnlyList<IReadOnlyList<SniffScriptUse>> ofLines, IReadOnlySet<SniffScriptUse> ofActors)
    {
        if (ofLines.Count == 0 || ofLines.Any(scripts => scripts.Count == 0))
            return [];
        IReadOnlyList<IReadOnlyList<SniffScriptUse>> own = [.. ofLines.Select(scripts => scripts.Where(ofActors.Contains).ToList())];
        var isSaidByOwn = own.All(scripts => scripts.Count > 0);
        var common = (isSaidByOwn ? own : ofLines).Aggregate((a, b) => [.. a.Intersect(b)]);
        return common.Count > 0 || !isSaidByOwn ? common : [.. own.SelectMany(scripts => scripts).Distinct()];
    }

    /// <summary>The script which is the most like the scene.</summary>
    /// <returns>null = there is none</returns>
    public async Task<ExistingSceneScript?> FindExisting(DraftedScene drafted)
    {
        var scene = drafted.Content;
        var scripts = new SceneScripts(null, null, ScriptDrafts.None);
        if (sceneReader == null || (await scene.Compare(sceneReader, creatureReader, scripts, spells)).FirstOrDefault() is not { } best)
            return null;
        var missing = best.Missing.Where(m => m.DoneBy == null).ToList();
        var done = scene.Steps.Count - missing.Count;
        // the lines tell which scene it is: the rest can be other steps to the same end
        var lines = scene.Steps.Count(s => s.Kind == SceneStepKind.Talk);
        var saidLines = lines - missing.Count(m => m.Kind == SceneStepKind.Talk);
        var saysAll = lines > 0 && saidLines == lines;
        if (best.Matched < MinMatched && !saysAll)
            return null;
        // (it does nothing of the scene itself: the lines are the ones of other scripts)
        var script = best.Matched > 0 ? best.Script
            : string.Join(", ", best.Missing.Select(m => m.DoneBy?.Script).OfType<string>().Distinct().Order());
        var different = best.Matched > 0 ? best.Steps.Where(s => s is { Result: VerificationResult.Differs, SeenAt: not null }).Select(s => $"{s.What}: {s.Why}").ToList() : [];
        // (what the draft replaces does not run twice)
        if (!drafted.Replaced.Contains(script) && (done * 2 >= scene.Steps.Count || saidLines >= MinMatched && saidLines * 2 > lines))
        {
            drafted.AlreadyPlayedBy = script;
            drafted.Notes.Insert(0, $"{script} does {done} of the {scene.Steps.Count} steps already{(different.Count > 0 ? $", {different.Count} of them at another time or in another way" : "")}. With the draft the scene would run twice: " +
                "change that script instead (sniff_verify_scene tells where it differs)");
        }
        return new ExistingSceneScript { Script = script, Steps = done, Score = best.Matched > 0 ? best.Score : null,
            Differences = different.Count > 0 ? [.. different.Take(MaxDifferences)] : null, Missing = missing.Take(MaxMissing).ToList(),
            CorrectedWaits = best.Matched > 0 ? await waits.Correct(scene, scripts, scene.WithTrigger(best)) : null };
    }
}
