using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts.Models;
using static WDE.PacketViewer.Extraction.Drafts.MangosDrafts;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>
/// Writes what a creature does outside of fights: one event for each action. EventAI can neither wait nor find a creature by its entry: a relay does it, when
/// the spell does not find its target on its own (spell_script_target).
/// </summary>
/// <param name="entry">the creature</param>
/// <param name="freeIds">for the relays</param>
/// <param name="lines">what it says</param>
/// <param name="notes">gets what the draft can't do</param>
internal sealed class MangosAmbientWriter(uint entry, MangosFreeIds freeIds, MangosLines lines, List<string> notes)
{
    private const int MaxRandomEmotes = 3;
    private const int MaxEmotesOfEvent = MaxRandomEmotes * EventAiEvent.MaxActions;
    private const int AnySchool = -1;

    private readonly List<SniffScriptDraft> relays = [];
    private long nextRelay;

    /// <returns>the script is the last one, before it are the relays which it starts</returns>
    public async Task<IReadOnlyList<SniffScriptDraft>> Write(IReadOnlyList<AmbientAction> actions)
    {
        var events = new List<EventAiEvent>();
        foreach (var together in actions.GroupBy(a => (a.Together, Hit: a.IsOnlyAnswer ? a.Answers?.Hit : null, Alone: a.Together == null && !a.IsOnlyAnswer ? a : null)).SelectMany(g => g.Chunk(EventAiEvent.MaxActions)))
        {
            var action = together[0];
            var does = new List<EventAiAction>();
            foreach (var one in together)
                does.AddRange(await ActionsOf(one));
            if (does.Count is > 0 and < EventAiEvent.MaxActions && together.Select(a => a.Sound).FirstOrDefault(s => s != null) is { } sound)
                does.Add(new EventAiAction(EventAiActionType.Sound, [sound]));
            if (does.Count is > 0 and < EventAiEvent.MaxActions && together.Select(a => a.Stands).FirstOrDefault(s => s != null) is { } pose)
                does.Add(new EventAiAction(EventAiActionType.SetStandState, [pose.To]));
            if (does.Count < EventAiEvent.MaxActions && together.Select(a => a.Credit).FirstOrDefault(c => c != null) is { } credit)
                does.Add(new EventAiAction(EventAiActionType.KillCredit, [credit, (long)EventAiTarget.Invoker]));
            if (does.Count < EventAiEvent.MaxActions && (does.Count > 0 || action.Kind == AmbientKind.End) && together.Max(a => a.DespawnsAfterMs) is { } gone)
                does.Add(new EventAiAction(EventAiActionType.Despawn, [gone + (action is { Kind: AmbientKind.Lines, Answers: { IsAtOnce: false, After.Middle: var relayMs } } ? relayMs : 0)]));
            if (does.Count > 0 && together.Select(a => a.Approach).FirstOrDefault(a => a != null) is { } approach)
                notes.Add($"The draft casts {action.Spell} where the creature is: EventAI can't send it to the closest creature {approach.Entry} first. A dbscript which moves it there and then casts does it");
            if (does.Count > 0)
                events.Add(action.Answers is { Hit: var hit }
                    ? new EventAiEvent { Id = EventAiEventType.SpellHit, Flags = EventAiEventFlags.Repeatable, Params = [hit, AnySchool, 0, 0], Actions = does }
                    : action.IsAtSpawn ? new EventAiEvent { Id = EventAiEventType.Spawned, Actions = does }
                    : new EventAiEvent
                    {
                        Id = EventAiEventType.TimerOutOfCombat, Flags = (action.IsOnce ? 0 : EventAiEventFlags.Repeatable) | (action.OrElse.Count > 0 || HasManyEmotes(action) ? EventAiEventFlags.RandomAction : 0),
                        Params = [action.First?.Min ?? action.RepeatMin, action.First?.Max ?? action.RepeatMax, action.RepeatMin, action.RepeatMax], Actions = does
                    });
        }
        return events.Count > 0 ? [.. lines.Templates, .. relays, EventAi(entry, events)] : relays;
    }

