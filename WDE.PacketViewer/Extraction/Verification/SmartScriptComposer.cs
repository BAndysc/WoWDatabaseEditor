using System;
using System.Collections.Generic;
using System.Linq;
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

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "TrinityMaster", "TrinityCata", "Azeroth")]
public class SmartScriptComposer(IMcpToolCaller tools, ISmartScriptDialect dialect) : ScriptComposerBase(tools)
{
    protected override string UpdateTool => ScriptTools.SmartScriptUpdate;
    protected override string GetTool => ScriptTools.SmartScriptGet;
    protected override int SpeakAction => (int)SmartActionType.Talk;
    protected override int KeepsAliveAction => (int)SmartActionType.SetInvincibilityHealth;
    protected override object ReferenceOf(JsonObject arguments) => DraftJson.Read<SmartScriptReference>(arguments.ToJsonString());

    protected override async Task<IReadOnlyList<SceneDeed>?> OnlyDeedsOf(JsonNode e)
    {
        var deeds = new List<SceneDeed>();
        foreach (var action in ActionsOf(e))
            // (also what it does later)
            if (action.Id == SmartActionType.CallTimedActionList)
            {
                foreach (var ofList in (await ReadEvents(new SmartScriptReference(action.Params[0], SmartScriptType.TimedActionList))).SelectMany(step => ActionsOf(step!)))
                    if (DeedOf(ofList) is { } later)
                        deeds.Add(later);
                    else
                        return null;
            }
            else if (DeedOf(action) is { } deed)
                deeds.Add(deed);
            else
                return null;
        return deeds;
    }

    private static readonly string ListPrefix = $"{SmartScriptType.TimedActionList} ";

    public override async Task<CorrectedList?> WithWaits(SeenList list)
    {
        if (!list.Script.StartsWith(ListPrefix, StringComparison.Ordinal) || !long.TryParse(list.Script.AsSpan(ListPrefix.Length), out var id))
            return null;
        var events = await ReadEvents(new SmartScriptReference(id, SmartScriptType.TimedActionList));
        var rows = SplitRows(events, list.Rows);
        var changes = ListWaits.Correct([.. events.Select(e => RangeAt(ParametersOf(e!.AsObject()), FirstMin))], list with { Rows = rows.Seen });
        if (changes.Count == 0)
            return null;
        var before = StartsOf(events);
        foreach (var change in changes)
            events[change.Row]![Params] = WithRange(ParametersOf(events[change.Row]!.AsObject()), FirstMin, change.After).ToIndexedJson();
        var pauses = LongerPauses(events, before);
        // (the reference and the script are the arguments of the update tool)
        var arguments = DraftJson.ToJson(new SmartScriptReference(id, SmartScriptType.TimedActionList));
        arguments[Script] = new JsonObject { [Events] = events };
        return new CorrectedList(list.Script, new SniffScriptDraft { Tool = UpdateTool, Arguments = arguments }, [.. changes.Select(OfOldRow)], [.. pauses.Select(OfOldRow)]);

        // (the reader knows the list as it was)
        CorrectedWait OfOldRow(CorrectedWait change) => change with { Row = rows.OldRows[change.Row], IsSplit = change.Row > 0 && rows.OldRows[change.Row - 1] == rows.OldRows[change.Row] };
    }

    /// <param name="Seen">with the places in the split list</param>
    /// <param name="OldRows">of each row, the one from which it is</param>
    private readonly record struct SplitList(IReadOnlyList<SeenRow> Seen, IReadOnlyList<int> OldRows);

