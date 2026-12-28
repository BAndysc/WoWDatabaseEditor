using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using static WDE.PacketViewer.Extraction.Drafts.Models.ScriptJson;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Puts scripts together for the update tool of the core. The events are not read into the typed models: they
/// can have things which the models don't know, and nothing of the script of the user can be lost.</summary>
[NonUniqueProvider]
public interface ISniffScriptComposer
{
    /// <summary>One draft per script instead of several which would replace each other.</summary>
    IReadOnlyList<SniffScriptDraft> Join(IReadOnlyList<SniffScriptDraft> drafts);

    /// <summary>The update tools replace whole scripts: the events which the creatures have already come before the ones of the drafts.</summary>
    /// <returns>the drafts, and the creatures which had events</returns>
    Task<(IReadOnlyList<SniffScriptDraft> Drafts, IReadOnlyList<KeptEvents> Kept)> KeepExisting(IReadOnlyList<SniffScriptDraft> drafts);

    /// <summary>The script of the creature with the planned events of the draft. Other drafts (texts) are kept.</summary>
    Task<IReadOnlyList<SniffScriptDraft>> Merge(long entryOrGuid, IReadOnlyList<SniffScriptDraft> joined, MergePlan plan);
}

/// <summary>What a creature does itself in a script, without the time.</summary>
/// <param name="Kind">of the step</param>
/// <param name="Id">the text or the creature of the credit, 0 = the kind tells enough</param>
public readonly record struct SceneDeed(SceneStepKind Kind, long Id = 0);

/// <summary>So many events of the script of a creature were put before a draft.</summary>
/// <param name="EntryOrGuid">the creature</param>
/// <param name="Count">of the events</param>
/// <param name="Replaced">the others: they only do what the draft does as well, when the same happens</param>
public readonly record struct KeptEvents(long EntryOrGuid, int Count, int Replaced = 0);

public abstract class ScriptComposerBase(IMcpToolCaller tools) : ISniffScriptComposer
{
    /// <summary>Only for the reader, the update tools don't take them.</summary>
    private static readonly string[] OnlyForReading = ["readable", "line"];
    private static readonly string[] OnlyWithValue = [Params, Chance, Flags, Actions];

    protected abstract string UpdateTool { get; }
    protected abstract string GetTool { get; }
    /// <summary>What the get tool takes, for the arguments of the update tool.</summary>
    protected abstract object ReferenceOf(JsonObject arguments);
    /// <summary>The action of the core which says something.</summary>
    protected abstract int SpeakAction { get; }
    /// <summary>Not e.g. a timed list.</summary>
    protected virtual bool CanExist(JsonObject arguments) => true;
    /// <summary>What an event does, null = also something which can't be compared.</summary>
    protected abstract IReadOnlyList<SceneDeed>? OnlyDeedsOf(JsonNode e);
    /// <summary>What the creature does in the drafts.</summary>
    protected abstract IEnumerable<SceneDeed> DeedsOf(ScriptDrafts drafts, long entryOrGuid);
    /// <summary>In the answer of the get tool.</summary>
    protected abstract JsonArray? EventsOf(JsonObject answer);

    public IReadOnlyList<SniffScriptDraft> Join(IReadOnlyList<SniffScriptDraft> drafts)
    {
        var result = new List<SniffScriptDraft>();
        var scripts = new Dictionary<string, JsonArray>();
        foreach (var draft in drafts)
        {
            if (draft.Tool != UpdateTool)
            {
                result.Add(draft);
                continue;
            }
            var arguments = draft.ToJson();
            var events = arguments[Script]![Events]!.AsArray();
            var key = $"{arguments[EntryOrGuid]} {arguments[ScriptType]}";
            if (scripts.TryGetValue(key, out var first))
            {
                foreach (var e in events)
                    first.Add(e!.DeepClone());
                continue;
            }
            scripts[key] = events;
            result.Add(new SniffScriptDraft { Tool = UpdateTool, Arguments = arguments });
        }
        return result;
    }

