using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;

namespace WDE.PacketViewer.Extraction;

/// <summary>What the server did in the moment in which the spell of an item was cast, though the spell itself doesn't tell it.</summary>
/// <param name="Casts">of the player</param>
/// <param name="Credits">of quests</param>
/// <param name="Count">how often</param>
/// <param name="Targets">entries of the creatures and objects which the spell hit then</param>
/// <param name="Packets">of the casts of the item</param>
internal sealed record ItemSpellResult(IReadOnlyList<uint> Casts, IReadOnlyList<ItemSpellCredit> Credits, int Count, IReadOnlyList<uint> Targets, IReadOnlyList<int> Packets)
{
    /// <summary>One use for each kind of creature which it hit: from the hit to the last answer.</summary>
    public IReadOnlyList<ItemSpellPlay> Plays { get; init; } = [];
}

/// <summary>One use of an item on a creature.</summary>
/// <param name="Entry">of the creature</param>
/// <param name="Range">what comes of it</param>
internal readonly record struct ItemSpellPlay(uint Entry, SniffSceneRange Range);

/// <param name="Id">the entry of the credit</param>
/// <param name="Quest">which counts it</param>
internal readonly record struct ItemSpellCredit(uint Id, uint? Quest) : IComparable<ItemSpellCredit>
{
    public int CompareTo(ItemSpellCredit other) => (Id, Quest ?? 0).CompareTo((other.Id, other.Quest ?? 0));
}

/// <param name="Spell">of the item</param>
/// <param name="Uses">all casts, the ones without a result too</param>
/// <param name="Results">the most frequent first</param>
internal sealed record ItemSpell(uint Spell, int Uses, IReadOnlyList<ItemSpellResult> Results);

/// <summary>Finds what comes with the spells of the items which the player uses.</summary>
internal static class ItemSpellFinder
{
    /// <summary>From the click to the cast.</summary>
    private const int LongestCastMs = 10_000;
    /// <summary>The casts of a script are often sent before the one which caused them, and all in the same moment.</summary>
    private const int BeforeMs = 50, AfterMs = 150;
    /// <summary>What the creature itself does after the hit, e.g. it goes away.</summary>
    private const int AnswerMs = 3000;

    private readonly record struct Use(int Order, SniffEvent Cast, string Key, uint[] Casts, ItemSpellCredit[] Credits, uint[] Targets, ItemSpellPlay? Play);

    /// <param name="sniffs">to look at</param>
    /// <param name="isExpected">(spell of the item, other spell): the other one needs no script to come along</param>
    public static IReadOnlyList<ItemSpell> Find(IEnumerable<SniffEventCollector> sniffs, Func<uint, uint, bool> isExpected) =>
        Group(sniffs.SelectMany((sniff, index) => sniff.PlayerGuid is { } player ? UsesOf(sniff.Events, index, player.ToHexString(), isExpected) : []));

    /// <param name="events">of one sniff, in the order of time</param>
    /// <param name="player">guid of who recorded it</param>
    /// <param name="isExpected">(spell of the item, other spell): the other one needs no script to come along</param>
    public static IReadOnlyList<ItemSpell> Find(IReadOnlyList<SniffEvent> events, string player, Func<uint, uint, bool> isExpected) => Group(UsesOf(events, 0, player, isExpected));

    private static List<ItemSpell> Group(IEnumerable<Use> uses) =>
    [
        .. uses.GroupBy(use => use.Cast.Spell!.Value).Select(ofSpell => new ItemSpell(ofSpell.Key, ofSpell.Count(),
        [
            .. ofSpell.Where(use => use.Key.Length > 0).GroupBy(use => use.Key).OrderByDescending(same => same.Count()).ThenBy(same => same.First().Order)
                .Select(same => new ItemSpellResult(same.First().Casts, same.First().Credits, same.Count(), [.. same.SelectMany(use => use.Targets).Distinct().Order()], [.. same.Select(use => use.Cast.Packet)])
                {
                    Plays = [.. same.Select(use => use.Play).OfType<ItemSpellPlay>().DistinctBy(play => play.Entry)]
                })
        ]))
    ];

