using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>A line which a creature said, and its database does not have.</summary>
/// <param name="First">the first time</param>
/// <param name="Times">it was said</param>
/// <param name="Emote">which it always has, null = none</param>
/// <param name="Sound">its voice, null = none</param>
/// <param name="BroadcastText">0 = not found</param>
/// <param name="IsOfTalk">the creature said something else right before or after it</param>
public sealed record MissingLine(SniffEvent First, int Times, uint? Emote, uint? Sound, uint BroadcastText, bool IsOfTalk)
{
    public string Text => First.Text!;
    public CreatureTextType Type => (CreatureTextType)(First.ChatType ?? (int)CreatureTextType.Say);
}

/// <summary>A line of the database which means the same, but has other words.</summary>
/// <param name="Wrong">of the database</param>
/// <param name="Right">what was said</param>
public readonly record struct WrongLine(ICreatureText Wrong, MissingLine Right);

/// <summary>What has to happen with the lines which a creature said and its database does not have.</summary>
/// <param name="Wrong">to correct</param>
/// <param name="Variants">of the only group, whose lines are said at random</param>
/// <param name="Others">something has to say them: nobody knows yet what</param>
public sealed record MissingLines(IReadOnlyList<WrongLine> Wrong, IReadOnlyList<MissingLine> Variants, IReadOnlyList<MissingLine> Others)
{
    /// <summary>In milliseconds: lines of the same creature which come so close to each other are a talk.</summary>
    private const int TalkPauseMs = 60000;
    /// <summary>With fewer words two lines are alike by chance.</summary>
    private const int LeastSameWords = 3;
    /// <summary>Of the words of the shorter one, in percent.</summary>
    private const int LeastSamePercent = 50;

    public int Count => Wrong.Count + Variants.Count + Others.Count;

    /// <param name="lines">all which the creatures of the entry said, in the order of time</param>
    /// <param name="known">the lines of the database</param>
    /// <returns>each line once</returns>
    public static List<SniffEvent> NotKnown(IEnumerable<SniffEvent> lines, IReadOnlyList<ICreatureText> known) =>
        [.. lines.Where(l => l.Text != null).DistinctBy(l => l.Text).Where(l => !known.Any(k => SceneText.IsSameLine(k.Text, l.Text)))];

    /// <param name="lines">all which the creatures of the entry said, in the order of time</param>
    /// <param name="known">the lines of the database</param>
    /// <param name="broadcastTextOf">the id of a text, 0 = there is none</param>
    public static MissingLines Find(IReadOnlyList<SniffEvent> lines, IReadOnlyList<ICreatureText> known, Func<string, uint> broadcastTextOf)
    {
        var ofGuid = lines.Where(l => l.Guid != null).ToLookup(l => l.Guid!);
        var missing = new List<MissingLine>();
        foreach (var line in NotKnown(lines, known))
        {
            // (the core says the broadcast text, and not the one of the row)
            var broadcast = broadcastTextOf(line.Text!);
            if (broadcast != 0 && known.Any(k => k.BroadcastTextId == broadcast))
                continue;
            List<SniffEvent> said = [.. lines.Where(l => l.Text == line.Text)];
            missing.Add(new MissingLine(line, said.Count, said.TrueForAll(l => l.Emote == line.Emote) && line.Emote is > 0 and var emote ? (uint)emote : null,
                said.TrueForAll(l => l.Sound == line.Sound) && line.Sound is > 0 and var sound ? sound : null, broadcast,
                said.Exists(l => l.Guid != null && ofGuid[l.Guid].Any(other => other.Text != l.Text && Math.Abs(other.TimeMs - l.TimeMs) <= TalkPauseMs))));
        }
        var wrong = FindWrong(missing, [.. known.Where(k => k.BroadcastTextId == 0 && !lines.Any(l => SceneText.IsSameLine(k.Text, l.Text)))], broadcastTextOf);
        missing.RemoveAll(line => wrong.Exists(w => w.Right == line));
        // (a line which is always followed by others is no random one)
        var isRandom = known.Count > 1 && known.All(k => k.GroupId == known[0].GroupId);
        var variants = isRandom ? missing.FindAll(line => !line.IsOfTalk && known.Any(k => k.Type == line.Type)) : [];
        return new MissingLines(wrong, variants, [.. missing.Except(variants)]);
    }

    private readonly record struct Match(WrongLine Line, int SamePercent);

    /// <summary>Databases of old expansions have lines which somebody translated from another language: the real ones have an id, those have none.</summary>
    private static List<WrongLine> FindWrong(List<MissingLine> missing, List<ICreatureText> unheard, Func<string, uint> broadcastTextOf)
    {
        var matches = new List<Match>();
        foreach (var known in unheard)
            foreach (var line in missing)
                if (line.BroadcastText != 0 && CanBeTranslationOf(known, line.Text, line.Type) && broadcastTextOf(known.Text!) == 0)
                    matches.Add(new Match(new WrongLine(known, line), SamePercent(known.Text, line.Text)));
        var found = new List<WrongLine>();
        foreach (var match in matches.OrderByDescending(m => m.SamePercent))
            if (!found.Exists(f => f.Wrong == match.Line.Wrong || f.Right == match.Line.Right))
                found.Add(match.Line);
        return found;
    }

    /// <summary>The line has about the same words as the one of the database, which has no broadcast text.</summary>
    /// <param name="known">of the database: it is a translation when no broadcast text has its words</param>
    /// <param name="line">what was said</param>
    /// <param name="type">how it was said</param>
    internal static bool CanBeTranslationOf(ICreatureText known, string line, CreatureTextType type) =>
        known is { BroadcastTextId: 0, Text: not null } && known.Type == type && SamePercent(known.Text, line) >= LeastSamePercent;

    /// <summary>How many words of the shorter line the longer one has as well.</summary>
    internal static int SamePercent(string? one, string? other)
    {
        var (first, second) = (WordsOf(one), WordsOf(other));
        var same = first.Count(second.Contains);
        return same < LeastSameWords ? 0 : same * 100 / Math.Min(first.Count, second.Count);
    }

    private static HashSet<string> WordsOf(string? text)
    {
        var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var start = -1;
        for (int i = 0; i <= text?.Length; ++i)
        {
            var isLetter = i < text.Length && (char.IsLetter(text[i]) || text[i] == '\'');
            if (isLetter && start < 0)
                start = i;
            else if (!isLetter && start >= 0)
            {
                words.Add(text[start..i]);
                start = -1;
            }
        }
        return words;
    }
}