    public async Task<(IReadOnlyList<SniffScriptDraft> Drafts, IReadOnlyList<KeptEvents> Kept)> KeepExisting(IReadOnlyList<SniffScriptDraft> drafts)
    {
        var result = new List<SniffScriptDraft>();
        var kept = new List<KeptEvents>();
        foreach (var draft in drafts)
        {
            var arguments = draft.ToJson();
            // the ids of timed lists are new ones
            if (draft.Tool != UpdateTool || !CanExist(arguments))
            {
                result.Add(draft);
                continue;
            }
            var entryOrGuid = (long)arguments[EntryOrGuid]!;
            var events = await ReadEvents(ReferenceOf(arguments));
            var drafted = arguments[Script]![Events]!.AsArray();
            var replaced = RemoveDoneTwice(events, drafted, DeedsOf(ScriptDrafts.Of(drafts), entryOrGuid).ToHashSet());
            if (events.Count + replaced > 0)
                kept.Add(new KeptEvents(entryOrGuid, events.Count, replaced));
            foreach (var e in drafted)
                events.Add(e!.DeepClone());
            arguments[Script]![Events] = events;
            result.Add(new SniffScriptDraft { Tool = UpdateTool, Arguments = arguments });
        }
        return (result, kept);
    }

    private const int HitBySpell = (int)EventAiEventType.SpellHit;

    /// <summary>The event, and the spell when it is one.</summary>
    private static (int Event, long Spell) MomentOf(JsonNode e) => (int)e[Id]! is var id && id == HitBySpell ? (id, ParametersOf(e.AsObject())[0]) : (id, 0);

    /// <summary>The first line of a scene is often there already, or the credit of its quest, in an event of its own.</summary>
    private int RemoveDoneTwice(JsonArray events, JsonArray drafted, IReadOnlySet<SceneDeed> deeds)
    {
        var moments = drafted.Select(e => MomentOf(e!)).ToHashSet();
        var removed = 0;
        for (int i = events.Count - 1; i >= 0; --i)
            if (moments.Contains(MomentOf(events[i]!)) && OnlyDeedsOf(events[i]!) is { Count: > 0 } done && done.All(deeds.Contains))
            {
                events.RemoveAt(i);
                removed++;
            }
        return removed;
    }

    private async Task<JsonArray> ReadEvents(object reference)
    {
        JsonArray? events;
        try
        {
            events = EventsOf(JsonNode.Parse(await tools.Call(GetTool, reference))!.AsObject())?.DeepClone().AsArray();
        }
        catch (McpNotFoundException) // it has no script
        {
            return [];
        }
        foreach (var e in events ?? [])
            RemoveReadable(e);
        return events ?? [];
    }

    public async Task<IReadOnlyList<SniffScriptDraft>> Merge(long entryOrGuid, IReadOnlyList<SniffScriptDraft> joined, MergePlan plan)
    {
        var index = joined.ToList().FindIndex(d => d.Tool == UpdateTool && (long)d.ToJson()[EntryOrGuid]! == entryOrGuid);
        if (index == -1)
            return joined;
        var arguments = joined[index].ToJson();
        var drafted = arguments[Script]![Events]!.AsArray();
        var events = await ReadEvents(ReferenceOf(arguments));
        // (first, the added events come after the ones which are there)
        foreach (var lines in plan.Lines)
            foreach (var action in drafted[lines.Draft]![Actions]!.AsArray().Where(a => (int)a![Id]! == SpeakAction))
                events[lines.Event]![Actions]!.AsArray().Add(action!.DeepClone());
        foreach (var limited in plan.Limited)
            Limit(events[limited.Event]!.AsObject(), limited.Modes);
        foreach (var taken in plan.Taken)
        {
            var e = drafted[taken.Draft]!.DeepClone().AsObject();
            if (taken.InsteadOf is { } old)
                events[old] = Corrected(events[old]!.AsObject(), e, taken.Faults, taken.Seen);
            else
                events.Add(e);
        }
        arguments[Script]![Events] = events;
        return [.. joined.Select((draft, i) => i == index ? new SniffScriptDraft { Tool = UpdateTool, Arguments = arguments } : draft)];
    }

    /// <summary>The event runs only in these difficulties of dungeons.</summary>
    protected virtual void Limit(JsonObject e, DungeonModes modes) => e[Flags] = FlagsOf(e) & ~DifficultyFlags | modes.ToEventFlags();

    private static readonly int DifficultyFlags = DungeonModes.Dungeons.ToEventFlags();

    /// <summary>Of the event, for the reader.</summary>
    private const string Name = "name";
    private const ScriptFaults Times = ScriptFaults.FirstTime | ScriptFaults.Repeat;
    /// <summary>The slots of all events which are compared.</summary>
    private const int FirstMin = 0, RepeatMin = 2;
    /// <summary>So few of them tell only that the times of the user are too narrow.</summary>
    private const int FewTimes = 3;
    /// <summary>In the flags of an event: whether it repeats.</summary>
    private const int RepeatFlag = 0x1;
    /// <summary>The parameter of a cast action.</summary>
    protected const int CastSpell = 0;

