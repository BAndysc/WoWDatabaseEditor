using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.SmartScriptEditor.Data;
using WDE.SmartScriptEditor.Models;

namespace WDE.TrinitySmartScriptEditor.Sql;

/// <summary>A row of a script which starts a timed list.</summary>
/// <param name="Script">with the row</param>
/// <param name="Row">with the action</param>
/// <param name="Event">of the row, or of the first one of the links which lead to it</param>
/// <param name="List">which it starts</param>
public readonly record struct TimedListCall(SmartSqlKey Script, ISmartScriptLine Row, ISmartScriptLine Event, int List);

/// <summary>What one script alone doesn't show: a timed list, and the scripts which start it.</summary>
/// <param name="data">of the events of the core</param>
public sealed class SmartSqlListChecks(ISmartDataManager data)
{
    /// <summary>Fewer rows can rise by chance.</summary>
    private const int MinRisingRows = 5;
    private const int MsPerSecond = 1000;

    public static IEnumerable<TimedListCall> CallsOf(IReadOnlyDictionary<SmartSqlKey, List<ISmartScriptLine>> scripts)
    {
        foreach (var (key, lines) in scripts)
            foreach (var row in lines)
                foreach (var list in ListsOf(row))
                    yield return new TimedListCall(key, row, FirstOfLinks(row, lines), list);
    }

    private static IEnumerable<int> ListsOf(ISmartScriptLine row) => row.ActionType switch
    {
        SmartConstants.ActionCallTimedActionList => [(int)row.ActionParam1],
        SmartConstants.ActionCallRandomTimedActionList => new[] { row.ActionParam1, row.ActionParam2, row.ActionParam3, row.ActionParam4, row.ActionParam5, row.ActionParam6 }.Where(l => l > 0).Select(l => (int)l),
        SmartConstants.ActionCallRandomRangeTimedActionList when row.ActionParam2 >= row.ActionParam1 && row.ActionParam2 - row.ActionParam1 < 100 =>
            Enumerable.Range((int)row.ActionParam1, (int)(row.ActionParam2 - row.ActionParam1) + 1),
        _ => []
    };

    private static ISmartScriptLine FirstOfLinks(ISmartScriptLine row, IReadOnlyList<ISmartScriptLine> lines)
    {
        for (int i = 0; i < lines.Count && row.EventType == SmartConstants.EventLink; ++i)
            if (lines.FirstOrDefault(l => l.Link == row.Id && l != row) is { } before)
                row = before;
            else
                break;
        return row;
    }

    /// <param name="call">starts a list</param>
    /// <returns>null = it can work</returns>
    public string? ProblemOf(TimedListCall call)
    {
        if (call.Script.Type == SmartScriptType.TimedActionList && IsSelf(call.Row.TargetType))
            return $"Row {call.Row.Id} starts the list {call.List} out of a list: a creature runs only one at a time, so the core ignores it";
        if (call.Row.TargetType == SmartConstants.TargetActionInvoker && InvokerOf(call.Event) is { Types: SmartSourceTargetType.Player } player)
            return $"Row {call.Row.Id} starts the list {call.List} for the action invoker ({player.Name}), who is a player and has no lists: nothing happens. The target is who runs the list, mostly self";
        return null;
    }

