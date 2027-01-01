using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>Two creatures which play their emotes, or cast, in the same moment, again and again: one script does both, two timers would drift apart.</summary>
/// <param name="Partner">the entry of the other one</param>
/// <param name="Times">how many times they did it together</param>
/// <param name="All">how many times the creature did it</param>
/// <param name="Packet">of the first time</param>
internal readonly record struct SynchronousGesture(uint Partner, int Times, int All, int Packet)
{
    /// <summary>In one update of the server.</summary>
    private const int SameMomentMs = 10;
    /// <summary>Fewer can be chance.</summary>
    private const int FewestTimes = 4;
    /// <summary>In percent.</summary>
    private const int NearlyAll = 80;
    /// <summary>In percent of the creatures of the entry.</summary>
    private const int MostUnits = 50;

    /// <summary>Two creatures.</summary>
    private readonly record struct Pair(string Unit, string Partner);

    private sealed class Meeting(uint entry, int packet)
    {
        public uint Entry { get; } = entry;
        public int Packet { get; } = packet;
        public int Times { get; set; }
    }

    /// <param name="sniffs">the events of each, in the order of time</param>
    /// <param name="entry">of the creature</param>
    /// <param name="areNear">the two creatures, by their guids: far from each other their timers only began together</param>
    /// <returns>the partner which joins it most often, null = it plays alone, or its partners change</returns>
    public static SynchronousGesture? Find(IEnumerable<IReadOnlyList<SniffEvent>> sniffs, uint entry, Func<string, string, bool> areNear) =>
        Find(sniffs, entry, areNear, e => e is { Type: SniffEventType.Emote, Emote: > 0 }, _ => true);

    /// <param name="sniffs">the events of each, in the order of time</param>
    /// <param name="entry">of the creature</param>
    /// <param name="spells">which a timer of the creature would cast</param>
    /// <returns>the partner which joins it most often, null = it casts alone, or its partners change</returns>
    public static SynchronousGesture? FindCasts(IEnumerable<IReadOnlyList<SniffEvent>> sniffs, uint entry, IReadOnlySet<uint> spells) =>
        // (what a spell of the one makes the other one cast is no part of a scene, and spells go far)
        Find(sniffs, entry, (_, _) => true, e => e is { Type: SniffEventType.SpellCast, Spell: not null, Triggered: not true, ByPlayer: not true }, e => spells.Contains(e.Spell!.Value));

    private static SynchronousGesture? Find(IEnumerable<IReadOnlyList<SniffEvent>> sniffs, uint entry, Func<string, string, bool> areNear, Func<SniffEvent, bool> isGesture, Func<SniffEvent, bool> isOwn)
    {
        var meetings = new Dictionary<Pair, Meeting>();
        var timesOf = new Dictionary<string, int>();
        foreach (var events in sniffs)
        {
            List<SniffEvent> gestures = [.. events.Where(e => e is { IsOfCreature: true, Guid: not null, Entry: not null } && e.InCombat != true && isGesture(e))];
            for (int i = 0; i < gestures.Count; ++i)
            {
                if (gestures[i] is not { Guid: { } unit } gesture || gesture.Entry != entry || !isOwn(gesture))
                    continue;
                timesOf[unit] = timesOf.GetValueOrDefault(unit) + 1;
                foreach (var other in AtTheTimeOf(gestures, i).Where(e => e.Guid != unit).DistinctBy(e => e.Guid))
                {
                    var pair = new Pair(unit, other.Guid!);
                    if (!meetings.TryGetValue(pair, out var meeting))
                        meeting = meetings[pair] = new Meeting(other.Entry!.Value, gesture.Packet);
                    meeting.Times++;
                }
            }
        }
        List<KeyValuePair<Pair, Meeting>> together = [.. meetings.Where(m => m.Value.Times >= FewestTimes && Amounts.IsAtLeast(m.Value.Times, timesOf[m.Key.Unit], NearlyAll) && areNear(m.Key.Unit, m.Key.Partner))];
        // two of the entry can have the same timer which began in the same moment, when most of the others play alone
        var ofEntry = together.Where(m => m.Value.Entry == entry).Select(m => m.Key.Unit).ToHashSet();
        if (!Amounts.IsAtLeast(ofEntry.Count, timesOf.Values.Count(times => times >= FewestTimes), MostUnits))
            together.RemoveAll(m => m.Value.Entry == entry);
        return together
            .Select(m => (SynchronousGesture?)new SynchronousGesture(m.Value.Entry, m.Value.Times, timesOf[m.Key.Unit], m.Value.Packet))
            .MaxBy(g => g!.Value.Times);
    }

    private static IEnumerable<SniffEvent> AtTheTimeOf(List<SniffEvent> gestures, int index)
    {
        var time = gestures[index].TimeMs;
        for (int i = index - 1; i >= 0 && time - gestures[i].TimeMs <= SameMomentMs; --i)
            yield return gestures[i];
        for (int i = index + 1; i < gestures.Count && gestures[i].TimeMs - time <= SameMomentMs; ++i)
            yield return gestures[i];
    }

    /// <param name="partner">the name of the partner</param>
    public string Describe(string partner) =>
        $"{partner} ({Partner}) plays an emote in the same moment, {Times} of {All} times (first in packet {Packet}): two timers would drift apart. " +
        "Let one of them play both: the second emote with the other creature as the target";

    /// <param name="partner">the name of the partner</param>
    public string DescribeCasts(string partner) =>
        $"{partner} casts something in the same moment, {Times} of {All} times (first in packet {Packet}): a scene of both, and two timers would drift apart. " +
        "See sniff_scene_draft from that packet on";
}
