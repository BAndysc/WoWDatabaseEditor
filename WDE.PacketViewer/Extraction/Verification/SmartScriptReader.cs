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
    private const int Always = 100;

    /// <summary>A timer in and out of combat. Without a repeat time it comes only once.</summary>
    private static bool RepeatsAlways(SmartEvent e) => e.Id == SmartEventType.Update && e.Params[3] > 0;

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
        var current = draft == null ? await tools.TryRead<SmartScriptContent>(ScriptTools.SmartScriptGet, new SmartScriptReference(entryOrGuid, SmartScriptType.Creature)) : null;
        var events = draft?.Script.Events ?? current?.Events ?? [];
        var creature = new ScriptedCreature
        {
            Events = events.Count,
            Origin = draft != null ? ScriptOrigin.Draft : events.Count == 0 ? ScriptOrigin.None : current!.FromOpenDocument ? ScriptOrigin.OpenDocument : ScriptOrigin.Database
        };
        var texts = await SmartTexts.Of(database, entry, drafts);
        for (int i = 0; i < events.Count; ++i)
            await Read(creature, events[i], new ScriptPlace(ScriptPart.Event, i), texts, drafts);
        foreach (var (index, reason) in DeadEventsOf(events, await ActionsOfLists(events, async list => await EventsOfList(list, drafts))))
            creature.EventsWhichNeverRun[index] = reason;
        if (events.Index().Where(e => e.Item.Conditions is { Count: > 0 }).Select(e => e.Index).ToList() is { Count: > 0 } conditional)
        {
            creature.LimitedEvents.UnionWith(conditional);
            creature.ConditionalEvents.UnionWith(conditional);
            creature.Notes.Add($"Event {string.Join(", ", conditional)}: {OnlyUnderConditions}");
        }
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
    public static IEnumerable<(int Index, DeadEventReason Reason)> DeadEventsOf(IReadOnlyList<SmartEvent> events, IReadOnlyList<SmartAction> ofLists)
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
                yield return (i, DeadEventReason.DebugOnly);
            else if (events[i].Id is SmartEventType.QuestAccepted or SmartEventType.QuestObjectiveCompleted or SmartEventType.QuestCompleted or SmartEventType.QuestRewarded)
                yield return (i, DeadEventReason.QuestOnly);
            else if (phases is { } reached && events[i].Phases is not (null or 0) and var mask && (mask & reached) == 0)
                yield return (i, DeadEventReason.Phase);
            else if (events[i].Id == SmartEventType.TimedEventTriggered && !isAnyTimedEvent && !timedEvents.Contains(events[i].Params[0]))
                yield return (i, DeadEventReason.TimedEvent);
            else if (events[i].Id == SmartEventType.Health && events[i].Params[1] < events[i].Params[0])
                yield return (i, DeadEventReason.EmptyRange);
    }

    private async Task<IReadOnlyList<SmartEvent>> EventsOfList(long list, ScriptDrafts drafts) =>
        drafts.Of<SmartScriptDraft>(ScriptTools.SmartScriptUpdate).FirstOrDefault(d => d.ScriptType == SmartScriptType.TimedActionList && d.EntryOrGuid == list)?.Script.Events
        ?? (await tools.TryRead<SmartScriptContent>(ScriptTools.SmartScriptGet, new SmartScriptReference(list, SmartScriptType.TimedActionList)))?.Events ?? [];

    private async Task ReadList(StartedScript started, long list, ILookup<long, string> texts, ScriptDrafts drafts)
    {
        foreach (var action in (await EventsOfList(list, drafts)).SelectMany(e => e.Actions ?? []))
            AddElsewhere(started, action, texts);
    }

    private static void AddElsewhere(StartedScript started, SmartAction action, ILookup<long, string> texts)
    {
        switch (action.Id)
        {
            case SmartActionType.Cast or SmartActionType.SelfCast or SmartActionType.InvokerCast:
                started.Casts.Add((uint)action.Params[0]);
                break;
            case SmartActionType.Talk when action.Source.SpeakerOf(0) == 0:
                started.Lines.AddRange(texts[action.Params[0]]);
                break;
            case SmartActionType.Emote or SmartActionType.RandomEmote:
                started.Emotes.UnionWith(action.Params.Where(p => p != 0).Select(p => (uint)p));
                break;
        }
    }

    /// <summary>The spells of a timer, or of an answer to a hit, are compared with their pauses.</summary>
    private static bool IsListCompared(SmartEvent e) => (e.Id is SmartEventType.UpdateOutOfCombat or SmartEventType.SpellHit || RepeatsAlways(e)) &&
                                                        (e.Actions ?? []).All(a => a.Id is SmartActionType.BeginInlineActionList or SmartActionType.After or SmartActionType.Cast);

    private async Task Read(ScriptedCreature creature, SmartEvent e, ScriptPlace place, ILookup<long, string> texts, ScriptDrafts drafts)
    {
        var chance = e.Chance ?? Always;
        var isInPhase = e.Phases is not (null or 0);
        var isInList = false;
        var listTime = new TimeRange();
        foreach (var action in e.Actions ?? [])
        {
            // what others do is not of this creature
            var isOwn = action.Source is null or { Id: SmartTargetType.None or SmartTargetType.Self } || action.Id == SmartActionType.Talk && action.Source.SpeakerOf(0) == 0;
            if (!isOwn)
            {
                creature.EventsWithMore.Add(place.Index);
                creature.Others.Add(new ScriptedOther(place, $"{NameOf(action)} of others"));
                continue;
            }
            switch (action.Id)
            {
                case SmartActionType.BeginInlineActionList:
                    isInList = true;
                    // it would be the last step of the list
                    creature.EventsWithoutRoom.Add(place.Index);
                    creature.EventsWithMore.Add(place.Index);
                    if (!IsListCompared(e))
                        creature.Notes.Add($"Event {place.Index} has a timed list: compare it with sniff_verify_scene");
                    break;
                // (a list is repeated with its event, all of it)
                case SmartActionType.Cast or SmartActionType.Emote or SmartActionType.RandomEmote when e.Id == SmartEventType.UpdateOutOfCombat || RepeatsAlways(e):
                    if (e.Flags?.HasFlag(SmartEventFlags.NotRepeatable) != true)
                        creature.Ambient.Add(new ScriptedAmbient(place, new AmbientAction
                        {
                            Kind = action.Id == SmartActionType.Cast ? AmbientKind.Spell : AmbientKind.Emotes, Spell = action.Id == SmartActionType.Cast ? (uint)action.Params[0] : 0,
                            Emotes = action.Id == SmartActionType.Cast ? [] : [.. action.Params.Where(p => p != 0).Select(p => (uint)p).Distinct()],
                            TargetEntry = action.Target is { Id: SmartTargetType.ClosestCreature } target ? (uint)target.Params[0] : null,
                            RepeatMin = (int)e.Params[2], RepeatMax = (int)e.Params[3]
                        }, !isInPhase && chance == Always) { Chance = isInPhase ? 0 : chance, AtMs = isInList ? listTime.Middle : null,
                            AlsoInFights = RepeatsAlways(e), KnowsTarget = action.Target is null
                            or { Id: SmartTargetType.None or SmartTargetType.Self or SmartTargetType.ClosestCreature } });
                    else
                        AddElsewhere(creature.StartedBy(place), action, texts);
                    break;
                case SmartActionType.Cast or SmartActionType.SelfCast or SmartActionType.InvokerCast:
                    var on = action.Id == SmartActionType.SelfCast ? SmartTargetType.Self : action.Target?.Id ?? SmartTargetType.None;
                    var how = isInPhase || isInList || action.Id == SmartActionType.InvokerCast ? null : e.Id == SmartEventType.Death
                        ? new CombatSpell { Spell = (uint)action.Params[0], Cast = CombatCast.Death }
                        : e.Id is SmartEventType.Respawn or SmartEventType.JustSummoned ? new CombatSpell { Spell = (uint)action.Params[0], Cast = CombatCast.Spawn }
                        : ScriptedSpells.Read(e.Id, e.Flags ?? SmartEventFlags.None, e.Params, action.Params, on, dialect);
                    creature.Casts.Add(new ScriptedCast(place, chance, (uint)action.Params[0], how,
                        on is SmartTargetType.Self or SmartTargetType.Victim or SmartTargetType.Random or SmartTargetType.RandomNotTop or SmartTargetType.Invoker or SmartTargetType.ClosestFriend) 
                    {
                        IsOnPlayers = on == SmartTargetType.ClosestPlayer,
                        OnCreature = on is SmartTargetType.ClosestCreature or SmartTargetType.CreatureRange or SmartTargetType.CreatureDistance
                            or SmartTargetType.CreatureGuid ? action.Target.CreatureOf(0) : null,
                        Answers = e.Id == SmartEventType.SpellHit && e.Params[0] != 0 ? new SpellAnswer((uint)e.Params[0], listTime) : null,
                        InPhase = isInPhase && !isInList && action.Id != SmartActionType.InvokerCast
                            ? ScriptedSpells.Read(e.Id, e.Flags ?? SmartEventFlags.None, e.Params, action.Params, on, dialect) : null
                    });
                    break;
                case SmartActionType.Talk:
                    var lines = texts[action.Params[0]].ToList();
                    if (lines.Count == 0)
                    {
                        creature.Notes.Add($"Event {place.Index} says the group {action.Params[0]}, which is not in creature_text");
                        if (e.Actions is { Count: 1 })
                            creature.EventsWhichNeverRun[place.Index] = DeadEventReason.NoText;
                    }
                    else if (e.Id == SmartEventType.UpdateOutOfCombat && !isInList && e.Flags?.HasFlag(SmartEventFlags.NotRepeatable) != true)
                        creature.Ambient.Add(new ScriptedAmbient(place, ScriptedAmbient.Saying(lines, (int)e.Params[2], (int)e.Params[3]),
                            !isInPhase && chance == Always) { Chance = isInPhase ? 0 : chance });
                    else
                        creature.Lines.Add(new ScriptedLine(place, chance, isInPhase || isInList ? null : e.Id switch
                        {
                            SmartEventType.Aggro => CombatCast.Aggro,
                            SmartEventType.Death => CombatCast.Death,
                            SmartEventType.Respawn or SmartEventType.JustSummoned => CombatCast.Spawn,
                            _ when ScriptedStart.Of(e) is { IsAtSpawn: true } => CombatCast.Spawn,
                            _ => null
                        }, lines)
                        {
                            Health = e.Id == SmartEventType.Health && !isInPhase && !isInList ? new HealthRange((int)e.Params[0], (int)e.Params[1]) : null,
                            RepeatInFights = e.Id == SmartEventType.UpdateInCombat && !isInPhase && !isInList && e.Params[3] > 0
                                && e.Flags?.HasFlag(SmartEventFlags.NotRepeatable) != true ? new TimeRange((int)e.Params[2], (int)e.Params[3]) : null
                        });
                    break;
                case SmartActionType.FleeForAssist:
                    creature.Flights.Add(new ScriptedFlight(place, e.Id == SmartEventType.Health ? (int)e.Params[1] : 0));
                    break;
                case SmartActionType.CallTimedActionList:
                    creature.EventsWithMore.Add(place.Index);
                    creature.Notes.Add($"Event {place.Index} starts the timed list {action.Params[0]}: compare it with sniff_verify_scene");
                    await ReadList(creature.StartedBy(place), action.Params[0], texts, drafts);
                    break;
                case SmartActionType.CallRandomTimedActionList or SmartActionType.CallRandomRangeTimedActionList:
                    creature.EventsWithMore.Add(place.Index);
                    foreach (var list in action.RandomLists())
                        await ReadList(creature.StartedBy(place), list, texts, drafts);
                    break;
                case SmartActionType.After:
                    listTime = listTime.Later(new TimeRange((int)action.Params[0], (int)action.Params[1]));
                    break;
                default:
                    creature.EventsWithMore.Add(place.Index);
                    int? comesAfter = chance != Always || isInPhase || isInList ? null : e.Id switch
                    {
                        SmartEventType.Aggro => 0,
                        SmartEventType.UpdateInCombat => (int)e.Params[1],
                        _ => null
                    };
                    creature.Others.Add(new ScriptedOther(place, NameOf(action), action.Id switch
                    {
                        SmartActionType.Die or SmartActionType.Evade => comesAfter,
                        SmartActionType.Despawn => comesAfter + (int)action.Params[0],
                        _ => null
                    }));
                    break;
            }
        }
    }

    /// <summary>A draft tells only the number, the editor knows the names.</summary>
    private static string NameOf(SmartAction action) => Enum.IsDefined(action.Id) ? $"{action.Id} ({(int)action.Id})" : action.Name is { } name ? $"{name} ({(int)action.Id})" : $"{(int)action.Id}";
}
