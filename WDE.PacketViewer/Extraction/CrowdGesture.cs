using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>A crowd which plays the same emote in the same moment, because somebody speaks to it: the script of the speaker does that.</summary>
/// <param name="Emote">which all play</param>
/// <param name="Units">so many creatures at once, at most</param>
/// <param name="Speaker">the entry of who speaks</param>
/// <param name="Line">what it says before the first time</param>
/// <param name="DelayMs">from the line to the emotes</param>
/// <param name="Packet">of the first emote</param>
internal readonly record struct CrowdGesture(uint Emote, int Units, uint Speaker, string Line, long DelayMs, int Packet)
{
    /// <summary>Fewer can meet by chance.</summary>
    private const int LeastUnits = 5;
    private const int TogetherMs = 500;
    /// <summary>Nobody reacts later to a line.</summary>
    private const int ReactionMs = 4000;
    /// <summary>Of the times in which they play it together, in percent: a crowd with one timer has a line before it only sometimes.</summary>
    private const int MostAnswers = 75;

    /// <param name="sniffs">the events of each, in the order of time</param>
    /// <param name="entry">of the crowd</param>
    /// <returns>the biggest one, null = none</returns>
    public static CrowdGesture? Find(IEnumerable<IReadOnlyList<SniffEvent>> sniffs, uint entry)
    {
        var answers = new List<CrowdGesture>();
        var all = new Dictionary<uint, int>();
        var units = new HashSet<string>();
        foreach (var events in sniffs)
        {
            var seenUntil = new Dictionary<uint, long>();
            for (int i = 0; i < events.Count; ++i)
            {
                if (events[i] is not { Type: SniffEventType.Emote, Emote: { } emote, IsOfCreature: true } first || first.Entry != entry || first.InCombat == true ||
                    seenUntil.TryGetValue((uint)emote, out var until) && first.TimeMs <= until)
                    continue;
                units.Clear();
                for (int j = i; j < events.Count && events[j].TimeMs <= first.TimeMs + TogetherMs; ++j)
                    if (events[j].Type == SniffEventType.Emote && events[j].Entry == entry && events[j].Emote == emote && events[j].Guid is { } guid)
                        units.Add(guid);
                if (units.Count < LeastUnits)
                    continue;
                seenUntil[(uint)emote] = first.TimeMs + TogetherMs;
                all[(uint)emote] = all.GetValueOrDefault((uint)emote) + 1;
                if (LineBefore(events, i, entry) is { Entry: { } speaker, Text: { } text } line)
                    answers.Add(new CrowdGesture((uint)emote, units.Count, speaker, text, first.TimeMs - line.TimeMs, first.Packet));
            }
        }
        return answers.GroupBy(a => a.Emote).Where(g => Amounts.IsAtLeast(g.Count(), all[g.Key], MostAnswers)).Select(g => g.MaxBy(a => a.Units)).Cast<CrowdGesture?>().MaxBy(a => a!.Value.Units);
    }

    /// <summary>The last line of somebody else.</summary>
    private static SniffEvent? LineBefore(IReadOnlyList<SniffEvent> events, int index, uint entry)
    {
        for (int i = index - 1; i >= 0 && events[index].TimeMs - events[i].TimeMs <= ReactionMs; --i)
            if (events[i] is { Type: SniffEventType.Chat, IsOfCreature: true } line && line.Entry != entry && !string.IsNullOrEmpty(line.Text))
                return line;
        return null;
    }

    /// <param name="speaker">the name of who speaks</param>
    /// <param name="emote">the name of the emote</param>
    public string Describe(string speaker, string emote) =>
        $"{Units} of them play {emote} together, {DelayMs.Seconds()} after the line \"{Line}\" of {speaker} ({Speaker}, packet {Packet}): " +
        "the script of the speaker lets all around play it, no timer of their own";
}
