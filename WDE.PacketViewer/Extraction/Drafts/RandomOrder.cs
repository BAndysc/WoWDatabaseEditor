using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Lines which a creature says in another order every time, e.g. it asks the player for one of several things until it has enough. One play of it is no script.</summary>
/// <param name="Plays">how often the sniff has it</param>
/// <param name="Rounds">so often the creature chose in a play</param>
/// <param name="Choices">it says one line of each, in this order</param>
/// <param name="Beginnings">the first lines of the plays, when they are no choice</param>
/// <param name="Endings">the last lines, when they are no choice</param>
public sealed record RandomOrder(int Plays, LineRange Rounds, IReadOnlyList<LineChoice> Choices, IReadOnlyList<string> Beginnings, IReadOnlyList<string> Endings)
{
    /// <summary>A longer silence is between two plays.</summary>
    private const int MaxPause = 20000;
    /// <summary>Two lines which change places can be a line which is said again.</summary>
    private const int MinMixedLines = 3;
    /// <summary>What comes that long before or after a line comes with it.</summary>
    private const int TogetherMs = 1000;
    /// <summary>What happens with a line must rarely happen with the other ones.</summary>
    private const double MostOfTimes = 0.6;
    /// <summary>Once is a chance.</summary>
    private const int MinAnswers = 2;

    public const string Warning = "The lines come in another order every time: do not script one play. Choose a line of each group at random, wait for what the player does, and count the rounds";

    /// <summary>Whether the lines of a scene are chosen at random. One of them can also be said somewhere else, unless the rest is of a play, too: that one ended early.</summary>
    public bool IsIn(IEnumerable<string?> lines)
    {
        var said = lines.OfType<string>().Distinct().ToList();
        var chosen = said.Count(text => Choices.Any(c => c.Lines.Any(l => l.Text == text)));
        return chosen >= 2 || chosen == 1 && said.Count > 1 && said.All(text => Beginnings.Contains(text) || Endings.Contains(text) || Choices.Any(c => c.Lines.Any(l => l.Text == text)));
    }

    /// <param name="events">of the sniff</param>
    /// <param name="entry">of the creature which speaks</param>
    /// <returns>null = the order is always the same, or it was not seen often enough</returns>
    public static RandomOrder? Find(IReadOnlyList<SniffEvent> events, uint entry)
    {
        var plays = PlaysOf(events, entry);
        var order = new LineOrder(plays);
        var mixed = order.FindMixed();
        if (mixed.Count < MinMixedLines)
            return null;
        var choices = order.FindChoices();
        if (!choices.Any(c => c.Any(mixed.Contains)))
            choices = [mixed];
        var chosen = choices.SelectMany((c, i) => c.Select(text => (text, i))).ToDictionary(c => c.text, c => c.i);
        var ofChoices = plays.Where(p => p.Any(l => chosen.ContainsKey(l.Text!))).ToList();
        var rounds = ofChoices.Select(p => p.Count(l => chosen.TryGetValue(l.Text!, out var choice) && choice == 0)).ToList();
        var answers = new AnswerFinder(events, ofChoices);
        return new RandomOrder(ofChoices.Count, LineRange.Of(rounds.Select(r => (long)r)),
            [.. choices.Select(c => new LineChoice([.. c.Select(answers.Describe).OrderByDescending(l => l.Times)], LineRange.Of(PausesAfter(ofChoices, c))))],
            NotChosen(ofChoices.Select(p => p[0])), NotChosen(ofChoices.Select(p => p[^1])));

        List<string> NotChosen(IEnumerable<SniffEvent> lines) => [.. lines.Select(l => l.Text!).Where(text => !chosen.ContainsKey(text)).Distinct()];
    }

    private static List<List<SniffEvent>> PlaysOf(IReadOnlyList<SniffEvent> events, uint entry)
    {
        var plays = new List<List<SniffEvent>>();
        // two of the entry can speak at the same time
        var last = new Dictionary<string, List<SniffEvent>>();
        foreach (var e in events)
        {
            if (e is not { Type: SniffEventType.Chat, Text.Length: > 0, IsOfCreature: true, Guid: { } guid } || e.Entry != entry || e.InCombat == true)
                continue;
            if (!last.TryGetValue(guid, out var play) || e.TimeMs - play[^1].TimeMs > MaxPause)
                plays.Add(play = last[guid] = []);
            play.Add(e);
        }
        return plays;
    }

