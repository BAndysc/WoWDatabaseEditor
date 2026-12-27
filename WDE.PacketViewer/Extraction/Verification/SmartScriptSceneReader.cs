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
public class SmartScriptSceneReader : ISniffSceneReader
{
    /// <summary>Creatures can signal each other for ever.</summary>
    private const int MaxDepth = 6;
    private const int Always = 100;

    private readonly IDatabaseProvider database;
    private readonly IMcpToolCaller tools;

    public SmartScriptSceneReader(IDatabaseProvider database, IMcpToolCaller tools)
    {
        this.database = database;
        this.tools = tools;
    }

    public async Task<IReadOnlyList<ScriptedScene>> Read(SceneScripts scripts, SceneContent content)
    {
        if (scripts.DbScript != null)
            throw new McpToolException("This core has no dbscripts: use smartScript");
        var library = new Library(this, scripts.Drafts);
        var reference = scripts.SmartScript ?? new SmartSceneReference(content.MainEntry, SmartScriptType.Creature);
        var (events, origin) = await library.EventsOf(new SmartScriptReference(reference.EntryOrGuid, reference.ScriptType));
        if (scripts.SmartScript != null && events.Count == 0)
            throw new McpToolException($"There is no SmartScript {reference.ScriptType} {reference.EntryOrGuid}");
        if (reference.Event is { } index && (index < 0 || index >= events.Count))
            throw new McpToolException($"The script has only {events.Count} events, the first one is 0");

        var scenes = new List<ScriptedScene>();
        // the rows of a timed list are one scene
        if (reference is { ScriptType: SmartScriptType.TimedActionList, Event: null })
        {
            var scene = new ScriptedScene { Name = $"{reference.ScriptType} {reference.EntryOrGuid}", Origin = origin };
            await new Expansion(library, scene).AddTimedList(reference.EntryOrGuid, content.MainEntry, default, false, 0);
            scenes.Add(scene);
        }
        else
            for (int i = 0; i < events.Count; ++i)
            {
                if (reference.Event.HasValue && reference.Event != i)
                    continue;
                var scene = new ScriptedScene { Name = $"{reference.ScriptType} {reference.EntryOrGuid} event {i}", Origin = origin };
                await new Expansion(library, scene).Add(events[i], $"{reference.ScriptType} {reference.EntryOrGuid}", i, content.MainEntry, default, false, 0);
                scenes.Add(scene);
            }
        return scenes.Where(s => s.Steps.Count > 0).ToList();
    }

    /// <summary>The scripts and the texts, of the drafts before the ones of the editor.</summary>
    private sealed class Library(SmartScriptSceneReader reader, ScriptDrafts drafts)
    {
        private readonly Dictionary<SmartScriptReference, (IReadOnlyList<SmartEvent> events, ScriptOrigin origin)> scripts = new();
        private readonly Dictionary<uint, ILookup<long, string>> texts = new();

        public async Task<(IReadOnlyList<SmartEvent> events, ScriptOrigin origin)> EventsOf(SmartScriptReference script)
        {
            if (scripts.TryGetValue(script, out var known))
                return known;
            if (drafts.Of<SmartScriptDraft>(ScriptTools.SmartScriptUpdate).FirstOrDefault(d => d.EntryOrGuid == script.EntryOrGuid && d.ScriptType == script.ScriptType) is { } draft)
                return scripts[script] = (draft.Script.Events, ScriptOrigin.Draft);
            var current = await reader.tools.TryRead<SmartScriptContent>(ScriptTools.SmartScriptGet, script);
            return scripts[script] = (current?.Events ?? [], current?.FromOpenDocument == true ? ScriptOrigin.OpenDocument : ScriptOrigin.Database);
        }

        public async Task<IReadOnlyList<string>> TextsOf(uint entry, long group)
        {
            if (!texts.TryGetValue(entry, out var groups))
                groups = texts[entry] = await SmartTexts.Of(reader.database, entry, drafts);
            return groups[group].ToList();
        }
    }