    private static IEnumerable<Use> UsesOf(IReadOnlyList<SniffEvent> events, int sniff, string player, Func<uint, uint, bool> isExpected)
    {
        // (a click during the cast is another one of the same)
        var seen = new HashSet<int>();
        for (var i = 0; i < events.Count; ++i)
        {
            if (events[i] is not { Type: SniffEventType.PlayerUseItem, Spell: { } spell } click)
                continue;
            for (var j = i + 1; j < events.Count && events[j].TimeMs - click.TimeMs <= LongestCastMs; ++j)
                if (events[j] is { Type: SniffEventType.SpellCast } cast && cast.Spell == spell && cast.Guid == player)
                {
                    if (seen.Add(cast.Packet))
                        yield return UseOf(events, sniff, cast, player, isExpected, seen.Count);
                    break;
                }
        }
    }

    private static Use UseOf(IReadOnlyList<SniffEvent> events, int sniff, SniffEvent cast, string player, Func<uint, uint, bool> isExpected, int order)
    {
        var casts = new SortedSet<uint>();
        var credits = new SortedSet<ItemSpellCredit>();
        var (first, last) = (cast.Packet, cast.Packet);
        for (var i = events.FirstAt(cast.TimeMs - BeforeMs); i < events.Count && events[i].TimeMs - cast.TimeMs <= AfterMs; ++i)
            if (events[i] is { Type: SniffEventType.SpellCast, Spell: { } other } && events[i].Guid == player && other != cast.Spell && !isExpected(cast.Spell!.Value, other))
            {
                casts.Add(other);
                (first, last) = (Math.Min(first, events[i].Packet), Math.Max(last, events[i].Packet));
            }
            else if (events[i] is { Type: SniffEventType.QuestKillCredit, Id: { } credit } e)
            {
                credits.Add(new ItemSpellCredit(credit, e.Quest));
                (first, last) = (Math.Min(first, e.Packet), Math.Max(last, e.Packet));
            }
        var targets = TargetsOf(events, cast);
        return new Use(order, cast, $"{string.Join(',', casts)}{(credits.Count > 0 ? ";" : "")}{string.Join(',', credits.Select(c => c.Id))}", [.. casts], [.. credits], [.. targets.Values.Select(t => t.Entry!.Value).Distinct()], FindPlay());

        ItemSpellPlay? FindPlay()
        {
            // (which one of several gives the answer is not known)
            if (targets.Count != 1 || targets.Values.First() is not { IsOfCreature: true, Guid: { } guid, Entry: { } entry })
                return null;
            for (var i = events.FirstAt(cast.TimeMs); i < events.Count && events[i].TimeMs - cast.TimeMs <= AnswerMs; ++i)
                if (events[i].Guid == guid && SceneBuilder.IsStep(events[i]))
                    last = Math.Max(last, events[i].Packet);
            return new ItemSpellPlay(entry, new SniffSceneRange(sniff, first, last, [guid]) { StartedBySpell = cast.Spell });
        }
    }

    /// <returns>an event of each by its guid</returns>
    private static Dictionary<string, SniffEvent> TargetsOf(IReadOnlyList<SniffEvent> events, SniffEvent cast)
    {
        var hit = (cast.Targets ?? []).Append(cast.Target).OfType<string>().ToHashSet();
        hit.Remove(cast.Guid!);
        var entries = new Dictionary<string, SniffEvent>();
        // (who is hit has done something near that time, mostly it was seen long before)
        for (var i = events.FirstAt(cast.TimeMs); i >= 0 && entries.Count < hit.Count; --i)
            if (i < events.Count && events[i] is { Guid: { } guid, Entry: not null } && hit.Contains(guid))
                entries.TryAdd(guid, events[i]);
        return entries;
    }
}