    /// <summary>Actions with the same time are one row. The ones which were seen later need a wait of their own.</summary>
    /// <param name="events">of the list, they are split</param>
    /// <param name="seen">all actions which were seen</param>
    private static SplitList SplitRows(JsonArray events, IReadOnlyList<SeenRow> seen)
    {
        var (split, oldRows, places) = (new List<JsonNode>(), new List<int>(), new List<SeenRow>());
        for (int row = 0; row < events.Count; ++row)
        {
            var e = events[row]!;
            split.Add(e);
            oldRows.Add(row);
            var ofRow = seen.Where(s => s.Row == row).OrderBy(s => s.Action).ToList();
            if (ofRow.Count == 0)
                continue;
            places.Add(ofRow[0] with { Row = split.Count - 1 });
            // (with a wait between them they have their own times already)
            if (ActionsOf(e).Any(a => a.Id >= SmartActionType.AfterMovement))
                continue;
            var (last, taken) = (ofRow[0], 0);
            foreach (var later in ofRow.Where(s => s.SeenMs - ofRow[0].SeenMs > SceneVerifier.TimeTolerance))
            {
                if (later.SeenMs - last.SeenMs <= SceneVerifier.TimeTolerance)
                    continue;
                var actions = split[^1][Actions]!.AsArray();
                var rest = split[^1].DeepClone();
                rest[Actions] = new JsonArray([.. actions.Skip(later.Action - taken).Select(a => a!.DeepClone())]);
                rest[Params] = WithRange(ParametersOf(rest.AsObject()), FirstMin, default).ToIndexedJson();
                while (actions.Count > later.Action - taken)
                    actions.RemoveAt(actions.Count - 1);
                (last, taken) = (later, later.Action);
                split.Add(rest);
                oldRows.Add(row);
                places.Add(later with { Row = split.Count - 1 });
            }
        }
        events.Clear();
        foreach (var e in split)
            events.Add(e);
        return new SplitList(places, oldRows);
    }

    /// <summary>When the rows of a list run, in milliseconds from its start.</summary>
    private static int[] StartsOf(JsonArray events)
    {
        var starts = new int[events.Count];
        for (int i = 0; i < events.Count; ++i)
            starts[i] = (i == 0 ? 0 : starts[i - 1]) + RangeAt(ParametersOf(events[i]!.AsObject()), FirstMin).Middle;
        return starts;
    }

    /// <summary>The creature must not walk on while its list still runs, when it waited for the end of it before.</summary>
    /// <param name="events">of the list, they get the longer pauses</param>
    /// <param name="startsBefore">of the events, with the old waits</param>
    private static List<CorrectedWait> LongerPauses(JsonArray events, int[] startsBefore)
    {
        var starts = StartsOf(events);
        var changes = new List<CorrectedWait>();
        for (int i = 0; i < events.Count; ++i)
            foreach (var action in events[i]![Actions]!.AsArray().OfType<JsonObject>().Where(a => (int)a[Id]! == (int)SmartActionType.WaypointPause))
            {
                var parameters = ParametersOf(action);
                int before = (int)parameters[0], needed = starts[^1] - starts[i];
                if (before >= needed || before < startsBefore[^1] - startsBefore[i])
                    continue;
                action[Params] = parameters.With(0, needed).ToIndexedJson();
                changes.Add(new CorrectedWait(i, new TimeRange(before, before), new TimeRange(needed, needed)));
            }
        return changes;
    }

    private static IReadOnlyList<SmartAction> ActionsOf(JsonNode e) => DraftJson.Read<SmartEvent>(e.ToJsonString()).Actions ?? [];

    /// <summary>The menu and its option.</summary>
    private const int ParametersOfGossip = 2, ParametersOfPoint = 2, ParametersOfData = 2;

    protected override int ParametersOfMoment(int eventType) => (SmartEventType)eventType switch
    {
        SmartEventType.AcceptedQuest or SmartEventType.RewardQuest => 1,
        SmartEventType.GossipSelect => ParametersOfGossip,
        SmartEventType.WaypointReached or SmartEventType.WaypointEnded or SmartEventType.MovementPathReached or SmartEventType.MovementPathEnded => ParametersOfPoint,
        SmartEventType.DataSet => ParametersOfData,
        SmartEventType.ReceiveEmote or SmartEventType.AreaTrigger or SmartEventType.TimedEventTriggered => 1,
        _ => base.ParametersOfMoment(eventType)
    };

    protected override bool IsOfSpawn(int eventType) =>
        (SmartEventType)eventType is SmartEventType.AiInit or SmartEventType.Respawn or SmartEventType.Reset or SmartEventType.JustSummoned or SmartEventType.JustCreated;