    /// <summary>Writes the actions of an event, and of everything it starts, on one line of time.</summary>
    private sealed class Expansion(Library library, ScriptedScene scene)
    {
        private readonly Dictionary<uint, bool> runs = new();

        public async Task<TimeRange> Add(SmartEvent e, string script, int row, uint self, TimeRange time, bool isOptional, int depth)
        {
            isOptional |= e.Chance is < Always;
            var actions = e.Actions ?? [];
            for (int i = 0; i < actions.Count; ++i)
            {
                if (actions[i].Id == SmartActionType.After)
                    time = time.Later(new TimeRange((int)actions[i].Params[0], (int)actions[i].Params[1]));
                else if (actions[i].Id != SmartActionType.BeginInlineActionList)
                    await Add(actions[i], new ScriptRow(script, row, i), self, time, isOptional, depth);
            }
            return time;
        }

        /// <summary>Each row waits after the one before it.</summary>
        public async Task AddTimedList(long id, uint self, TimeRange time, bool isOptional, int depth)
        {
            var (events, _) = await library.EventsOf(new SmartScriptReference(id, SmartScriptType.TimedActionList));
            if (events.Count == 0)
                scene.Notes.Add($"The timed action list {id} does not exist");
            for (int i = 0; i < events.Count; ++i)
            {
                time = time.Later(new TimeRange((int)events[i].Params[0], (int)events[i].Params[1]));
                time = await Add(events[i], $"{SmartScriptType.TimedActionList} {id}", i, self, time, isOptional, depth);
            }
        }

        private async Task Add(SmartAction action, ScriptRow place, uint self, TimeRange time, bool isOptional, int depth)
        {
            if (depth > MaxDepth)
            {
                scene.Notes.Add("The scripts start each other for ever, the rest is left out");
                return;
            }
            var actor = CreatureOf(action.Source, self);
            switch (action.Id)
            {
                case SmartActionType.CallTimedActionList when actor != 0:
                    await AddTimedList(action.Params[0], actor, time, isOptional, depth + 1);
                    return;
                case SmartActionType.CallRandomTimedActionList when actor != 0:
                    foreach (var list in action.Params.Where(p => p != 0).Distinct())
                        await AddTimedList(list, actor, time, true, depth + 1);
                    return;
                case SmartActionType.CallRandomRangeTimedActionList when actor != 0:
                    for (var list = action.Params[0]; list <= action.Params[1]; ++list)
                        await AddTimedList(list, actor, time, true, depth + 1);
                    return;
                case SmartActionType.SetData:
                    // the editor writes the one who gets it as the source
                    var receiver = action.Target is { Id: not SmartTargetType.None } target ? CreatureOf(target, self) : actor;
                    await Start(receiver, SmartEventType.DataSet, e => e.Params[0] == action.Params[0] && e.Params[1] == action.Params[1], time, isOptional, depth);
                    return;
                case SmartActionType.SetRun:
                    runs[actor] = action.Params[0] != 0;
                    return;
            }
            if (actor == 0)
                return;
            if (await Read(action, actor) is not { } step)
            {
                scene.Notes.Add($"Not compared: {action.Name ?? action.Id.ToString()}");
                return;
            }
            scene.Steps.Add(step with { Place = place, Time = time, IsOptional = isOptional || step.IsOptional });
            if (step.Kind == SceneStepKind.Summon)
                await Start(step.Ids[0], SmartEventType.JustSummoned, _ => true, time, isOptional, depth);
        }

        private async Task Start(uint entry, SmartEventType id, Func<SmartEvent, bool> isIt, TimeRange time, bool isOptional, int depth)
        {
            if (entry == 0)
                return;
            var (events, _) = await library.EventsOf(new SmartScriptReference(entry, SmartScriptType.Creature));
            for (int i = 0; i < events.Count; ++i)
                if (events[i].Id == id && isIt(events[i]))
                    await Add(events[i], $"{SmartScriptType.Creature} {entry}", i, entry, time, isOptional, depth + 1);
        }

