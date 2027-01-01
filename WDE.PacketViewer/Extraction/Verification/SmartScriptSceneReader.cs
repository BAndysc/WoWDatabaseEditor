using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Verification;

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "TrinityMaster", "TrinityCata", "Azeroth")]
public partial class SmartScriptSceneReader : ISniffSceneReader
{
    /// <summary>Creatures can signal each other for ever.</summary>
    private const int MaxDepth = 20;
    /// <summary>Random lists can start each other in many ways.</summary>
    private const int MaxSteps = 500;
    /// <summary>Paths can start each other for ever.</summary>
    private const int MaxPaths = 50;
    private const int Always = 100;

    private readonly IDatabaseProvider database;
    private readonly IMcpToolCaller tools;
    private readonly ISmartScriptDialect dialect;

    public SmartScriptSceneReader(IDatabaseProvider database, IMcpToolCaller tools, ISmartScriptDialect dialect)
    {
        this.dialect = dialect;
        this.database = database;
        this.tools = tools;
    }

    public async Task<IReadOnlyList<ScriptedScene>> Read(SceneScripts scripts, SceneContent content)
    {
        if (scripts.DbScript != null)
            throw new McpToolException("This core has no dbscripts: use smartScript");
        var library = new Library(this, scripts.Drafts, content.Spells, content.Hits, content.Places, content.MainEntry, content.Steps);
        var reference = scripts.SmartScript ?? new SmartSceneReference(content.MainEntry, SmartScriptType.Creature);
        var (events, origin) = await library.EventsOf(new SmartScriptReference(reference.EntryOrGuid, reference.ScriptType));
        if (scripts.SmartScript != null && events.Count == 0)
            throw new McpToolException($"There is no SmartScript {reference.ScriptType} {reference.EntryOrGuid}");
        if (reference.Event is { } index && (index < 0 || index >= events.Count))
            throw new McpToolException($"The script has only {events.Count} events, the first one is 0");

        var main = new SmartActor(content.MainEntry, reference is { ScriptType: SmartScriptType.Creature, EntryOrGuid: < 0 } ? (uint)-reference.EntryOrGuid : null);
        var scenes = new List<ScriptedScene>();
        // the ones which another event starts are a part of its scene
        var sceneOf = new Dictionary<int, ScriptedScene>();
        var startedEvents = new HashSet<int>();
        // the rows of a timed list are one scene
        if (reference is { ScriptType: SmartScriptType.TimedActionList, Event: null })
        {
            var scene = new ScriptedScene { Name = $"{reference.ScriptType} {reference.EntryOrGuid}", Origin = origin };
            var expansion = new Expansion(library, scene);
            await expansion.AddTimedList(reference.EntryOrGuid, main, default, false, 0);
            await expansion.FollowPaths();
            scenes.Add(scene);
        }
        else
        {
            var dead = reference.ScriptType == SmartScriptType.Creature ? await library.DeadEventsOf(events) : new Dictionary<int, DeadEventReason>();
            for (int i = 0; i < events.Count; ++i)
            {
                if (reference.Event.HasValue && reference.Event != i)
                    continue;
                var scene = new ScriptedScene { Name = $"{reference.ScriptType} {reference.EntryOrGuid} event {i}", Origin = origin,
                    Trigger = ScriptedTrigger.Of(events[i], reference), Start = ScriptedStart.Of(events[i]),
                    NeverStarts = dead.TryGetValue(i, out var reason) ? reason.Describe() : TwinOf(events, i)?.Why };
                for (int other = i + 1; other < events.Count; ++other)
                    if (!dead.ContainsKey(other) && TwinOf(events, other)?.First == i)
                        scene.Notes.Add($"Event {other} is started by the same: remove it, or make one event of both");
                if (scene.Trigger is { Kind: SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward or SceneTriggerKind.GossipSelect
                    or SceneTriggerKind.SpellClick } trigger && scene.NeverStarts == null &&
                    Enumerable.Range(0, events.Count).Where(other => other != i && !dead.ContainsKey(other) && TwinOf(events, other) == null && TwinOf(events, i) == null &&
                                                                     ScriptedTrigger.Of(events[other], reference) is { } same
                                                                         && (same.Kind, same.Id, same.Option) == (trigger.Kind, trigger.Id, trigger.Option))
                                                                         .ToList() is { Count: > 0 } together)
                    scene.Notes.Add($"Event {string.Join(", ", together)} is started by the same, too: both happen. Check that this is wanted, e.g. that they don't say nearly the same");
                scene.StartsSometimes = events[i].Chance is < Always || SmartScriptReader.LimitsOf(events[i]) != null;
                if (events[i].Chance is { } chance and < Always)
                    scene.Notes.Add($"The event starts it only with a chance of {chance}%");
                if (SmartScriptReader.LimitsOf(events[i]) is { } limits)
                    scene.Notes.Add($"The event {limits}");
                if (events[i] is { Flags: { } flags, Id: SmartEventType.AcceptedQuest or SmartEventType.RewardQuest or SmartEventType.GossipSelect
                    or SmartEventType.GossipHello or SmartEventType.SpellClick or SmartEventType.SpellHit or SmartEventType.DataSet } &&
                    flags.HasFlag(SmartEventFlags.NotRepeatable))
                    scene.Notes.Add("The event is not repeatable: only the first player gets the scene, until the creature respawns or resets after a fight");
                if (scene.Trigger is { Kind: SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward, RestMs: > LongCooldownMs and var rest })
                    scene.Notes.Add($"The event has a cooldown of {rest / 1000} s: other players don't get the scene in that time");
                var expansion = new Expansion(library, scene) { IsInPeace = content.NeverFights
                    || events[i].Id is SmartEventType.AcceptedQuest or SmartEventType.RewardQuest or SmartEventType.GossipSelect or SmartEventType.GossipHello };
                await expansion.Add(events[i], $"{reference.ScriptType} {reference.EntryOrGuid}", i, main, default, false, 0);
                if (scene.Trigger is { Kind: SceneTriggerKind.Spawn })
                    await expansion.AppearTogether(content.MainEntry, content.SummonedTogether);
                await expansion.FollowPaths();
                if (events[i].Id != SmartEventType.Death)
                {
                    await expansion.AddPlay(main, events[i], content.StartOf(scene));
                    await expansion.FollowPaths();
                }
                scenes.Add(scene);
                if (expansion.EventsOfPaths.TryGetValue(main, out var started))
                    startedEvents.UnionWith(started);
                if (expansion.EventsOfPhases.TryGetValue(main, out var ofPhases))
                    startedEvents.UnionWith(ofPhases.Where(other => other != i));
                if (expansion.EventsOfPlay.TryGetValue(main, out var ofPlay))
                    startedEvents.UnionWith(ofPlay.Where(other => other != i));
                sceneOf[i] = scene;
            }
        }
        foreach (var i in startedEvents)
            if (sceneOf.TryGetValue(i, out var ofPath))
                scenes.Remove(ofPath);
        return scenes.Where(s => s.Steps.Count > 0 || s.IsBroken).ToList();
    }