    private static IEnumerable<long> PausesAfter(IEnumerable<List<SniffEvent>> plays, IReadOnlyCollection<string> lines) =>
        plays.SelectMany(p => p.Zip(p.Skip(1)).Where(pair => lines.Contains(pair.First.Text!)).Select(pair => pair.Second.TimeMs - pair.First.TimeMs));

    /// <summary>A line of text for each thing which a reader has to know.</summary>
    public IEnumerable<string> Describe(ICachedDatabaseProvider database, IDbcSpellService spells)
    {
        yield return $"The order is random, it was played {Plays} time{(Plays == 1 ? "" : "s")}";
        if (Beginnings.Count > 0)
            yield return $"It begins with: {Quoted(Beginnings)}";
        for (int i = 0; i < Choices.Count; ++i)
        {
            var pause = Choices[i].NextAfterMs;
            yield return (i == 0 ? "One of these" : "Then one of these") + (pause.Max > 0 ? $", the next line comes after {pause.Min / 1000f:0.#} to {pause.Max / 1000f:0.#} s" : "") + ":";
            foreach (var line in Choices[i].Lines)
                yield return $"    {line.Times}x  {line.Text}{DescribeAnswer(line)}";
        }
        yield return Rounds.Min == Rounds.Max ? $"That goes on for {Rounds.Min} rounds" : $"That goes on for {Rounds.Min} to {Rounds.Max} rounds";
        if (Endings.Count > 0)
            yield return $"It ends with: {Quoted(Endings)}";

        string DescribeAnswer(RandomLine line)
        {
            var parts = new List<string>();
            if (line.Comes is { } creature)
                parts.Add($"{database.GetCachedCreatureTemplate(creature)?.Name} ({creature}) comes with it");
            if (line.PlayerUses is { } used)
                parts.Add($"the player uses {database.GetCachedGameObjectTemplate(used)?.Name} ({used})");
            if (line.PlayerCasts is { } spell)
                parts.Add($"the player casts {spells.Named(spell)}");
            return parts.Count == 0 ? "" : $"  ({string.Join(", ", parts)})";
        }
    }

    private static string Quoted(IEnumerable<string> lines) => string.Join(" or ", lines.Select(l => $"\"{l}\""));

    /// <summary>What comes after what.</summary>
    private sealed class LineOrder
    {
        private readonly HashSet<(string Before, string After)> next = [], later = [];
        private readonly List<string> texts;

        public LineOrder(IReadOnlyList<List<SniffEvent>> plays)
        {
            texts = [.. plays.SelectMany(p => p).Select(l => l.Text!).Distinct()];
            foreach (var play in plays)
            {
                var before = new HashSet<string>();
                for (int i = 0; i < play.Count; ++i)
                {
                    var text = play[i].Text!;
                    if (i > 0)
                        next.Add((play[i - 1].Text!, text));
                    foreach (var earlier in before)
                        later.Add((earlier, text));
                    before.Add(text);
                }
            }
        }

        /// <summary>Lines which come before and after each other. (A talk which only starts again does that, too, but there each line has always the same next one.)</summary>
        public List<string> FindMixed()
        {
            var mixed = texts.Where(a => texts.Count(b => a != b && later.Contains((a, b)) && later.Contains((b, a))) >= MinMixedLines - 1).ToList();
            return mixed.Count(a => mixed.Count(b => a != b && next.Contains((a, b))) >= 2) >= 2 ? mixed : [];
        }

        /// <summary>Lines which stand at the same place: the same ones come before and after them, and none of them comes after another one.</summary>
        public List<List<string>> FindChoices()
        {
            var choices = new List<List<string>>();
            foreach (var text in texts)
                if (choices.Find(c => c.Any(other => AreAtSamePlace(text, other)) && !c.Any(other => next.Contains((text, other)) || next.Contains((other, text)))) is { } choice)
                    choice.Add(text);
                else
                    choices.Add([text]);
            choices.RemoveAll(c => c.Count == 1);
            return choices;
        }

