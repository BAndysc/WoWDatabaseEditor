using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using static WDE.PacketViewer.Extraction.Drafts.Models.ScriptJson;

namespace WDE.PacketViewer.Extraction.Verification;

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
public class EventAiComposer(IMcpToolCaller tools, ICachedDatabaseProvider database, IMySqlExecutor executor, IDbcSpellService spells) : ScriptComposerBase(tools)
{
    private readonly MangosSpellLists lists = new(executor);

    public override Task<NativeDrafts> UseNative(NativeRequest request, IReadOnlyList<SniffScriptDraft> drafts) =>
        new SpellListWriter(lists, spells, database.GetCachedCreatureTemplate(request.Entry)?.Name ?? $"Creature {request.Entry}").Move(request, drafts);

    protected override async Task<JsonObject?> EventAt(uint entry, int position) =>
        (await lists.Find(entry, ScriptDrafts.None))?.Rows.FirstOrDefault(r => r.Position == position) is { } row && SpellListSpells.AsEvent(row) is { } e ? DraftJson.ToJson(e) : null;

    public override async Task<CorrectedList?> WithWaits(SeenList list)
    {
        if (Enum.GetValues<DbScriptTable>().Where(t => list.Script.StartsWith($"{t.TableName()} ", StringComparison.Ordinal)).Cast<DbScriptTable?>().FirstOrDefault() is not { } table
            || !long.TryParse(list.Script.AsSpan(table.TableName().Length + 1), out var id))
            return null;
        var script = new DbScriptReference(table, id);
        if (await ReadScript(ScriptTools.DbScriptGet, script) is not { } read || read[Rows] is not JsonArray rows || DbScriptWaits.Correct(rows, list) is not { Count: > 0 } changes)
            return null;
        var arguments = DraftJson.ToJson(script);
        arguments[Rows] = rows.DeepClone();
        return new CorrectedList(list.Script, new SniffScriptDraft { Tool = ScriptTools.DbScriptUpdate, Arguments = arguments }, changes, []);
    }

    protected override string UpdateTool => ScriptTools.EventAiUpdate;
    protected override string GetTool => ScriptTools.EventAiGet;
    protected override int SpeakAction => (int)EventAiActionType.Text;
    protected override int KeepsAliveAction => (int)EventAiActionType.PreventDeath;
    protected override object ReferenceOf(JsonObject arguments) => new EventAiReference((long)arguments[EntryOrGuid]!);

    protected override Task<IReadOnlyList<SceneDeed>?> OnlyDeedsOf(JsonNode e) => Task.FromResult(DeedsOfEvent(e));

    private static IReadOnlyList<SceneDeed>? DeedsOfEvent(JsonNode e)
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
                case EventAiActionType.QuestEvent or EventAiActionType.QuestEventForAll:
                    deeds.Add(new SceneDeed(SceneStepKind.CompleteQuest, action.Params[0]));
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

    protected override string PhasesOfEvent => PhaseMask;
    protected override int HealthEvent => (int)EventAiEventType.Health;

    protected override int RangeEvent => (int)EventAiEventType.Range;
    protected override int HighestHealthSlot => 0;
    protected override int AggroEvent => (int)EventAiEventType.Aggro;
    protected override int DeathEvent => (int)EventAiEventType.Death;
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

    protected override IReadOnlyList<SniffScriptDraft> OnlyUsed(IReadOnlyList<SniffScriptDraft> drafts)
    {
        const int relay = 0;
        var all = ScriptDrafts.Of(drafts);
        var started = all.Of<EventAiDraft>(ScriptTools.EventAiUpdate).SelectMany(d => d.Script.Events).SelectMany(e => e.Actions ?? [])
            .Where(a => a.Id == EventAiActionType.StartRelayScript).Select(a => a.Params[relay])
            .Concat(all.Of<DbScriptDraft>(ScriptTools.DbScriptUpdate).SelectMany(d => d.Rows).Where(row => row.Command == DbScriptCommand.StartRelay).Select(row => (long)row[DbScriptParameters.Relay]))
            .Concat(all.RowsOf<MangosRandomTemplateRow>(MangosRandomTemplateRow.Table).Where(row => row.Type == RandomTemplate.Relay).Select(row => row.Target)).ToHashSet();
        return [.. drafts.Where(draft => ScriptDrafts.Of([draft]).Of<DbScriptDraft>(ScriptTools.DbScriptUpdate).All(script => script.Type != DbScriptTable.Relay || started.Contains(script.Id)))];
    }

    protected override IEnumerable<SceneDeed> DeedsOf(ScriptDrafts drafts, long entryOrGuid) => drafts.Of<DbScriptDraft>(ScriptTools.DbScriptUpdate).SelectMany(d => d.Rows)
        // (it is the target of a relay which the player starts)
        .Where(row => row.Source != DbScriptObject.Buddy).SelectMany(DeedsOf);

    private static IEnumerable<SceneDeed> DeedsOf(DbScriptRow row) => row.Command switch
    {
        DbScriptCommand.Talk => DbScriptSceneReader.TextIdsOf(row).Select(text => new SceneDeed(SceneStepKind.Talk, text)),
        DbScriptCommand.KillCredit => [new SceneDeed(SceneStepKind.KillCredit, (long)row[DbScriptParameters.Creature])],
        DbScriptCommand.QuestExplored => [new SceneDeed(SceneStepKind.CompleteQuest, (long)row[DbScriptParameters.Quest])],
        DbScriptCommand.Face => [new SceneDeed(SceneStepKind.Turn)],
        DbScriptCommand.Despawn when row.Target != DbScriptObject.Buddy => [new SceneDeed(SceneStepKind.Despawn)],
        _ => []
    };

    protected override JsonArray? EventsOf(JsonObject answer) => answer[Script]?[Events]?.AsArray();
}
