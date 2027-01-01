using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>The waits of a dbscript are rows of their own between its steps.</summary>
internal static class DbScriptWaits
{
    /// <param name="Row">its place in the script</param>
    /// <param name="Waits">the rows right before it which wait</param>
    private sealed record Step(int Row, List<int> Waits);

    /// <summary>Gives the steps the waits with which they come when they were seen.</summary>
    /// <param name="rows">of the script, they are changed</param>
    /// <param name="list">what was seen</param>
    /// <returns>the changed steps, by their rows before. Empty = nothing is changed</returns>
    public static IReadOnlyList<CorrectedWait> Correct(JsonArray rows, SeenList list)
    {
        var read = rows.Select(row => DraftJson.Read<DbScriptRow>(row!.ToJsonString())).ToList();
        // (which rows run is not known then)
        if (read.Exists(row => row.Kind == DbScriptRowKind.If))
            return [];
        var steps = new List<Step>();
        var waits = new List<int>();
        for (int i = 0; i < read.Count; ++i)
            if (read[i].Kind == DbScriptRowKind.Wait)
                waits.Add(i);
            else if (read[i].Kind == DbScriptRowKind.Step)
            {
                steps.Add(new Step(i, waits));
                waits = [];
            }
        var changes = ListWaits.Correct([.. steps.Select(s => (int)s.Waits.Sum(w => read[w].Milliseconds ?? 0)).Select(ms => new TimeRange(ms, ms))],
            list with { Rows = [.. list.Rows.Select(row => row with { Row = steps.FindIndex(s => s.Row == row.Row) }).Where(row => row.Row != -1)] });
        // from the end, so that the places of the ones before stay right
        foreach (var change in changes.Reverse())
        {
            var step = steps[change.Row];
            var at = step.Waits.Count > 0 ? step.Waits[0] : step.Row;
            foreach (var wait in step.Waits.AsEnumerable().Reverse())
                rows.RemoveAt(wait);
            if (change.After.Max > 0)
                rows.Insert(at, DraftJson.ToJson(DbScriptRow.Wait(change.After.Max)));
        }
        return [.. changes.Select(change => change with { Row = steps[change.Row].Row })];
    }
}