    protected override void Limit(JsonObject e, DungeonModes modes)
    {
        if (dialect.ListsDifficulties)
            e[Difficulties] = new JsonArray([.. modes.ToDifficulties().Select(d => JsonValue.Create(d))]);
        else
            base.Limit(e, modes);
    }

    protected override IReadOnlyList<SniffScriptDraft> OnlyUsed(IReadOnlyList<SniffScriptDraft> drafts)
    {
        var started = ScriptDrafts.Of(drafts).Of<SmartScriptDraft>(ScriptTools.SmartScriptUpdate).SelectMany(d => d.Script.Events).SelectMany(e => e.Actions ?? [])
            .SelectMany(a => a.StartedLists()).ToHashSet();
        drafts = [.. drafts.Where(draft => !IsList(draft) || started.Contains((long)draft.ToJson()[EntryOrGuid]!))];
        var said = ScriptDrafts.Of(drafts).Of<SmartScriptDraft>(ScriptTools.SmartScriptUpdate).SelectMany(d => d.Script.Events).SelectMany(e => e.Actions ?? [])
            .Where(a => a.Id == SmartActionType.Talk).Select(a => a.Params[0]).ToHashSet();
        return [.. drafts.Select(draft => WithTextsOf(said, draft)).OfType<SniffScriptDraft>()];
    }

    private bool IsList(SniffScriptDraft draft) => draft.Tool == UpdateTool && !CanExist(draft.ToJson());

    /// <returns>null = nothing is left of the draft</returns>
    private static SniffScriptDraft? WithTextsOf(IReadOnlySet<long> groups, SniffScriptDraft draft)
    {
        var rows = ScriptDrafts.Of([draft]).RowsOf<CreatureTextRow>(CreatureTextRow.Table).ToList();
        var used = rows.Where(row => groups.Contains(row.Group)).ToList();
        return used.Count == rows.Count ? draft : used.Count == 0 ? null : SniffScriptDraft.Insert<CreatureTextRow>(CreatureTextRow.Table, used);
    }

    protected override string PhasesOfEvent => ScriptJson.Phases;
    protected override int HealthEvent => (int)SmartEventType.Health;

    protected override int RangeEvent => (int)SmartEventType.Range;
    protected override int HighestHealthSlot => 1;
    protected override int AggroEvent => (int)SmartEventType.Aggro;
    protected override int DeathEvent => (int)SmartEventType.Death;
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

    private static readonly SceneDeed EndOfFight = new(SceneStepKind.Attack, -1);

    /// <returns>null = another creature does it, or it can't be compared</returns>
    private static SceneDeed? DeedOf(SmartAction action) => action.Id switch
    {
        SmartActionType.CallKilledMonster => new SceneDeed(SceneStepKind.KillCredit, action.Params[0]),
        SmartActionType.CallEventHappens or SmartActionType.CompleteQuest => new SceneDeed(SceneStepKind.CompleteQuest, action.Params[0]),
        _ when action.Source.SpeakerOf(0) != 0 => null,
        SmartActionType.Talk => new SceneDeed(SceneStepKind.Talk, action.Params[0]),
        SmartActionType.SetOrientation => new SceneDeed(SceneStepKind.Turn),
        SmartActionType.Despawn => new SceneDeed(SceneStepKind.Despawn),
        // (another faction can be friendly as well)
        SmartActionType.SetFaction => new SceneDeed(SceneStepKind.Faction),
        SmartActionType.UpdateTemplate => new SceneDeed(SceneStepKind.UpdateTemplate, action.Params[0]),
        SmartActionType.CombatStop or SmartActionType.AutoAttack when action.Params[0] == 0 => EndOfFight,
        _ => null
    };

    protected override bool CanExist(JsonObject arguments) => DraftJson.Read<SmartScriptReference>(arguments.ToJsonString()).ScriptType != SmartScriptType.TimedActionList;
    protected override JsonArray? EventsOf(JsonObject answer) => answer[Events]?.AsArray();
}