        private async Task<ScriptedStep?> Read(SmartAction action, uint actor)
        {
            var step = new ScriptedStep { Place = default, Entry = actor, Time = default, Kind = default };
            var id = (uint)action.Params[0];
            // the one who jumps can carry the place
            var at = action.Target is { Id: SmartTargetType.Position } ? action.Target : action.Source is { X: not (null or 0) } ? action.Source : null;
            ScenePosition? position = at == null ? null : new ScenePosition((float)(at.X ?? 0), (float)(at.Y ?? 0), (float)(at.Z ?? 0));
            switch (action.Id)
            {
                case SmartActionType.Talk:
                    var texts = await library.TextsOf(actor, action.Params[0]);
                    if (texts.Count > 0)
                        return step with { Kind = SceneStepKind.Talk, Texts = texts };
                    scene.Notes.Add($"{actor} says the group {action.Params[0]}, which is not in creature_text");
                    return null;
                case SmartActionType.Emote:
                    return step with { Kind = SceneStepKind.Emote, Ids = [id] };
                case SmartActionType.RandomEmote:
                    return step with { Kind = SceneStepKind.Emote, Ids = [.. action.Params.Where(p => p != 0).Select(p => (uint)p).Distinct()] };
                case SmartActionType.SetEmoteState:
                    return step with { Kind = SceneStepKind.EmoteState, Ids = [id] };
                case SmartActionType.Sound:
                    return step with { Kind = SceneStepKind.Sound, Ids = [id] };
                case SmartActionType.Cast or SmartActionType.SelfCast or SmartActionType.CrossCast or SmartActionType.InvokerCast:
                    return step with { Kind = SceneStepKind.Cast, Ids = [id] };
                case SmartActionType.Summon when position.HasValue:
                    return step with { Kind = SceneStepKind.Summon, Ids = [id], Position = position };
                case SmartActionType.MoveToPosition when position.HasValue:
                    return step with { Kind = SceneStepKind.Move, Position = position, Runs = runs.TryGetValue(actor, out var run) ? run : null, Orientation = at!.O is not (null or 0) ? (float)at.O : null };
                case SmartActionType.Jump when position.HasValue:
                    return step with { Kind = SceneStepKind.Jump, Position = position };
                case SmartActionType.SetOrientation:
                    return step with { Kind = SceneStepKind.Turn, Orientation = action.Target is { Id: SmartTargetType.Position, O: { } o } ? (float)o : null };
                // it stands up, or it is only before the next state
                case SmartActionType.RemoveUnitBytes1 when action.Params[1] == 0:
                    return step with { Kind = SceneStepKind.StandState, Ids = [0], IsOptional = true };
                case SmartActionType.SetUnitBytes1 when action.Params[1] == 0:
                    return step with { Kind = SceneStepKind.StandState, Ids = [id] };
                case SmartActionType.AddNpcFlags:
                    return step with { Kind = SceneStepKind.AddNpcFlags, Ids = [id] };
                case SmartActionType.RemoveNpcFlags:
                    return step with { Kind = SceneStepKind.RemoveNpcFlags, Ids = [id] };
                case SmartActionType.SetFaction:
                    return step with { Kind = SceneStepKind.Faction, Ids = [id] };
                case SmartActionType.Despawn:
                    return step with { Kind = SceneStepKind.Despawn };
                default:
                    return null;
            }
        }

        /// <returns>0 = it is no creature, or not known</returns>
        private static uint CreatureOf(SmartTarget? target, uint self) => target?.Id switch
        {
            null or SmartTargetType.None or SmartTargetType.Self or SmartTargetType.Position => self,
            SmartTargetType.CreatureGuid => (uint)target.Params[1],
            SmartTargetType.ClosestCreature or SmartTargetType.CreatureRange or SmartTargetType.CreatureDistance => (uint)target.Params[0],
            _ => 0
        };
    }
}
