using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>A script which has all of a scene, but at other times.</summary>
/// <param name="Script">its name</param>
/// <param name="Score">how much of the scene is right now</param>
/// <param name="Corrected">the same with the pauses of the sniff</param>
/// <param name="Changes">the pauses which are wrong</param>
public readonly record struct WrongTimes(string Script, int Score, int Corrected, IReadOnlyList<string> Changes)
{
    public override string ToString() => $"{Script} has all lines already, but not at the times of the sniff: {Score}% of the scene is right, {Corrected}% with other pauses. Open it in the script editor to correct them";
}

/// <summary>Compares the scripts which say all lines of a scene with the times of the sniff.</summary>
internal sealed class ScriptTimes(IDatabaseProvider database, IDbcSpellService spells, ISniffSceneReader? reader, ISniffScriptReader? creatureReader, WaitCorrector waits, IHitScriptsProvider? hitScripts)
{
    /// <summary>Less is hardly another play than the one of the script.</summary>
    private const int MinGain = 10;
    /// <summary>Of a script which does something else otherwise, the pauses aren't what is wrong.</summary>
    private const int MinCorrected = 60;

    /// <param name="sniffs">of the plays</param>
    /// <param name="plays">of one scene</param>
    /// <returns>null = the times are right, or not what is wrong</returns>
    public async Task<WrongTimes?> Find(IReadOnlyList<SniffEventCollector> sniffs, IReadOnlyList<SeenScene> plays)
    {
        // a single line has no pause before it which the sniff could tell
        if (reader == null || plays[0].Lines.Count < 2)
            return null;
        var scripts = new SceneScripts(null, null, ScriptDrafts.None);
        var scene = await Load(plays[0]);
        if (scene.Steps.Count == 0 || (await scene.Compare(reader, creatureReader, scripts, spells)).FirstOrDefault() is not { Origin: not ScriptOrigin.Draft } best)
            return null;
        best = scene.WithTrigger(best);
        if (await waits.Correct(scene, scripts, best) is not { Score: >= MinCorrected and var corrected } better || corrected - (best.Score ?? 0) < MinGain)
            return null;
        // the pauses can be other ones each time
        if (plays.Count > 1 && await Load(plays[1]) is { Steps.Count: > 0 } other
            && !(await ScoreOf(other, best.Script, ScriptDrafts.None) < await ScoreOf(other, best.Script, ScriptDrafts.Of(better.Drafts))))
            return null;
        return new WrongTimes(best.Script, best.Score ?? 0, corrected, better.Changes);

        Task<SniffScene> Load(SeenScene play) => SniffScene.Load(sniffs[play.Sniff], play.Actors, play.FromPacket, play.ToPacket, spells, database, hitScripts, []);

        async Task<int> ScoreOf(SniffScene play, string script, ScriptDrafts drafts) =>
            (await play.Compare(reader, creatureReader, scripts with { Drafts = drafts }, spells)).Where(r => r.Script == script).Select(r => play.WithTrigger(r).Score).FirstOrDefault() ?? 0;
    }
}
