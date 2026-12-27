using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The broadcast texts of the lines of a scene.</summary>
public static class SceneBroadcastTexts
{
    /// <summary>A line like 'For the Horde!' has many ids: the lines of a scene were made together, so their ids are close.</summary>
    public static async Task<Dictionary<string, IBroadcastText>> Find(IDatabaseProvider database, IEnumerable<SceneStep> steps)
    {
        var found = new Dictionary<string, IReadOnlyList<IBroadcastText>>();
        foreach (var text in steps.Where(s => s.Kind == SceneStepKind.Talk).SelectMany(s => (s.OtherTexts ?? new()).Prepend(s.Text ?? "")))
            if (text.Length > 0 && !found.ContainsKey(text) && await database.GetBroadcastTextsByTextAsync(text) is { Count: > 0 } texts)
                found[text] = texts;

        return found.ToDictionary(f => f.Key, f => f.Value.Count == 1 ? f.Value[0] : f.Value.MinBy(text =>
            found.Where(other => other.Key != f.Key).Sum(other => other.Value.Min(t => Math.Abs((long)t.Id - text.Id))))!);
    }
}
