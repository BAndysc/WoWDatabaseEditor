using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using static WDE.PacketViewer.Extraction.Drafts.Models.ScriptJson;

namespace WDE.PacketViewer.Extraction.Verification;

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
    protected abstract Task<IReadOnlyList<SceneDeed>?> OnlyDeedsOf(JsonNode e);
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

    public async Task<ExtendedDrafts> KeepExisting(IReadOnlyList<SniffScriptDraft> drafts)
    {
        var result = new List<SniffScriptDraft>();
        var kept = new List<KeptEvents>();
        var allReplaced = new List<ReplacedEvent>();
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
            var replaced = await RemoveDoneTwice(events, drafted, DeedsOf(ScriptDrafts.Of(drafts), entryOrGuid).ToHashSet());
            allReplaced.AddRange(replaced.Select(e => new ReplacedEvent(entryOrGuid, e)));
            kept.Add(new KeptEvents(entryOrGuid, events.Count, replaced.Count) { InSameMoment = InSameMoment(events, drafted) });
            foreach (var e in drafted)
                events.Add(e!.DeepClone());
            arguments[Script]![Events] = events;
            result.Add(new SniffScriptDraft { Tool = UpdateTool, Arguments = arguments });
        }
        return new ExtendedDrafts(result, kept, allReplaced);
    }

    private const int HitBySpell = (int)EventAiEventType.SpellHit;

    private readonly record struct Moment(int Event, long First = 0, long Second = 0);

    /// <summary>How many of the first parameters tell what the event waits for, e.g. the spell.</summary>
    protected virtual int ParametersOfMoment(int eventType) => eventType == HitBySpell ? 1 : 0;

    /// <summary>The events of so many kinds run when a creature appears.</summary>
    protected virtual bool IsOfSpawn(int eventType) => eventType == (int)EventAiEventType.Spawned;

    /// <summary>The action which keeps a creature alive until its scene comes: it does nothing which could be seen.</summary>
    protected abstract int KeepsAliveAction { get; }

    private bool OnlyPrepares(JsonNode e) => e[Actions] is JsonArray { Count: > 0 } actions && actions.All(a => (int)a![Id]! == KeepsAliveAction);

    private int? InSameMoment(JsonArray events, JsonArray drafted)
    {
        var moments = drafted.Where(e => !OnlyPrepares(e!)).Select(e => MomentOf(e!)).ToHashSet();
        var isAtSpawn = moments.Any(m => IsOfSpawn(m.Event));
        for (int i = 0; i < events.Count; ++i)
            if (MomentOf(events[i]!) is var moment && (isAtSpawn && IsOfSpawn(moment.Event) || ParametersOfMoment(moment.Event) > 0 && moments.Contains(moment)))
                return i;
        return null;
    }

    private Moment MomentOf(JsonNode e)
    {
        var id = (int)e[Id]!;
        var count = ParametersOfMoment(id);
        var values = count == 0 ? default : ParametersOf(e.AsObject());
        return new Moment(id, count > 0 ? values[0] : 0, count > 1 ? values[1] : 0);
    }

    /// <summary>The first line of a scene is often there already, or the credit of its quest, in an event of its own.</summary>
    /// <returns>the places of the removed events</returns>
    private async Task<List<int>> RemoveDoneTwice(JsonArray events, JsonArray drafted, IReadOnlySet<SceneDeed> deeds)
    {
        var moments = drafted.Select(e => MomentOf(e!)).ToHashSet();
        var removed = new List<int>();
        for (int i = events.Count - 1; i >= 0; --i)
            if (moments.Contains(MomentOf(events[i]!)) && await OnlyDeedsOf(events[i]!) is { Count: > 0 } done && done.All(deeds.Contains) && done.Any(d => d.Kind != SceneStepKind.Faction))
            {
                events.RemoveAt(i);
                removed.Add(i);
            }
        return removed;
    }

    /// <returns>empty = there is no such script</returns>
    protected async Task<JsonArray> ReadEvents(object reference) =>
        await ReadScript(GetTool, reference) is { } answer && EventsOf(answer) is { } events ? events.DeepClone().AsArray() : [];

    /// <summary>What the tool returns, without what is only for the reader.</summary>
    /// <returns>null = there is no such script</returns>
    protected async Task<JsonObject?> ReadScript(string tool, object reference)
    {
        try
        {
            var answer = JsonNode.Parse(await tools.Call(tool, reference))!.AsObject();
            RemoveReadable(answer);
            return answer;
        }
        catch (McpNotFoundException) // it does not exist
        {
            return null;
        }
    }

    public virtual Task<NativeDrafts> UseNative(NativeRequest request, IReadOnlyList<SniffScriptDraft> drafts) => Task.FromResult(NativeDrafts.Same(drafts));

    /// <summary>What the creature does without its script, as an event, to correct it like one.</summary>
    /// <returns>null = it is not known</returns>
    protected virtual Task<JsonObject?> EventAt(uint entry, int position) => Task.FromResult<JsonObject?>(null);

    public virtual Task<CorrectedList?> WithWaits(SeenList list) => Task.FromResult<CorrectedList?>(null);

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
            if (taken.Without.Count > 0)
                (e[Actions] as JsonArray)?.RemoveAll(a => IsCast(a) && taken.Without.Contains((uint)SpellOf(a!)));
            if (taken.InsteadOf is { } old)
            {
                var before = events[old]!.AsObject();
                events[old] = Corrected(before, e, taken.Faults, taken.Seen);
                MoveLinesOf(events, before, events[old]!.AsObject());
            }
            else if (taken.Position is { } position && await EventAt((uint)entryOrGuid, position) is { } listed)
                events.Add(Corrected(listed, e, taken.Faults, taken.Seen));
            else
                events.Add(e);
        }
        arguments[Script]![Events] = events;
        return OnlyUsed([.. joined.Select((draft, i) => i == index ? new SniffScriptDraft { Tool = UpdateTool, Arguments = arguments } : draft)]);
    }

    /// <summary>The script can say the line in another group already: then the new text of an event which was not taken is not needed. The same goes for the lists which only such an event starts.</summary>
    protected virtual IReadOnlyList<SniffScriptDraft> OnlyUsed(IReadOnlyList<SniffScriptDraft> drafts) => drafts;

    /// <summary>Many scripts say the line of a spell in an event of its own, with the same health.</summary>
    private void MoveLinesOf(JsonArray events, JsonObject before, JsonObject corrected)
    {
        if ((int)before[Id]! != HealthEvent || (int)corrected[Id]! != HealthEvent)
            return;
        var limit = ParametersOf(corrected)[HighestHealthSlot];
        foreach (var other in events.OfType<JsonObject>())
            if ((int)other[Id]! == HealthEvent && ParametersOf(other).Equals(ParametersOf(before)) && other[Actions] is JsonArray actions && actions.All(a => (int)a![Id]! == SpeakAction))
                other[Params] = ParametersOf(other).With(HighestHealthSlot, limit).ToIndexedJson();
    }

    /// <summary>The event runs only in these difficulties of dungeons.</summary>
    protected virtual void Limit(JsonObject e, DungeonModes modes) => e[Flags] = FlagsOf(e) & ~DifficultyFlags | modes.ToEventFlags();

    private static readonly int DifficultyFlags = DungeonModes.Dungeons.ToEventFlags();

    /// <summary>Of the event, for the reader.</summary>
    private const string Name = "name";
    private const ScriptFaults Times = ScriptFaults.FirstTime | ScriptFaults.Repeat;
    /// <summary>The slots of all events which are compared.</summary>
    protected const int FirstMin = 0;
    private const int RepeatMin = 2;
    /// <summary>So few of them tell only that the times of the user are too narrow.</summary>
    private const int FewTimes = 3;
    /// <summary>So many times longer or shorter is no limit of the same timer.</summary>
    private const int FarFrom = 2;
    /// <summary>One time which is so many times shorter can still be of a timer with a wide range.</summary>
    private const int StillLikely = 4;
    /// <summary>In the flags of an event: whether it repeats.</summary>
    private const int RepeatFlag = 0x1;
    /// <summary>The parameter of a cast action.</summary>
    protected const int CastSpell = 0;

    /// <summary>The event of the user, with what the sniff has something against from the draft.</summary>
    private JsonObject Corrected(JsonObject old, JsonObject draft, ScriptFaults faults, SeenTimes? seen)
    {
        var isOfAggro = IsAggroWithRepeat(old, draft, faults, seen);
        var isOnlyOtherStart = IsOnlyOtherStart(old, draft, faults) && seen?.First != null;
        if ((int)old[Id]! != (int)draft[Id]! && !isOnlyOtherStart && !CanStay(old, draft, faults))
            faults |= ScriptFaults.Moment;
        // the dead have no victim any more, nor any other enemy
        if ((faults & ScriptFaults.Moment) != 0 && (int)draft[Id]! == DeathEvent)
            faults |= ScriptFaults.Target;
        var isSameMoment = (faults & ScriptFaults.Moment) == 0 && HasUsualSlots((int)old[Id]!);
        var result = old.DeepClone().AsObject();
        if (!isSameMoment)
        {
            result[Id] = draft[Id]!.DeepClone();
            result.Remove(Name); // of the old one
            result[Params] = WithOldRepeat(old, draft, faults, seen)?.ToIndexedJson() ?? draft[Params]?.DeepClone();
            if (isOfAggro)
                result[Params] = WithRange(ParametersOf(result), FirstMin, default).ToIndexedJson();
        }
        else if ((faults & Times) != 0)
        {
            var (values, better) = (ParametersOf(old), ParametersOf(draft));
            if ((faults & ScriptFaults.FirstTime) != 0 && HasFirstTime(old) && !IsOnlyOfPauses(values, better, seen))
                values = WithRange(values, FirstMin, isOnlyOtherStart ? Around(seen!.First!.Value) : BetterOf(RangeAt(values, FirstMin), RangeAt(better, FirstMin), seen?.First, seen?.FirstCount ?? 0));
            if ((faults & ScriptFaults.Repeat) != 0)
                values = WithRange(values, RepeatMin, BetterOf(RangeAt(values, RepeatMin), RangeAt(better, RepeatMin), seen?.Repeat, seen?.RepeatCount ?? 0));
            result[Params] = values.ToIndexedJson();
        }
        if (isSameMoment && (faults & ScriptFaults.Health) != 0 && (int)old[Id]! == HealthEvent && seen is { HighestHealth: > 0 and var highest })
            result[Params] = ParametersOf(result).With(HighestHealthSlot, CombatPlanner.HealthLimitFor(highest)).ToIndexedJson();
        if ((faults & ScriptFaults.Phase) != 0)
            result.Remove(PhasesOfEvent);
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

    /// <summary>Only the pauses were seen: they tell nothing against a first time which is not longer than they are.</summary>
    private static bool IsOnlyOfPauses(ScriptParameters old, ScriptParameters draft, SeenTimes? seen) =>
        seen is { First: null, Repeat: not null } && RangeAt(old, FirstMin).Max <= RangeAt(draft, RepeatMin).Max;

    /// <summary>The draft has another event, e.g. the one of the aggro. But the sniff has only the first time of the timer against it: that one gets the seen times.</summary>
    private bool IsOnlyOtherStart(JsonObject old, JsonObject draft, ScriptFaults faults) => (int)old[Id]! != (int)draft[Id]! &&
        (faults & (ScriptFaults.Moment | ScriptFaults.Repeat | ScriptFaults.Health)) == 0 && (faults & ScriptFaults.FirstTime) != 0 && HasRepeat(old);

    /// <summary>The script casts it once, at the beginning of the fight, and the draft again and again. No fight was seen from its beginning, so that one stays.</summary>
    private bool IsAggroWithRepeat(JsonObject old, JsonObject draft, ScriptFaults faults, SeenTimes? seen) => (int)old[Id]! == AggroEvent && (int)draft[Id]! != HealthEvent && HasFirstTime(draft) &&
        (faults & (ScriptFaults.Repeat | ScriptFaults.Moment | ScriptFaults.FirstTime | ScriptFaults.Chance)) == ScriptFaults.Repeat && seen is { FirstCount: 0 } && HasRepeat(draft);

    /// <summary>Without a second cast in the sniff the pauses of the draft are a guess, and the user knows better. So does one whose pauses can be the seen ones.</summary>
    /// <returns>null = the ones of the draft are right</returns>
    private ScriptParameters? WithOldRepeat(JsonObject old, JsonObject draft, ScriptFaults faults, SeenTimes? seen)
    {
        if ((faults & ScriptFaults.Repeat) != 0 || seen is not { } times || !HasUsualSlots((int)old[Id]!) || !HasUsualSlots((int)draft[Id]!))
            return null;
        var values = ParametersOf(draft);
        return RangeAt(ParametersOf(old), RepeatMin) is { Max: > 0 } repeat && RangeAt(values, RepeatMin).Max > 0 &&
               (times.Repeat is not { } pauses || TimerComparison.IsPossible(pauses.Min, repeat)) ? WithRange(values, RepeatMin, repeat) : null;
    }

    private static TimeRange Around(SeenRange seen) => new(TimeRounding.Down(seen.Min), TimeRounding.Up(seen.Max));

    private const ScriptFaults OfActions = ScriptFaults.Chance | ScriptFaults.Target | ScriptFaults.CastFlags | ScriptFaults.Action;
    /// <summary>The slots which mean the same in all events with a timer.</summary>
    private const ScriptFaults InAllTimers = ScriptFaults.Repeat | OfActions;

    /// <summary>The draft has a plain timer when the sniff doesn't tell more. That is no reason to lose the range or the health of the user.</summary>
    private bool CanStay(JsonObject old, JsonObject draft, ScriptFaults faults) =>
        (faults & ScriptFaults.Health) != 0 && (faults & ~(ScriptFaults.Health | OfActions)) == 0 ||
        (faults & ~InAllTimers) == 0 && HasRepeat(old) && HasRepeat(draft) ||
        // (one cast at the beginning tells nothing against a timer whose target is wrong)
        faults != ScriptFaults.None && (faults & ~(ScriptFaults.Target | ScriptFaults.CastFlags)) == 0 && HasRepeat(old) && (int)draft[Id]! == AggroEvent;

    /// <summary>The distance is in the slots of the first time.</summary>
    private bool HasFirstTime(JsonObject e) => (int)e[Id]! != RangeEvent;

    /// <summary>It comes again and again, with the times in the usual slots.</summary>
    private bool HasRepeat(JsonObject e) => HasUsualSlots((int)e[Id]!) && RangeAt(ParametersOf(e), RepeatMin).Max > 0;

    /// <summary>The highest value is in the next slot.</summary>
    protected static TimeRange RangeAt(ScriptParameters values, int slot) => new((int)values[slot], (int)Math.Max(values[slot], values[slot + 1]));

    protected static ScriptParameters WithRange(ScriptParameters values, int slot, TimeRange range) => values.With(slot, range.Min).With(slot + 1, range.Max);

    /// <summary>The times of the user, only wider so that they have what was seen, or the ones of the draft: the draft knows only the sniff.</summary>
    private static TimeRange BetterOf(TimeRange old, TimeRange draft, SeenRange? seen, int count)
    {
        if (seen is not { } times || times.Min >= old.Min && times.Max <= old.Max)
            return draft;
        // (not one of them fits: between them and the times of the user is nothing)
        if (count is > 1 and < FewTimes && (times.Min > old.Max || times.Max < old.Min))
            return Around(times);
        // (one late cast, and what tells that the times of the user are wrong are the fights without one: the shortest time is wrong, too)
        if (count == 1 && times.Min > old.Max && draft.Min <= times.Min && times.Min <= draft.Max && draft.Max <= FarFrom * draft.Min)
            return draft;
        var wider = new TimeRange(Math.Min(old.Min, TimeRounding.Down(times.Min)), Math.Max(old.Max, TimeRounding.Up(times.Max)));
        // (one early cast: the shortest time is wrong, and nothing was seen against the longest one)
        if (count == 1 && times.Max < old.Min && old.Min <= StillLikely * times.Min)
            return wider with { Max = old.Max };
        // (from the one to the other it would be any time)
        if (times.Min > FarFrom * old.Max || FarFrom * times.Max < old.Min)
            return draft.Length < wider.Length ? draft : wider;
        // (the server can be late, but never early: an early one tells only that the shortest time is wrong)
        if (count < FewTimes && times.Min < old.Min && (times.Median ?? times.Min) <= old.Max)
            return wider with { Max = old.Max };
        // (the draft leaves out single long pauses. When most of them fit the times of the user, those are right)
        if (count < FewTimes || wider.Length < draft.Length)
            return wider;
        return times.Median >= old.Min ? draft with { Max = Math.Max(draft.Max, Math.Min(old.Max, TimeRounding.Up(times.Max))) } : draft;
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
    }

    private bool IsCast(JsonNode? action) => action?[Id] is { } id && (int)id == CastAction;
    private static long SpellOf(JsonNode action) => ParametersOf(action.AsObject())[CastSpell];

    /// <summary>The cast of the user, with what is wrong from the draft.</summary>
    protected abstract JsonObject CorrectedCast(JsonObject old, JsonObject draft, ScriptFaults faults);
    protected abstract int CastAction { get; }
    /// <summary>The property of an event with its phases.</summary>
    protected abstract string PhasesOfEvent { get; }
    /// <summary>The event of the health of the creature, and its parameter with the limit.</summary>
    protected abstract int HealthEvent { get; }

    /// <summary>When the victim is so far away.</summary>
    protected abstract int RangeEvent { get; }
    protected abstract int HighestHealthSlot { get; }
    /// <summary>The event of the beginning of a fight.</summary>
    protected abstract int AggroEvent { get; }
    /// <summary>The event of the death of the creature.</summary>
    protected abstract int DeathEvent { get; }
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
