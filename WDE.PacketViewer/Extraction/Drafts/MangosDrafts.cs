using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The parts of which the drafts of CMaNGOS scripts are made.</summary>
internal static class MangosDrafts
{
    public static SniffScriptDraft EventAi(uint entry, IReadOnlyList<EventAiEvent> events) =>
        new() { Tool = ScriptTools.EventAiUpdate, Arguments = new EventAiDraft(entry, new EventAiScript(events)) };

    /// <summary>A draft has the whole script of a creature, so all events of one have to be in the same.</summary>
    public static IReadOnlyList<SniffScriptDraft> OneEventAiOfEach(IReadOnlyList<SniffScriptDraft> drafts)
    {
        var result = new List<SniffScriptDraft>();
        foreach (var draft in drafts)
            if (draft.Arguments is EventAiDraft more && result.FindIndex(d => d.Arguments is EventAiDraft known && known.EntryOrGuid == more.EntryOrGuid) is var at and not -1)
                result[at] = EventAi((uint)more.EntryOrGuid, [.. ((EventAiDraft)result[at].Arguments).Script.Events, .. more.Script.Events]);
            else
                result.Add(draft);
        return result;
    }

    public static SniffScriptDraft DbScript(DbScriptTable table, long id, IReadOnlyList<DbScriptRow> rows) =>
        new() { Tool = ScriptTools.DbScriptUpdate, Arguments = new DbScriptDraft(table, id, rows) };

    public static DbScriptBuddy Nearest(uint entry, int yards = SceneStep.UsualSearch) => new(DbScriptBuddyMode.NearestByEntry, entry, yards);

    public static EventAiAction StartRelayAction(long relay, EventAiTarget target = EventAiTarget.Self) => new(EventAiActionType.StartRelayScript, [relay, (long)target]);

    public static EventAiAction CastSpell(uint spell, EventAiTarget target, int flags = 0) => new(EventAiActionType.Cast, [spell, (long)target, flags]);

    public static SniffScriptDraft EventStartsRelay(uint entry, long relay, EventAiEventType id, EventAiEventFlags flags, ScriptParameters parameters,
        EventAiTarget target = EventAiTarget.Self) =>
        EventAi(entry, [new EventAiEvent { Id = id, Flags = flags, Params = parameters, Actions = [StartRelayAction(relay, target)] }]);

    /// <summary>The summon of the main actor, when a dbscript can do it. null = none, or an area trigger or a click causes it: they start no dbscripts.</summary>
    public static SceneSummon? SummonOf(SceneTrigger? trigger) => trigger?.Summon is { Cause.Kind: not (SceneTriggerKind.AreaTrigger or SceneTriggerKind.SpellClick) } summon ? summon : null;

    /// <param name="summon">a step with a position</param>
    public static DbScriptParameter[] SummonParameters(SceneStep summon) =>
    [
        new(DbScriptParameters.Creature, summon.Id), new(DbScriptParameters.DespawnDelay, summon.StaysMs ?? SceneStep.UsualStayMs),
        new(DbScriptParameters.X, summon.Position![0]), new(DbScriptParameters.Y, summon.Position[1]), new(DbScriptParameters.Z, summon.Position[2]),
        new(DbScriptParameters.O, summon.Orientation ?? 0)
    ];
}
