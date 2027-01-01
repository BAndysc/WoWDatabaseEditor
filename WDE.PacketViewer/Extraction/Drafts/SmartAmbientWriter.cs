using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;
using static WDE.PacketViewer.Extraction.Drafts.SmartDrafts;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Writes what a creature does outside of fights: one event for each timer, and one for each answer to a spell.</summary>
/// <param name="entry">the creature</param>
/// <param name="database">tells which timed lists are taken</param>
/// <param name="texts">null = it says nothing</param>
/// <param name="dialect">of the core</param>
internal sealed class SmartAmbientWriter(uint entry, IDatabaseProvider database, SmartCreatureTexts? texts, ISmartScriptDialect dialect)
{
    /// <summary>So many lists have the action.</summary>
    private const int MaxRandomLists = 6;
    /// <summary>The numbers of the timed lists of a creature begin with its entry.</summary>
    private const int ListsOfEntry = 100;
    private const int PointOfWalk = 1;

    /// <summary>What a timer has in common with the ones which one event can do.</summary>
    /// <param name="First">the first time</param>
    /// <param name="Repeat">the pauses</param>
    /// <param name="OnlyFor">the only one which it is for: it has a list, or a random time, and nobody saw it together with another one</param>
    /// <param name="IsAtSpawn">the event of the spawn, and no timer</param>
    private readonly record struct Timer(TimeRange First, TimeRange Repeat, AmbientKey? OnlyFor, bool IsAtSpawn)
    {
        public static Timer Of(AmbientAction action)
        {
            var repeat = new TimeRange(action.RepeatMin, action.RepeatMax);
            var isRandom = repeat.Length > 0 && !action.IsOnce;
            return new Timer(action.First ?? repeat, repeat, action.Together is { } both ? both : action.Then.Count > 0 || action.Approach != null || isRandom ? new AmbientKey(action.Kind, action.Spell) : null, action.IsAtSpawn);
        }
    }

    private readonly List<SniffScriptDraft> lists = [];

    /// <returns>the script is the last one, before it are the lists which it starts</returns>
    public async Task<IReadOnlyList<SniffScriptDraft>> Write(IReadOnlyList<AmbientAction> actions)
    {
        var events = new List<SmartEvent>();
        foreach (var together in actions.Where(a => a.Answers == null).GroupBy(Timer.Of))
            events.Add(await TimerOf(together.Key, [.. together]));
        foreach (var ofHit in actions.Where(a => a.Answers != null).GroupBy(a => (a.Answers!.Value.Hit, Alone: a.IsOnlyAnswer ? null : a)))
        {
            var does = ofHit.Where(a => a.Kind != AmbientKind.End).ToList();
            var answer = does.Count > 0 ? await AnswerOf(does[0], does[0].Answers!.Value) : new SmartEvent { Id = SmartEventType.SpellHit, Params = [ofHit.Key.Hit], Actions = [] };
            var others = new List<SmartAction>();
            if (does.FirstOrDefault() is { Sound: { } sound, IsOnlyAnswer: true })
                others.Add(Action(SmartActionType.Sound, null, [sound]));
            foreach (var other in does.Skip(1))
                others.Add(await ActionOf(other));
            if (ofHit.Select(a => a.Stands).FirstOrDefault(s => s != null) is { } pose)
                others.AddRange(SmartDrafts.StandState(pose.To, pose.From));
            foreach (var credit in ofHit.Select(a => a.Credit).OfType<uint>().Distinct())
                others.Add(Action(SmartActionType.CallKilledMonster, Invoker, [credit]));
            if (ofHit.Max(a => a.DespawnsAfterMs) is { } gone)
                others.Add(Action(SmartActionType.Despawn, null, [gone]));
            events.Add(answer with { Actions = [.. answer.Actions!, .. others] });
        }
        return [.. lists, Draft(entry, events)];
    }

    // ---- events ------------------------------------------------------------------------------------

    private async Task<SmartEvent> TimerOf(Timer timer, IReadOnlyList<AmbientAction> together)
    {
        var does = new List<SmartAction>();
        foreach (var action in together)
        {
            var first = await ActionOf(action);
            List<SmartAction> steps = action.Then.Count > 0 ? WithNext(first, action.Then) : [first];
            does.AddRange(action.Approach is { } approach ? AfterWalk(approach, action.SearchDistance, steps) : steps);
            if (action.Sound is { } sound)
                does.Add(Action(SmartActionType.Sound, null, [sound]));
        }
        if (timer.IsAtSpawn)
            return new SmartEvent { Id = SmartEventType.Respawn, Actions = does };
        return new SmartEvent { Id = SmartEventType.UpdateOutOfCombat, Flags = together[0].IsOnce ? SmartEventFlags.NotRepeatable : null, Params = [timer.First.Min, timer.First.Max, timer.Repeat.Min, timer.Repeat.Max], Actions = does };
    }

    private async Task<SmartEvent> AnswerOf(AmbientAction action, SpellAnswer answer)
    {
        var does = await ActionOf(action);
        return new SmartEvent { Id = SmartEventType.SpellHit, Params = [answer.Hit], Actions = [.. WithAnswer(answer, does, action.Then)] };
    }

    private static List<SmartAction> WithAnswer(SpellAnswer answer, SmartAction does, IReadOnlyList<AmbientFollower> followers)
    {
        if (followers.Count == 0)
            return answer.IsAtOnce ? [does] : [BeginList, After(answer.After), does];
        var list = WithNext(does, followers);
        if (!answer.IsAtOnce)
            list.Insert(1, After(answer.After));
        return list;
    }

