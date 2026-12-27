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

    /// <summary>The core says a text in the way of its broadcast text, a script can't change that.</summary>
    public static void NoteOtherChatType(string? said, int? chatType, IBroadcastText text, List<string> notes)
    {
        if (((MangosChatType)text.ChatTypeId).InPackets is { } usual && chatType is { } heard && (CreatureTextType)heard != usual)
            notes.Add($"'{said}' is a {(CreatureTextType)heard} in the sniff, but the broadcast text {text.Id} is a {usual}: change its ChatTypeID");
    }
}