    /// <returns>one of them is done. Empty = the database lacks something for it</returns>
    private async Task<IReadOnlyList<EventAiAction>> ActionsOf(AmbientAction action)
    {
        var spell = new AmbientSpell(action.Spell, action.TargetEntry, action.NeedsTarget) { TargetYards = action.TargetYards };
        if (action.OrElse.Count > 0)
        {
            var choice = new List<EventAiAction>();
            foreach (var one in action.OrElse.Prepend(spell).Take(EventAiEvent.MaxActions))
                choice.Add(NeedsRelay(one) ? await StartRelay([CastRow(one)]) : CastSpell(one.Spell, EventAiTarget.Self));
            return choice;
        }
        if (HasManyEmotes(action))
            return [.. EmoteShares.Fill([.. action.Emotes.Take(MaxEmotesOfEvent)], action.EmoteTimes, MaxEmotesOfEvent).Chunk(MaxRandomEmotes).Select(RandomEmote)];
        return action switch
        {
            { Kind: AmbientKind.End } => [],
            { Kind: AmbientKind.Lines, Answers: { IsAtOnce: false, After: var after } } => await lines.ParametersOf(action.Line!) is { } said
                ? [await StartRelay([DbScriptRow.Wait(after.Middle), new DbScriptRow { Kind = DbScriptRowKind.Step, Command = DbScriptCommand.Talk, Source = DbScriptObject.OriginalSource, Params = said }])] : [],
            { Kind: AmbientKind.Lines } => await lines.Say(action.Line!, action.Answers != null ? EventAiTarget.Invoker : EventAiTarget.Self) is { } line ? [line] : [],
            { Kind: AmbientKind.Emotes, Emotes: [var only] } => [new EventAiAction(EventAiActionType.Emote, [only])],
            { Kind: AmbientKind.Emotes } => [RandomEmote(EmoteShares.Spread(action.Emotes, action.EmoteTimes, MaxRandomEmotes))],
            _ when NeedsRelay(spell) || action.Then.Count > 0 || action.Answers is { IsAtOnce: false } => [await StartRelay(RowsOf(action, spell))],
            // the next path of a creature does not begin while it channels, unless the spell was triggered
            _ => [CastSpell(action.Spell, action.Answers is { IsOnCaster: true } ? EventAiTarget.Invoker : EventAiTarget.Self, (int)(action.WhileWalking ? EventAiCastFlags.Triggered : EventAiCastFlags.None))]
        };
    }

    /// <summary>All parameters need an emote: with fewer ones some are there twice.</summary>
    /// <summary>One action has no room for all of them: the event does one of several, and that one plays one of its emotes.</summary>
    private static bool HasManyEmotes(AmbientAction action) =>
        action is { Kind: AmbientKind.Emotes, Emotes.Count: > MaxRandomEmotes, Together: null, Answers: null, Sound: null, Stands: null, DespawnsAfterMs: null } && action.Then.Count == 0;

    private static EventAiAction RandomEmote(IReadOnlyList<uint> emotes) =>
        new(EventAiActionType.RandomEmote, [.. Enumerable.Range(0, MaxRandomEmotes).Select(i => (long)emotes[i % emotes.Count])]);

    // ---- relays ------------------------------------------------------------------------------------

    private static bool NeedsRelay(AmbientSpell spell) => spell is { NeedsTarget: true, TargetEntry: not null };

    private static List<DbScriptRow> RowsOf(AmbientAction action, AmbientSpell spell)
    {
        var rows = new List<DbScriptRow>();
        // the pauses of these scripts are not random
        if (action.Answers is { IsAtOnce: false, After: var after })
            rows.Add(DbScriptRow.Wait((after.Min + after.Max) / 2));
        rows.Add(CastRow(spell, action.WhileWalking));
        var time = 0;
        foreach (var next in action.Then)
        {
            if (next.DelayMs > time)
                rows.Add(DbScriptRow.Wait(next.DelayMs - time));
            time = next.DelayMs;
            rows.Add(next.Emote is { } emote ? EmoteRow(emote) : next.EndsAura ? AuraEndRow(next.Spell) : CastRow(new AmbientSpell(next.Spell, next.TargetEntry, next.NeedsTarget) { TargetYards = next.TargetYards }));
        }
        return rows;
    }

    private static DbScriptRow EmoteRow(uint emote) => new()
    {
        Kind = DbScriptRowKind.Step, Command = DbScriptCommand.Emote, Source = DbScriptObject.OriginalSource, Params = [new DbScriptParameter(DbScriptParameters.Emote, emote)]
    };

    private static DbScriptRow AuraEndRow(uint spell) => new()
    {
        Kind = DbScriptRowKind.Step, Command = DbScriptCommand.RemoveAura, Source = DbScriptObject.OriginalSource, Params = [new DbScriptParameter(DbScriptParameters.Spell, spell)]
    };

    private static DbScriptRow CastRow(AmbientSpell spell, bool isTriggered = false)
    {
        var buddy = NeedsRelay(spell) ? Nearest(spell.TargetEntry!.Value, spell.SearchDistance) : null;
        return new DbScriptRow
        {
            Kind = DbScriptRowKind.Step, Command = DbScriptCommand.Cast, Source = DbScriptObject.OriginalSource, Buddy = buddy,
            Target = buddy != null ? DbScriptObject.Buddy : DbScriptObject.OriginalSource, Params = isTriggered ? [new DbScriptParameter(DbScriptParameters.Spell, spell.Spell), new DbScriptParameter(DbScriptParameters.TriggerFlags, DbScriptParameters.Triggered)]
                : [new DbScriptParameter(DbScriptParameters.Spell, spell.Spell)]
        };
    }

    private async Task<EventAiAction> StartRelay(IReadOnlyList<DbScriptRow> rows)
    {
        var relay = await freeIds.FindRelay(entry, nextRelay);
        nextRelay = relay + 1;
        relays.Add(DbScript(DbScriptTable.Relay, relay, rows));
        return StartRelayAction(relay);
    }
}
