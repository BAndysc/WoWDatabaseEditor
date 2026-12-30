using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Creatures which chat all day long, alone or with each other: who only stands next to them when it says something plays no scene with them.</summary>
/// <param name="events">of the sniff</param>
public sealed class OwnChats(IReadOnlyList<SniffEvent> events)
{
    /// <summary>Who talks so often without the others, and says some of it again and again, does it on its own.</summary>
    private const int FewestTalks = 4, FewestRepeated = 2;
    /// <summary>A longer pause is one between two talks, and not between two lines.</summary>
    private const int TalkPauseMs = 15_000;
    /// <summary>What others say so close to it can belong to it.</summary>
    private const int SamePlayMs = 30_000;

    private readonly ILookup<uint, SniffEvent> lines = events.Where(e => e is { Type: SniffEventType.Chat, Entry: > 0, IsOfCreature: true, Text.Length: > 0 }).ToLookup(e => e.Entry!.Value);
    private readonly Dictionary<(uint Entry, uint Other), bool> known = new();

    /// <summary>It chats at many times when none of the others says anything.</summary>
    public bool ChatsWithout(uint entry, IEnumerable<uint> others) => others.All(other => ChatsWithout(entry, other));

    private bool ChatsWithout(uint entry, uint other)
    {
        if (known.TryGetValue((entry, other), out var chats))
            return chats;
        var ofOther = lines[other].Select(l => l.TimeMs).ToList();
        var (talks, last, said) = (0, (long?)null, new Dictionary<string, int>());
        foreach (var line in lines[entry])
        {
            if (ofOther.Exists(time => Math.Abs(time - line.TimeMs) <= SamePlayMs))
                continue;
            if (last is not { } before || line.TimeMs - before > TalkPauseMs)
                ++talks;
            last = line.TimeMs;
            said[line.Text!] = said.GetValueOrDefault(line.Text!) + 1;
        }
        return known[(entry, other)] = talks >= FewestTalks && said.Values.Count(times => times > 1) >= FewestRepeated;
    }

    /// <summary>Takes the chats out of a talk near them.</summary>
    /// <param name="talk">the lines of all</param>
    /// <param name="creatures">the guids: what is said to others is said to a player</param>
    /// <returns>the talk without them, and then each chat</returns>
    public IEnumerable<List<SniffEvent>> Split(List<SniffEvent> talk, Func<string, bool> creatures)
    {
        var groups = GroupsOf(talk);
        if (groups.Count < 2)
            return [talk];
        var chats = groups.Where(own => own.TrueForAll(l => l.Target is not { } target || creatures(target)) &&
                                        own.Select(l => l.Entry!.Value).Distinct().ToList() is var entries &&
                                        talk.Select(l => l.Entry!.Value).Except(entries).ToList() is { Count: > 0 } others && entries.TrueForAll(e => ChatsWithout(e, others))).ToList();
        // (nobody is left who plays something else)
        if (chats.Count == 0 || chats.Count == groups.Count)
            return [talk];
        var left = chats.SelectMany(c => c).ToHashSet();
        return chats.Prepend([.. talk.Where(l => !left.Contains(l))]);
    }

    /// <summary>Who speaks to each other.</summary>
    private static List<List<SniffEvent>> GroupsOf(List<SniffEvent> talk)
    {
        var groups = new List<(HashSet<string> Members, List<SniffEvent> Lines)>();
        foreach (var line in talk)
        {
            var speaker = line.Guid!;
            var same = groups.Where(g => g.Members.Contains(speaker) || line.Target != null && g.Members.Contains(line.Target)).ToList();
            groups.RemoveAll(same.Contains);
            HashSet<string> members = [speaker, .. same.SelectMany(g => g.Members)];
            if (line.Target != null)
                members.Add(line.Target);
            groups.Add((members, [.. same.SelectMany(g => g.Lines), line]));
        }
        return [.. groups.Select(g => g.Lines)];
    }
}
