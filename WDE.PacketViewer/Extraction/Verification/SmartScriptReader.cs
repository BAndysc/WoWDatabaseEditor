using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Verification;

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "TrinityMaster", "TrinityCata", "Azeroth")]
public class SmartScriptReader : ISniffScriptReader
{
    private readonly IDatabaseProvider database;
    private readonly IMcpToolCaller tools;
    private readonly ISmartScriptDialect dialect;

    public SmartScriptReader(IDatabaseProvider database, IMcpToolCaller tools, ISmartScriptDialect dialect)
    {
        this.database = database;
        this.tools = tools;
        this.dialect = dialect;
    }

    public async Task<ScriptedCreature> ReadCreature(long entryOrGuid, uint entry, ScriptDrafts drafts)
    {
        var draft = drafts.Of<SmartScriptDraft>(ScriptTools.SmartScriptUpdate).FirstOrDefault(d => d.EntryOrGuid == entryOrGuid && d.ScriptType == SmartScriptType.Creature);
        var current = draft == null ? await tools.TryReadExisting<SmartScriptContent>(drafts, ScriptTools.SmartScriptGet, new SmartScriptReference(entryOrGuid, SmartScriptType.Creature)) : null;
        var events = draft?.Script.Events ?? current?.Events ?? [];
        var creature = new ScriptedCreature
        {
            Events = events.Count,
            Origin = draft != null ? ScriptOrigin.Draft : events.Count == 0 ? ScriptOrigin.None : current!.FromOpenDocument ? ScriptOrigin.OpenDocument : ScriptOrigin.Database
        };
        var texts = await SmartTexts.Of(database, entry, drafts);
        for (int i = 0; i < events.Count; ++i)
            await new SmartEventReader(creature, events[i], new ScriptPlace(ScriptPart.Event, i), texts, dialect, list => EventsOfList(list, drafts)).Read();
        foreach (var (index, reason) in DeadEventsOf(events, await ActionsOfLists(events, list => EventsOfList(list, drafts))))
            creature.EventsWhichNeverRun[index] = reason;
        if (events.Index().Where(e => e.Item.Conditions is { Count: > 0 }).Select(e => e.Index).ToList() is { Count: > 0 } conditional)
        {
            creature.LimitedEvents.UnionWith(conditional);
            creature.ConditionalEvents.UnionWith(conditional);
            creature.Notes.Add($"Event {string.Join(", ", conditional)}: {OnlyUnderConditions}");
        }
        creature.SummonEvents.UnionWith(events.Index().Where(e => e.Item.Id == SmartEventType.JustSummoned).Select(e => e.Index));
        foreach (var (index, e) in events.Index())
            if (ModesOf(e) is { } modes)
            {
                creature.LimitedEvents.Add(index);
                creature.EventModes[index] = modes;
            }
        return creature;
    }

    private const string OnlyUnderConditions = "runs only under conditions, check on your own that they can be true";

    /// <returns>null = it runs everywhere</returns>
    private static DungeonModes? ModesOf(SmartEvent e) =>
        e.Difficulties is { Count: > 0 } listed ? DungeonModesExtensions.FromDifficulties(listed) :
        DungeonModesExtensions.FromEventFlags((int)(e.Flags ?? 0)) is not DungeonModes.None and var modes ? modes : null;

    /// <summary>What decides if an event runs and is not compared, null = nothing.</summary>
    public static string? LimitsOf(SmartEvent e) => (e.Conditions is { Count: > 0 }, e.Difficulties is { Count: > 0 } || (e.Flags & SmartEventFlags.Difficulties) > 0) switch
    {
        (true, true) => "runs only under conditions and in some difficulties of dungeons, check on your own that they are right",
        (true, false) => OnlyUnderConditions,
        (false, true) => "runs only in some difficulties of dungeons, never outside: check on your own that they are right",
        _ => null
    };

    /// <summary>What the timed lists do which the events start: they can set the phase and create events, too.</summary>
    public static async Task<IReadOnlyList<SmartAction>> ActionsOfLists(IReadOnlyList<SmartEvent> events, Func<long, Task<IReadOnlyList<SmartEvent>>> read)
    {
        var actions = new List<SmartAction>();
        var known = new HashSet<long>();
        foreach (var action in events.SelectMany(e => e.Actions ?? []))
            foreach (var list in action.Id switch
                     {
                         SmartActionType.CallTimedActionList => [action.Params[0]],
                         SmartActionType.CallRandomTimedActionList or SmartActionType.CallRandomRangeTimedActionList => action.RandomLists(),
                         _ => []
                     })
                if (known.Add(list))
                    actions.AddRange((await read(list)).SelectMany(e => e.Actions ?? []));
        return actions;
    }

    /// <summary>The events which nothing in the script lets run.</summary>
    /// <param name="events">of the script of a creature</param>
    /// <param name="ofLists">what its timed lists do</param>
    public static IEnumerable<DeadEvent> DeadEventsOf(IReadOnlyList<SmartEvent> events, IReadOnlyList<SmartAction> ofLists)
    {
        // null = nobody knows which ones it comes to
        long? phases = 0;
        var timedEvents = new HashSet<long>();
        var isAnyTimedEvent = false;
        foreach (var action in events.SelectMany(e => e.Actions ?? []).Concat(ofLists))
            switch (action.Id)
            {
                case SmartActionType.SetPhase:
                    phases |= action.Params[0] is > 0 and var phase ? 1L << (int)(phase - 1) : 0;
                    break;
                case SmartActionType.ChangePhase or SmartActionType.RandomPhase or SmartActionType.RandomPhaseOfRange:
                    phases = null;
                    break;
                case SmartActionType.CreateTimedEvent or SmartActionType.TriggerTimedEvent:
                    timedEvents.Add(action.Params[0]);
                    break;
                case SmartActionType.TriggerRandomTimedEvent:
                    isAnyTimedEvent = true;
                    break;
            }
        for (int i = 0; i < events.Count; ++i)
            if (events[i].Flags?.HasFlag(SmartEventFlags.DebugOnly) == true)
                yield return new DeadEvent(i, DeadEventReason.DebugOnly);
            else if (events[i].Id is SmartEventType.QuestAccepted or SmartEventType.QuestObjectiveCompleted or SmartEventType.QuestCompleted or SmartEventType.QuestRewarded)
                yield return new DeadEvent(i, DeadEventReason.QuestOnly);
            else if (phases is { } reached && events[i].Phases is not (null or 0) and var mask && (mask & reached) == 0)
                yield return new DeadEvent(i, reached == 0 ? DeadEventReason.NoPhases : DeadEventReason.Phase);
            else if (events[i].Id == SmartEventType.TimedEventTriggered && !isAnyTimedEvent && !timedEvents.Contains(events[i].Params[0]))
                yield return new DeadEvent(i, DeadEventReason.TimedEvent);
            else if (events[i].Id == SmartEventType.Health && events[i].Params[1] < events[i].Params[0])
                yield return new DeadEvent(i, DeadEventReason.EmptyRange);
    }

    private async Task<IReadOnlyList<SmartEvent>> EventsOfList(long list, ScriptDrafts drafts) =>
        drafts.Of<SmartScriptDraft>(ScriptTools.SmartScriptUpdate).FirstOrDefault(d => d.ScriptType == SmartScriptType.TimedActionList && d.EntryOrGuid == list)?.Script.Events
        ?? (await tools.TryReadExisting<SmartScriptContent>(drafts, ScriptTools.SmartScriptGet, new SmartScriptReference(list, SmartScriptType.TimedActionList)))?.Events ?? [];
}