    /// <summary>The event of the user, with what the sniff has something against from the draft.</summary>
    private JsonObject Corrected(JsonObject old, JsonObject draft, ScriptFaults faults, SeenTimes? seen)
    {
        if ((int)old[Id]! != (int)draft[Id]! && !CanStay(old, draft, faults))
            faults |= ScriptFaults.Moment;
        var isSameMoment = (faults & ScriptFaults.Moment) == 0 && HasUsualSlots((int)old[Id]!);
        var result = old.DeepClone().AsObject();
        if (!isSameMoment)
        {
            result[Id] = draft[Id]!.DeepClone();
            result.Remove(Name); // of the old one
            result[Params] = draft[Params]?.DeepClone();
        }
        else if ((faults & Times) != 0)
        {
            var (values, better) = (ParametersOf(old), ParametersOf(draft));
            if ((faults & ScriptFaults.FirstTime) != 0)
                values = WithRange(values, FirstMin, BetterOf(RangeAt(values, FirstMin), RangeAt(better, FirstMin), seen?.First, seen?.FirstCount ?? 0));
            if ((faults & ScriptFaults.Repeat) != 0)
                values = WithRange(values, RepeatMin, BetterOf(RangeAt(values, RepeatMin), RangeAt(better, RepeatMin), seen?.Repeat, seen?.RepeatCount ?? 0));
            result[Params] = values.ToIndexedJson();
        }
        if (!isSameMoment || (faults & ScriptFaults.Repeat) != 0)
            result[Flags] = (FlagsOf(old) & ~RepeatFlag | FlagsOf(draft) & ~DifficultyFlags) is not 0 and var flags ? flags : null;
        if (!isSameMoment || (faults & ScriptFaults.Chance) != 0)
            result[Chance] = draft[Chance]?.DeepClone();
        if (!isSameMoment || (faults & (ScriptFaults.Target | ScriptFaults.CastFlags | ScriptFaults.Action)) != 0 || faults == ScriptFaults.None)
            result[Actions] = CorrectedActions(old, draft, faults);
        foreach (var name in OnlyWithValue.Where(name => result[name] == null))
            result.Remove(name);
        return result;
    }

    /// <summary>The slots which mean the same in all events with a timer.</summary>
    private const ScriptFaults InAllTimers = ScriptFaults.Repeat | ScriptFaults.Chance | ScriptFaults.Target | ScriptFaults.CastFlags | ScriptFaults.Action;

    /// <summary>The draft has a plain timer when the sniff doesn't tell more. That is no reason to lose the range or the health of the user.</summary>
    private bool CanStay(JsonObject old, JsonObject draft, ScriptFaults faults) => (faults & ~InAllTimers) == 0 && HasUsualSlots((int)old[Id]!) && HasUsualSlots((int)draft[Id]!) &&
        RangeAt(ParametersOf(old), RepeatMin).Max > 0 && RangeAt(ParametersOf(draft), RepeatMin).Max > 0;

    /// <summary>The highest value is in the next slot.</summary>
    private static TimeRange RangeAt(ScriptParameters values, int slot) => new((int)values[slot], (int)Math.Max(values[slot], values[slot + 1]));

    private static ScriptParameters WithRange(ScriptParameters values, int slot, TimeRange range) => values.With(slot, range.Min).With(slot + 1, range.Max);

    /// <summary>The times of the user, only wider so that they have what was seen, or the ones of the draft: the draft knows only the sniff.</summary>
    private static TimeRange BetterOf(TimeRange old, TimeRange draft, TimeRange? seen, int count)
    {
        if (seen is not { } times || times.Min >= old.Min && times.Max <= old.Max)
            return draft;
        var wider = new TimeRange(Math.Min(old.Min, TimeRounding.Down(times.Min)), Math.Max(old.Max, TimeRounding.Up(times.Max)));
        return count < FewTimes || wider.Max - wider.Min < draft.Max - draft.Min ? wider : draft;
    }

    private JsonArray? CorrectedActions(JsonObject old, JsonObject draft, ScriptFaults faults)
    {
        var actions = draft[Actions]?.DeepClone().AsArray();
        if (actions == null || old[Actions] is not JsonArray before)
            return actions;
        var hasOtherSpell = (faults & ScriptFaults.Action) != 0;
        foreach (var cast in before.Where(IsCast))
            for (int i = 0; i < actions.Count; ++i)
                if (IsCast(actions[i]) && (hasOtherSpell || SpellOf(actions[i]!) == SpellOf(cast!)))
                {
                    actions[i] = CorrectedCast(cast!.AsObject(), actions[i]!.AsObject(), faults);
                    break;
                }
        return actions;

        bool IsCast(JsonNode? action) => action?[Id] is { } id && (int)id == CastAction;
        long SpellOf(JsonNode action) => ParametersOf(action.AsObject())[CastSpell];
    }