    /// <summary>One list: it goes there, and then it does the rest.</summary>
    private IEnumerable<SmartAction> AfterWalk(AmbientApproach approach, int searchYards, List<SmartAction> steps) =>
    [
        BeginList, Action(SmartActionType.MoveToPosition, Closest(approach.Entry, searchYards), [PointOfWalk, 0, 0, dialect.ContactDistance(approach.Yards)]),
        Meta(SmartActionType.AfterMovement, default), .. steps.Where(s => s.Id != SmartActionType.BeginInlineActionList)
    ];

    /// <summary>One list with the pauses between the spells.</summary>
    private static List<SmartAction> WithNext(SmartAction first, IReadOnlyList<AmbientFollower> followers)
    {
        var list = new List<SmartAction> { BeginList, first };
        var time = 0;
        for (int i = 0; i < followers.Count; ++i)
        {
            var next = followers[i];
            // (a random pause would move the steps after it, too)
            var (min, max) = i == followers.Count - 1 && next.Between is { } between && between.Min >= time ? between : new TimeRange(next.DelayMs, next.DelayMs);
            if (max > time)
                list.Add(After(new TimeRange(min - time, max - time)));
            time = next.DelayMs;
            list.Add(next.Emote is { } emote ? Action(SmartActionType.Emote, null, [emote]) : next.EndsAura ? Action(SmartActionType.RemoveAura, null, [next.Spell]) : CastOn(next.Spell, next.TargetEntry, next.SearchDistance));
        }
        return list;
    }

    // ---- actions -----------------------------------------------------------------------------------

    private static SmartAction BeginList => Meta(SmartActionType.BeginInlineActionList, [(long)SmartActionListTimer.Always, 0]);

    private static SmartAction After(TimeRange pause) => Meta(SmartActionType.After, [pause.Min, pause.Max]);

    private static SmartAction CastOn(uint spell, uint? target, int yards) => Action(SmartActionType.Cast, target is { } creature ? Closest(creature, yards) : Self, [spell]);

    private async Task<SmartAction> ActionOf(AmbientAction action) => action switch
    {
        { OrElse.Count: > 0 } => await OneOf([new AmbientSpell(action.Spell, action.TargetEntry, action.NeedsTarget) { TargetYards = action.TargetYards }, .. action.OrElse]),
        { Kind: AmbientKind.Spell, Answers.IsOnCaster: true } => Action(SmartActionType.Cast, Invoker, [action.Spell]),
        { Kind: AmbientKind.Spell, TakesAnyTarget: true, TargetEntry: { } target } => CastOnAny(action.Spell, target, action.SearchDistance),
        { Kind: AmbientKind.Spell } => CastOn(action.Spell, action.TargetEntry, action.SearchDistance),
        { Kind: AmbientKind.Lines } => Action(SmartActionType.Talk, null, [texts!.GroupOf(action.Line!, out _)]),
        { OrPartner: { } partner } => await OneOfBoth(action, partner),
        _ => EmoteOf(action.Emotes, action.EmoteTimes, Self)
    };

    private static SmartAction EmoteOf(IReadOnlyList<uint> emotes, IReadOnlyDictionary<uint, int> times, SmartTarget who) => emotes is [var only]
        ? new SmartAction(SmartActionType.Emote, [only]) { Source = who } : new SmartAction(SmartActionType.RandomEmote, [.. EmoteShares.Spread(emotes, times, SmartDrafts.MaxRandomEmotes)]) { Source = who };

    /// <summary>One list for the emotes of each of them. Who plays more has its list twice.</summary>
    private async Task<SmartAction> OneOfBoth(AmbientAction action, EmotePartner partner)
    {
        var (own, others) = (action.EmoteTimes.Values.Sum(), partner.EmoteTimes.Values.Sum());
        var ofPartner = partner.EmoteTimes.OrderByDescending(e => e.Value).Select(e => e.Key).ToList();
        var self = await AddList(EmoteOf(action.Emotes, action.EmoteTimes, Self));
        var other = await AddList(EmoteOf(ofPartner, partner.EmoteTimes, Closest(partner.Entry, SceneStep.SearchForPartner(partner.Yards))));
        return Action(SmartActionType.CallRandomTimedActionList, null, own >= others * MuchMore ? [self, self, other] : others >= own * MuchMore ? [self, other, other] : [self, other]);
    }

    /// <summary>In parts of the other one: then one of them plays about two of three emotes.</summary>
    private const float MuchMore = 1.5f;

    private async Task<long> AddList(SmartAction action)
    {
        var id = await FindFreeList(lists.Count);
        lists.Add(Draft((uint)id, [new SmartEvent { Id = SmartEventType.UpdateInCombat, Params = [0, 0, 0, 0], Actions = [action] }], SmartScriptType.TimedActionList));
        return id;
    }

    /// <summary>A random action exists only for lists.</summary>
    private async Task<SmartAction> OneOf(IReadOnlyList<AmbientSpell> choice)
    {
        var ids = new List<long>();
        foreach (var one in choice.Take(MaxRandomLists))
            ids.Add(await AddList(CastOn(one.Spell, one.TargetEntry, one.SearchDistance)));
        return Action(SmartActionType.CallRandomTimedActionList, null, [.. ids]);
    }

    /// <param name="skip">so many free ones are taken by the lists of this draft</param>
    private async Task<long> FindFreeList(int skip)
    {
        var id = (long)entry * ListsOfEntry;
        while ((await database.GetScriptForAsync(0, (int)id, SmartScriptType.TimedActionList)).Count > 0 || skip-- > 0)
            id++;
        return id;
    }
}