        private bool AreAtSamePlace(string a, string b) =>
            texts.Any(t => next.Contains((t, a)) && next.Contains((t, b))) && texts.Any(t => next.Contains((a, t)) && next.Contains((b, t)));
    }

    /// <summary>What comes with a line, and what the player does until the next one.</summary>
    private sealed class AnswerFinder
    {
        private enum AnswerKind
        {
            Comes,
            PlayerUses,
            PlayerCasts
        }

        private readonly record struct Answer(AnswerKind Kind, uint Id);

        private readonly Dictionary<string, int> times = [];
        private readonly Dictionary<Answer, int> all = [];
        private readonly Dictionary<(string Text, Answer Answer), int> ofLine = [];

        public AnswerFinder(IReadOnlyList<SniffEvent> events, IEnumerable<List<SniffEvent>> plays)
        {
            var seen = new HashSet<Answer>();
            foreach (var play in plays)
                for (int i = 0; i < play.Count; ++i)
                {
                    var line = play[i];
                    Increase(times, line.Text!);
                    seen.Clear();
                    var end = i + 1 < play.Count ? play[i + 1].TimeMs : line.TimeMs + TogetherMs;
                    for (int k = events.FirstAt(line.TimeMs - TogetherMs); k < events.Count && events[k].TimeMs < end; ++k)
                        if (AnswerOf(events[k], line) is { } answer && seen.Add(answer))
                        {
                            Increase(all, answer);
                            Increase(ofLine, (line.Text!, answer));
                        }
                }
        }

        private static Answer? AnswerOf(SniffEvent e, SniffEvent line) => e switch
        {
            { Type: SniffEventType.Spawn, IsOfCreature: true, Entry: { } entry } when e.TimeMs <= line.TimeMs + TogetherMs => new(AnswerKind.Comes, entry),
            { Type: SniffEventType.PlayerUseGameobject, Entry: { } entry } when e.Packet > line.Packet => new(AnswerKind.PlayerUses, entry),
            { Type: SniffEventType.SpellCast, ObjectType: UniversalHighGuid.Player, Spell: { } spell } when e.Packet > line.Packet => new(AnswerKind.PlayerCasts, spell),
            _ => null
        };

        public RandomLine Describe(string text) => new(text, times[text], Find(text, AnswerKind.Comes), Find(text, AnswerKind.PlayerUses), Find(text, AnswerKind.PlayerCasts));

        private uint? Find(string text, AnswerKind kind)
        {
            var best = ofLine.Where(o => o.Key.Text == text && o.Key.Answer.Kind == kind && o.Value >= MinAnswers && o.Value * 2 >= times[text] && o.Value >= all[o.Key.Answer] * MostOfTimes).ToList();
            return best.Count == 0 ? null : best.MaxBy(o => o.Value).Key.Answer.Id;
        }

        private static void Increase<T>(Dictionary<T, int> counts, T key) where T : notnull => counts[key] = counts.GetValueOrDefault(key) + 1;
    }
}

/// <summary>One of the lines is said.</summary>
/// <param name="Lines">the most frequent one first</param>
/// <param name="NextAfterMs">the pause until the next line, a maximum of 0 = there was none</param>
public sealed record LineChoice(IReadOnlyList<RandomLine> Lines, LineRange NextAfterMs);

/// <param name="Text">what is said</param>
/// <param name="Times">how often</param>
/// <param name="Comes">the creature which spawns with it, null = none</param>
/// <param name="PlayerUses">the object which the player uses then, null = none</param>
/// <param name="PlayerCasts">the spell which the player casts then, null = none</param>
public sealed record RandomLine(string Text, int Times, uint? Comes, uint? PlayerUses, uint? PlayerCasts);

public readonly record struct LineRange(long Min, long Max)
{
    public static LineRange Of(IEnumerable<long> values)
    {
        var all = values.ToList();
        return all.Count == 0 ? default : new LineRange(all.Min(), all.Max());
    }
}