    /// <summary>A shorter one is not told.</summary>
    private const int LongCooldownMs = 30_000;

    /// <summary>Why an event should not be there next to an earlier one.</summary>
    private readonly record struct Twin(int First, string Why);

    private static Twin? TwinOf(IReadOnlyList<SmartEvent> events, int index) => RefusedAfter(events, index) ?? SameAs(events, index);

    /// <summary>A creature runs one timed list at a time: when the same thing starts two events, the list of the second one is refused.</summary>
    private static Twin? RefusedAfter(IReadOnlyList<SmartEvent> events, int index)
    {
        if (ListOf(events[index]) is not { CanReplace: false })
            return null;
        for (int i = 0; i < index; ++i)
            if (events[i].Id == events[index].Id && events[i].Params == events[index].Params && events[i].Chance is null or Always && SmartScriptReader.LimitsOf(events[i]) == null &&
                events[i].Phases is null or 0 && ListOf(events[i]) != null)
                return new Twin(i, $"Event {i} is started by the same and has a timed list, too: a creature runs one list at a time, the server refuses the second one. Make one list of both");
        return null;
    }

    /// <summary>The first event does the same already.</summary>
    private static Twin? SameAs(IReadOnlyList<SmartEvent> events, int index)
    {
        // (its list replaces the one of the first event)
        if (ListOf(events[index]) != null)
            return null;
        for (int i = 0; i < index; ++i)
            if (events[i] is { Phases: null or 0, Actions: { Count: > 0 } actions } && events[i].Id == events[index].Id
                && events[i].Params == events[index].Params && events[i].Chance is null or Always &&
                SmartScriptReader.LimitsOf(events[i]) == null && events[index].Actions is { } others && actions.SequenceEqual(others))
                return new Twin(i, $"Event {i} is started by the same and does the same: everything would happen twice");
        return null;
    }

    /// <param name="CanReplace">the one which runs already</param>
    private readonly record struct TimedList(bool CanReplace);

    /// <returns>null = the event starts no list</returns>
    private static TimedList? ListOf(SmartEvent e)
    {
        foreach (var action in e.Actions ?? [])
            if (action.Id == SmartActionType.BeginInlineActionList)
                return new TimedList(action.Params[1] != 0);
            else if (action.Id == SmartActionType.CallTimedActionList && action.Source is null or { Id: SmartTargetType.None or SmartTargetType.Self })
                return new TimedList(action.Params[2] != 0);
        return null;
    }
}
