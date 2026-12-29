using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The broadcast texts of the lines of a scene.</summary>
public sealed class SceneBroadcastTexts
{
    private readonly Dictionary<string, IBroadcastText> texts;

    private SceneBroadcastTexts(Dictionary<string, IBroadcastText> texts) => this.texts = texts;

    /// <returns>null = broadcast_text does not have the line</returns>
    public IBroadcastText? Of(string line) => texts.GetValueOrDefault(line);

    /// <summary>A line like 'For the Horde!' has many ids: the lines of a scene were made together, so their ids are close. One which is
    /// said in the same way is better (only CMaNGOS knows how).</summary>
    /// <param name="database">with the texts</param>
    /// <param name="lines">all of them; other steps are left out</param>
    public static async Task<SceneBroadcastTexts> Find(IDatabaseProvider database, IEnumerable<SceneStep> lines)
    {
        var found = new Dictionary<string, IReadOnlyList<IBroadcastText>>();
        List<SceneStep> talk = [.. lines.Where(s => s.Kind == SceneStepKind.Talk)];
        foreach (var (text, type) in talk.SelectMany(s => s.Texts, (step, text) => (text, step.ChatType)))
            if (text.Length > 0 && !found.ContainsKey(text) && await database.GetBroadcastTextsByTextAsync(text) is { Count: > 0 } known)
                found[text] = known.Where(t => ((MangosChatType)t.ChatTypeId).InPackets == (CreatureTextType?)type).ToList() is { Count: > 0 } same ? same : known;

        // (the other lines of the speakers are of the same time, too)
        var ofSpeakers = new List<uint>();
        if (found.Values.Any(same => same.Count > 1))
            foreach (var entry in talk.Select(s => s.Entry).Distinct())
                ofSpeakers.AddRange((await database.GetCreatureTextsByEntryAsync(entry)).Select(t => t.BroadcastTextId).Where(id => id != 0));
        return new SceneBroadcastTexts(found.ToDictionary(f => f.Key, f => Choose(f.Value, [.. found.Where(other => other.Key != f.Key).Select(other => other.Value.Select(t => t.Id)), ofSpeakers])));
    }

    /// <param name="same">texts with the same words</param>
    /// <param name="near">ids of other lines, one or several for each: the closest one counts</param>
    internal static IBroadcastText Choose(IReadOnlyList<IBroadcastText> same, IReadOnlyList<IEnumerable<uint>> near) => same.Count == 1 ? same[0]
        // (a creature of the other gender would say nothing)
        : same.OrderBy(text => string.IsNullOrEmpty(text.Text)).ThenBy(text => near.Sum(ids => ids.Select(id => Math.Abs((long)id - text.Id)).DefaultIfEmpty().Min())).First();
}
