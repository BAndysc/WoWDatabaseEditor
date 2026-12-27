using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The broadcast texts of the lines of a scene.</summary>
public sealed class SceneBroadcastTexts
{
    private readonly Dictionary<string, IBroadcastText> texts;

    private SceneBroadcastTexts(Dictionary<string, IBroadcastText> texts) => this.texts = texts;

    /// <returns>null = broadcast_text does not have the line</returns>
    public IBroadcastText? Of(string line) => texts.GetValueOrDefault(line);

    /// <summary>A line like 'For the Horde!' has many ids: the lines of a scene were made together, so their ids are close.</summary>
    public static async Task<SceneBroadcastTexts> Find(IDatabaseProvider database, IEnumerable<SceneStep> steps)
    {
        var found = new Dictionary<string, IReadOnlyList<IBroadcastText>>();
        foreach (var text in steps.Where(s => s.Kind == SceneStepKind.Talk).SelectMany(s => s.Texts))
            if (text.Length > 0 && !found.ContainsKey(text) && await database.GetBroadcastTextsByTextAsync(text) is { Count: > 0 } known)
                found[text] = known;

        return new SceneBroadcastTexts(found.ToDictionary(f => f.Key, f => f.Value.Count == 1 ? f.Value[0] : f.Value.MinBy(text =>
            found.Where(other => other.Key != f.Key).Sum(other => other.Value.Min(t => Math.Abs((long)t.Id - text.Id))))!));
    }
}