    /// <summary>The cast of the user, with what is wrong from the draft.</summary>
    protected abstract JsonObject CorrectedCast(JsonObject old, JsonObject draft, ScriptFaults faults);
    protected abstract int CastAction { get; }
    /// <summary>The first time and the pauses of the event are where nearly all of them have them.</summary>
    protected abstract bool HasUsualSlots(int eventType);

    protected static ScriptParameters ParametersOf(JsonObject o) => o[Params] is { } values ? DraftJson.Read<ScriptParameters>(values.ToJsonString()) : default;

    private static int FlagsOf(JsonObject e) => e[Flags] is { } flags ? (int)flags : 0;

    private static void RemoveReadable(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var name in OnlyForReading)
                    o.Remove(name);
                foreach (var (_, child) in o)
                    RemoveReadable(child);
                break;
            case JsonArray array:
                foreach (var child in array)
                    RemoveReadable(child);
                break;
        }
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
public class EventAiComposer(IMcpToolCaller tools) : ScriptComposerBase(tools)
{
    protected override string UpdateTool => ScriptTools.EventAiUpdate;
    protected override string GetTool => ScriptTools.EventAiGet;
    protected override int SpeakAction => (int)EventAiActionType.Text;
    protected override object ReferenceOf(JsonObject arguments) => new EventAiReference((long)arguments[EntryOrGuid]!);

    protected override IReadOnlyList<SceneDeed>? OnlyDeedsOf(JsonNode e)
    {
        var deeds = new List<SceneDeed>();
        foreach (var action in DraftJson.Read<EventAiEvent>(e.ToJsonString()).Actions ?? [])
            switch (action.Id)
            {
                case EventAiActionType.None:
                    break;
                case EventAiActionType.Text:
                    deeds.AddRange(action.Params.Where(text => text != 0).Select(text => new SceneDeed(SceneStepKind.Talk, text)));
                    break;
                case EventAiActionType.KillCredit:
                    deeds.Add(new SceneDeed(SceneStepKind.KillCredit, action.Params[0]));
                    break;
                case EventAiActionType.SetFacing:
                    deeds.Add(new SceneDeed(SceneStepKind.Turn));
                    break;
                case EventAiActionType.Despawn:
                    deeds.Add(new SceneDeed(SceneStepKind.Despawn));
                    break;
                default:
                    return null;
            }
        return deeds;
    }

    protected override int CastAction => (int)EventAiActionType.Cast;
    // (other events with a range have their pauses there, too, but their first slots are something else, and nothing says that these are wrong)
    protected override bool HasUsualSlots(int eventType) => true;

    protected override JsonObject CorrectedCast(JsonObject old, JsonObject draft, ScriptFaults faults)
    {
        const int target = 1, flags = 2;
        var (values, better) = (ParametersOf(old), ParametersOf(draft));
        values = values.With(CastSpell, better[CastSpell]);
        if ((faults & ScriptFaults.Target) != 0 || (faults & ScriptFaults.Moment) != 0 && (IsOfEvent(values[target]) || IsOfEvent(better[target])))
            values = values.With(target, better[target]);
        if ((faults & ScriptFaults.CastFlags) != 0)
            values = values.With(flags, better[flags]);
        else if ((faults & ScriptFaults.Moment) != 0) // e.g. the dead cast only what is triggered
            values = values.With(flags, values[flags] | better[flags]);
        var result = old.DeepClone().AsObject();
        result[Params] = values.ToIndexedJson();
        return result;

        // it is somebody else in every kind of event
        static bool IsOfEvent(long who) => (EventAiTarget)who is EventAiTarget.EventTarget or EventAiTarget.Invoker;
    }

    protected override IEnumerable<SceneDeed> DeedsOf(ScriptDrafts drafts, long entryOrGuid) => drafts.Of<DbScriptDraft>(ScriptTools.DbScriptUpdate).SelectMany(d => d.Rows)
        // (it is the target of a relay which the player starts)
        .Where(row => row.Source != DbScriptObject.Buddy).SelectMany(DeedsOf);

