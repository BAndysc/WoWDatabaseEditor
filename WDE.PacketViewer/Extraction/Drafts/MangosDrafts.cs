using System.Collections.Generic;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The parts of which the drafts of CMaNGOS scripts are made.</summary>
internal static class MangosDrafts
{
    public static SniffScriptDraft EventAi(uint entry, IReadOnlyList<EventAiEvent> events) =>
        new() { Tool = ScriptTools.EventAiUpdate, Arguments = new EventAiDraft(entry, new EventAiScript(events)) };

    public static SniffScriptDraft DbScript(DbScriptTable table, long id, IReadOnlyList<DbScriptRow> rows) =>
        new() { Tool = ScriptTools.DbScriptUpdate, Arguments = new DbScriptDraft(table, id, rows) };

    public static DbScriptBuddy Nearest(uint entry, int yards = SceneStep.UsualSearch) => new(DbScriptBuddyMode.NearestByEntry, entry, yards);

    public static EventAiAction StartRelayAction(long relay, EventAiTarget target = EventAiTarget.Self) => new(EventAiActionType.StartRelayScript, [relay, (long)target]);

    public static SniffScriptDraft EventStartsRelay(uint entry, long relay, EventAiEventType id, EventAiEventFlags flags, ScriptParameters parameters,
        EventAiTarget target = EventAiTarget.Self) =>
        EventAi(entry, [new EventAiEvent { Id = id, Flags = flags, Params = parameters, Actions = [StartRelayAction(relay, target)] }]);

    /// <summary>The summon of the main actor, when a dbscript can do it. null = none, or an area trigger or a click causes it: they start no dbscripts.</summary>
    public static SceneSummon? SummonOf(SceneTrigger? trigger) => trigger?.Summon is { Cause.Kind: not (SceneTriggerKind.AreaTrigger or SceneTriggerKind.SpellClick) } summon ? summon : null;

    /// <param name="summon">a step with a position</param>
    public static (string Name, double Value)[] SummonParameters(SceneStep summon) =>
    [
        (DbScriptParameters.Creature, summon.Id), (DbScriptParameters.DespawnDelay, summon.StaysMs ?? SceneStep.UsualStayMs),
        (DbScriptParameters.X, summon.Position![0]), (DbScriptParameters.Y, summon.Position[1]), (DbScriptParameters.Z, summon.Position[2]),
        (DbScriptParameters.O, summon.Orientation ?? 0)
    ];

    /// <summary>The core says a text in the way of its broadcast text, a script can't change that.</summary>
    public static void NoteOtherChatType(string? said, int? chatType, IBroadcastText text, List<string> notes)
    {
        if (((MangosChatType)text.ChatTypeId).InPackets is { } usual && chatType is { } heard && (CreatureTextType)heard != usual)
            notes.Add($"'{said}' is a {(CreatureTextType)heard} in the sniff, but the broadcast text {text.Id} is a {usual}: change its ChatTypeID");
    }
}
