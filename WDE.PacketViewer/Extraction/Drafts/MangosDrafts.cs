using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The parts of which the drafts of CMaNGOS scripts are made.</summary>
internal static class MangosDrafts
{
    private const int MaxTextsOfEvent = 3;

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

    /// <returns>null = the database knows none of the texts</returns>
    public static EventAiAction? Say(SceneStep line, SceneBroadcastTexts texts, List<string> notes)
    {
        var said = line.Texts.ToList();
        foreach (var unknown in said.Where(t => texts.Of(t) == null))
            notes.Add($"broadcast_text has no '{unknown}': add it and then the text to the script");
        foreach (var known in said)
            if (texts.Of(known) is { } text)
                NoteOtherChatType(known, line.ChatType, text, notes);
        long[] ids = [.. said.Select(texts.Of).OfType<IBroadcastText>().Select(t => (long)t.Id)];
        if (ids.Length > MaxTextsOfEvent)
            notes.Add($"The creature says {ids.Length} texts, the draft has the {MaxTextsOfEvent} most frequent ones: an action takes no more");
        return ids.Length > 0 ? new EventAiAction(EventAiActionType.Text, [.. ids.Take(MaxTextsOfEvent)]) : null;
    }

    /// <summary>The same for a dbscript.</summary>
    /// <returns>null = broadcast_text does not have the first line</returns>
    public static IReadOnlyList<DbScriptParameter>? TextParameters(SceneStep line, SceneBroadcastTexts texts, List<string> notes)
    {
        if (texts.Of(line.Text ?? "") is not { } text)
        {
            notes.Add($"broadcast_text has no '{line.Text}': add it and then a Talk step to the script");
            return null;
        }
        var parameters = new List<DbScriptParameter> { new(DbScriptParameters.Text, text.Id) };
        foreach (var other in line.OtherTexts)
            if (parameters.Count < DbScriptParameters.MaxTexts && texts.Of(other) is { } otherText)
                parameters.Add(new DbScriptParameter(DbScriptParameters.RandomText(parameters.Count + 1), otherText.Id));
            else
                notes.Add($"The random text '{other}' is left out: not in broadcast_text, or more than {DbScriptParameters.MaxTexts} texts");
        NoteOtherChatType(line.Text, line.ChatType, text, notes);
        return parameters;
    }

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

    /// <summary>The core says a text in the way of its broadcast text, a script can't change that.</summary>
    public static void NoteOtherChatType(string? said, int? chatType, IBroadcastText text, List<string> notes)
    {
        if (((MangosChatType)text.ChatTypeId).InPackets is { } usual && chatType is { } heard && (CreatureTextType)heard != usual)
            notes.Add($"'{said}' is a {(CreatureTextType)heard} in the sniff, but the broadcast text {text.Id} is a {usual}: change its ChatTypeID");
    }
}