    private static IEnumerable<SceneDeed> DeedsOf(DbScriptRow row) => row.Command switch
    {
        DbScriptCommand.Talk => DbScriptSceneReader.TextIdsOf(row).Select(text => new SceneDeed(SceneStepKind.Talk, text)),
        DbScriptCommand.KillCredit => [new SceneDeed(SceneStepKind.KillCredit, (long)row[DbScriptParameters.Creature])],
        DbScriptCommand.Face => [new SceneDeed(SceneStepKind.Turn)],
        DbScriptCommand.Despawn when row.Target != DbScriptObject.Buddy => [new SceneDeed(SceneStepKind.Despawn)],
        _ => []
    };

    protected override JsonArray? EventsOf(JsonObject answer) => answer[Script]?[Events]?.AsArray();
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "TrinityMaster", "TrinityCata", "Azeroth")]
public class SmartScriptComposer(IMcpToolCaller tools, ISmartScriptDialect dialect) : ScriptComposerBase(tools)
{
    protected override string UpdateTool => ScriptTools.SmartScriptUpdate;
    protected override string GetTool => ScriptTools.SmartScriptGet;
    protected override int SpeakAction => (int)SmartActionType.Talk;
    protected override object ReferenceOf(JsonObject arguments) => DraftJson.Read<SmartScriptReference>(arguments.ToJsonString());

    protected override IReadOnlyList<SceneDeed>? OnlyDeedsOf(JsonNode e)
    {
        var deeds = (DraftJson.Read<SmartEvent>(e.ToJsonString()).Actions ?? []).Select(DeedOf).ToList();
        return deeds.Contains(null) ? null : [.. deeds.OfType<SceneDeed>()];
    }

    protected override void Limit(JsonObject e, DungeonModes modes)
    {
        if (dialect.ListsDifficulties)
            e[Difficulties] = new JsonArray([.. modes.ToDifficulties().Select(d => JsonValue.Create(d))]);
        else
            base.Limit(e, modes);
    }

    protected override int CastAction => (int)SmartActionType.Cast;
    // (its slots are not the same on all cores)
    protected override bool HasUsualSlots(int eventType) => eventType != (int)SmartEventType.FriendlyHealth;

    protected override JsonObject CorrectedCast(JsonObject old, JsonObject draft, ScriptFaults faults)
    {
        const int flags = 1;
        var (values, better) = (ParametersOf(old), ParametersOf(draft));
        values = values.With(CastSpell, better[CastSpell]);
        if ((faults & ScriptFaults.CastFlags) != 0)
            values = values.With(flags, better[flags]);
        else if ((faults & ScriptFaults.Moment) != 0) // e.g. the dead cast only what is triggered
            values = values.With(flags, values[flags] | better[flags]);
        var result = old.DeepClone().AsObject();
        result[Params] = values.ToIndexedJson();
        if (draft[Target] is { } target && ((faults & ScriptFaults.Target) != 0 || (faults & ScriptFaults.Moment) != 0 && (IsOfEvent(old[Target]) || IsOfEvent(target))))
            result[Target] = target.DeepClone();
        return result;

        // it is somebody else in every kind of event
        static bool IsOfEvent(JsonNode? target) => target?[Id] is { } id && (int)id == (int)SmartTargetType.Invoker;
    }

    protected override IEnumerable<SceneDeed> DeedsOf(ScriptDrafts drafts, long entryOrGuid) => drafts.Of<SmartScriptDraft>(ScriptTools.SmartScriptUpdate)
        .Where(d => d.EntryOrGuid == entryOrGuid && d.ScriptType == SmartScriptType.Creature).SelectMany(d => d.Script.Events).SelectMany(e => e.Actions ?? []).Select(DeedOf).OfType<SceneDeed>();

    /// <returns>null = another creature does it, or it can't be compared</returns>
    private static SceneDeed? DeedOf(SmartAction action) => action.Id switch
    {
        SmartActionType.CallKilledMonster => new SceneDeed(SceneStepKind.KillCredit, action.Params[0]),
        _ when action.Source.SpeakerOf(0) != 0 => null,
        SmartActionType.Talk => new SceneDeed(SceneStepKind.Talk, action.Params[0]),
        SmartActionType.SetOrientation => new SceneDeed(SceneStepKind.Turn),
        SmartActionType.Despawn => new SceneDeed(SceneStepKind.Despawn),
        _ => null
    };

    protected override bool CanExist(JsonObject arguments) => DraftJson.Read<SmartScriptReference>(arguments.ToJsonString()).ScriptType != SmartScriptType.TimedActionList;
    protected override JsonArray? EventsOf(JsonObject answer) => answer[Events]?.AsArray();
}