    /// <param name="list">its rows</param>
    /// <param name="calls">of the list</param>
    public IEnumerable<string> ProblemsOf(IReadOnlyList<ISmartScriptLine> list, IReadOnlyCollection<TimedListCall> calls)
    {
        var total = list.Sum(l => l.EventParam1);
        if (list.Count >= MinRisingRows && list.Zip(list.Skip(1)).All(p => p.Second.EventParam1 >= p.First.EventParam1) && list.Select(l => l.EventParam1).Distinct().Count() >= MinRisingRows)
            yield return $"Each row waits for its time after the row before, not from the start of the list. These times only rise, and together they last {total / MsPerSecond} s, the last one comes {list[^1].EventParam1 / MsPerSecond} s " +
                "after the one before: write the differences if they are meant from the start";

        var ofInvoker = list.Where(l => l.TargetType == SmartConstants.TargetActionInvoker).Select(l => l.Id).ToList();
        if (ofInvoker.Count == 0)
            yield break;
        // (a list which starts another gives its own invoker, whoever that is)
        foreach (var (script, _, first, _) in calls.Where(c => c.Script.Type != SmartScriptType.TimedActionList).DistinctBy(c => (c.Script, c.Event.EventType)))
        {
            var (name, invoker) = (NameOf(first), InvokerOf(first));
            if (invoker == null)
                yield return $"{RowsOf(ofInvoker)} the action invoker, but {script} starts the list at '{name}', which has none: it is the invoker of the last event which had one, or nobody";
            else if (!invoker.Types.HasFlag(SmartSourceTargetType.Player) && !invoker.Types.HasFlag(SmartSourceTargetType.Unit))
                yield return $"{RowsOf(ofInvoker)} the action invoker. {script} starts the list at '{name}', so that is the {invoker.Name.ToLowerInvariant()}, a creature, and not the player";
        }
    }

    /// <summary>Flags of an npc come back only with a respawn: who loses them in a scene has to get them back, or to despawn.</summary>
    /// <param name="key">script of a creature</param>
    /// <param name="scripts">all</param>
    /// <returns>null = no problem</returns>
    public static string? LostNpcFlags(SmartSqlKey key, IReadOnlyDictionary<SmartSqlKey, List<ISmartScriptLine>> scripts)
    {
        if (key.Type != SmartScriptType.Creature)
            return null;
        HashSet<SmartSqlKey> own = [key];
        Queue<SmartSqlKey> queue = new([key]);
        while (queue.TryDequeue(out var script))
            foreach (var row in scripts[script].Where(r => IsSelf(r.TargetType)))
                foreach (var list in ListsOf(row))
                    if (new SmartSqlKey(list, SmartScriptType.TimedActionList) is var called && scripts.ContainsKey(called) && own.Add(called))
                        queue.Enqueue(called);

        if (own.SelectMany(s => scripts[s], (s, row) => (Script: s, Row: row)).FirstOrDefault(r => IsSelf(r.Row.TargetType) && TakesNpcFlags(r.Row)) is not { Row: { } taken } found)
            return null;
        // (another creature can give them back, too)
        bool areBack = scripts.Any(s => s.Value.Any(row => own.Contains(s.Key) == IsSelf(row.TargetType) && GivesNpcFlags(row)));
        return areBack ? null : $"Row {taken.Id}{(found.Script == key ? "" : $" of {found.Script}")} takes npc flags away, and nothing gives them back or despawns the creature: " +
            "they return only with a respawn, until then nobody else can talk to it or take the quest";
    }

    private static bool IsSelf(int target) => target is SmartConstants.TargetNone or SmartConstants.TargetSelf;

    private static bool TakesNpcFlags(ISmartScriptLine row) => row.ActionType == SmartConstants.ActionRemoveNpcFlag || row is { ActionType: SmartConstants.ActionSetNpcFlag, ActionParam1: 0 };

    private static bool GivesNpcFlags(ISmartScriptLine row) => row.ActionType is SmartConstants.ActionAddNpcFlag or SmartConstants.ActionDespawn or SmartConstants.ActionKillUnit or SmartConstants.ActionDie ||
        row is { ActionType: SmartConstants.ActionSetNpcFlag, ActionParam1: > 0 };

    private static string RowsOf(IReadOnlyList<int> rows) => rows.Count == 1 ? $"Row {rows[0]} uses" : $"Rows {string.Join(", ", rows)} use";

    private DataJsonInvoker? InvokerOf(ISmartScriptLine row) => data.TryGetRawData(SmartType.SmartEvent, row.EventType, out var found) ? found.Invoker : null;
    private string NameOf(ISmartScriptLine row) => data.TryGetRawData(SmartType.SmartEvent, row.EventType, out var found) ? found.NameReadable : $"event {row.EventType}";
}
