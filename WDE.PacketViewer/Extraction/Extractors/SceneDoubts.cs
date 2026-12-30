using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Lines which came one after another by chance: each has a reason of its own, a timed scene of them would be wrong.</summary>
internal static class SceneDoubts
{
    /// <summary>So often the first line has to be said more than the whole scene.</summary>
    private const int OftenAlone = 3;
    /// <summary>With fewer times it can be chance: the player left, and did not hear the rest.</summary>
    private const int EnoughAlone = 5;

    /// <summary>What a creature says so soon after its spawn is of its spawn.</summary>
    private const int AfterSpawnMs = 5000;

    /// <summary>With fewer speakers a scene can have the same line twice.</summary>
    private const int Crowd = 4;
    /// <summary>In percent, of the lines of a scene.</summary>
    private const int ManyRepeats = 50;

    /// <param name="plays">of one scene</param>
    /// <param name="sniffs">the events</param>
    /// <returns>why it is none, null = it looks like one</returns>
    public static string? Find(IReadOnlyList<SeenScene> plays, IReadOnlyList<SniffEventCollector> sniffs)
    {
        var scene = plays[0];
        if (scene.Escort != null || scene.Lines.Count < 2)
            return null;
        var speakers = scene.Lines.Select(l => l.Guid).Distinct().Count();
        var isOfOneEntry = speakers > 1 && IsOfOneEntry(scene);
        if (isOfOneEntry && speakers == scene.Lines.Count && sniffs.ElementAtOrDefault(scene.Sniff) is { } own && scene.Lines.TrueForAll(l => HasJustSpawned(own, l)))
            return $"{speakers} creatures of the same entry say one line each, right after their own spawn: an event of the spawn says one of the lines, and no scene";
        var repeats = scene.Lines.Count - scene.Lines.DistinctBy(l => (l.Entry, l.Text)).Count();
        if (speakers >= Crowd && Amounts.IsAtLeast(repeats, scene.Lines.Count, ManyRepeats))
            return $"{speakers} creatures say {scene.Lines.Count} lines, and {repeats} of them are repeats of others: rather each one speaks at times of its own";
        if (isOfOneEntry && plays.Skip(1).Any(p => IsAnother(scene, p)))
            return $"{speakers} creatures of the same entry say the lines, and other times they say others: rather each one speaks on its own";
        if (speakers == 1 && plays.Skip(1).Any(p => IsAnother(scene, p)))
            return "Other times it says something else after the same line: rather each line has a reason of its own";

        if (speakers == 1 && plays.Count == 1 && sniffs.ElementAtOrDefault(scene.Sniff) is { } seen && AreToOthers(seen, scene))
            return "It says each line to another creature, and none of them answers: rather places on its way make it speak (often hidden creatures there, whose spell hits it), and each line has a reason of its own";

        if (LooseLineOf(plays) is { } loose)
            return $"\"{SceneText.Shorten(loose.Line.Text!)}\" comes {loose.ShortestMs.Seconds()} - {loose.LongestMs.Seconds()} after the line before it: a script waits the same time in every play, so rather it has a reason of its own";

        var first = scene.Lines[0];
        var starts = sniffs.SelectMany(s => s.Events).Count(e => e.Type == SniffEventType.Chat && e.Entry == first.Entry && e.Text == first.Text);
        return scene.Lines.TrueForAll(l => l.Guid == first.Guid) && starts >= EnoughAlone && starts > plays.Count * OftenAlone
            ? $"The first line is said {starts} times, and only {plays.Count} times something follows: rather what follows has a reason of its own" : null;
    }

    /// <summary>A companion comments the places to which it comes: the lines are for the triggers there.</summary>
    private static bool AreToOthers(SniffEventCollector sniff, SeenScene scene) =>
        scene.Lines.TrueForAll(l => l.Target is { } target && target != l.Guid && sniff.EventsByGuid[target].Any(e => e.IsOfCreature)) && scene.Lines.DistinctBy(l => l.Target).Count() == scene.Lines.Count;

    /// <summary>In percent, and at least the time: a pause which differs more is none of a script.</summary>
    private const int OtherPausePct = 200, OtherPauseMs = 2000;

    /// <param name="Line">which comes sooner or later after the one before</param>
    /// <param name="ShortestMs">in one play</param>
    /// <param name="LongestMs">in another one</param>
    private readonly record struct LooseLine(SniffEvent Line, long ShortestMs, long LongestMs);

    /// <summary>The first line whose pause is another one in every play.</summary>
    private static LooseLine? LooseLineOf(IReadOnlyList<SeenScene> plays)
    {
        var lines = plays[0].Lines;
        for (int i = 1; i < lines.Count; ++i)
        {
            var (before, line) = (lines[i - 1], lines[i]);
            var pauses = plays.Select(p => PauseIn(p, before, line)).OfType<long>().ToList();
            if (pauses.Count >= FewestPauses && pauses.Max() - pauses.Min() >= OtherPauseMs && Amounts.IsAtLeast(pauses.Max(), pauses.Min(), OtherPausePct))
                return new LooseLine(line, pauses.Min(), pauses.Max());
        }
        return null;
    }

    private const int FewestPauses = 3;

    /// <returns>null = the two lines do not follow each other in the play</returns>
    private static long? PauseIn(SeenScene play, SniffEvent before, SniffEvent line)
    {
        for (int i = 1; i < play.Lines.Count; ++i)
            if (IsSame(play.Lines[i - 1], before) && IsSame(play.Lines[i], line))
                return play.Lines[i].TimeMs - play.Lines[i - 1].TimeMs;
        return null;

        static bool IsSame(SniffEvent a, SniffEvent b) => a.Entry == b.Entry && a.Text == b.Text;
    }

    /// <summary>Several creatures of one entry, and each one speaks because a spell hit it: nobody talks to the others.</summary>
    /// <param name="scene">with its lines</param>
    /// <param name="answers">of the sniffs</param>
    internal static bool AreAnswers(SeenScene scene, HitLineFinder answers) => scene.Lines.Count > 1 && scene.Lines.DistinctBy(l => l.Guid).Count() == scene.Lines.Count && IsOfOneEntry(scene) &&
        scene.Lines[0].Entry is { } entry && answers.Find(entry) is { } found && scene.Lines.TrueForAll(l => found.Line.Texts.Contains(l.Text));

    /// <summary>One creature speaks, and at least one of its lines comes because somebody died: that is a scene of its own, which begins with the death.</summary>
    /// <param name="scene">with its lines</param>
    /// <param name="answers">of the sniffs</param>
    internal static bool IsAnswerToDeath(SeenScene scene, DeathAnswerFinder answers) => IsOfOneEntry(scene) && scene.Lines[0].Entry is { } entry && answers.Of(entry) is { } found &&
        scene.Lines.Exists(l => found.Answers.Any(a => a.Sniff == scene.Sniff && a.Line.Packet == l.Packet));

    /// <summary>All speakers are of the same entry.</summary>
    public static bool IsOfOneEntry(SeenScene scene) => scene.Lines.TrueForAll(l => l.Entry == scene.Lines[0].Entry);

    private static bool HasJustSpawned(SniffEventCollector sniff, SniffEvent line) =>
        sniff.EventsByGuid[line.Guid!].Any(e => e.Type == SniffEventType.Spawn && line.TimeMs - e.TimeMs is >= 0 and <= AfterSpawnMs);

    /// <summary>It has other lines, or the same ones in another order.</summary>
    private static bool IsAnother(SeenScene scene, SeenScene other)
    {
        var texts = scene.Lines.Select(l => l.Text).ToList();
        var last = -1;
        foreach (var line in other.Lines)
        {
            var at = texts.IndexOf(line.Text, last + 1);
            if (at < 0)
                return true;
            last = at;
        }
        return false;
    }
}
