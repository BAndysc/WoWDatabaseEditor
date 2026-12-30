using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class LooseLinesTests
{
    private const uint Sentinel = 45277;
    private const int Minute = 60_000;
    private const string Hello = "Well met.", Bye = "Farewell for now.";

    private static SniffEvent Event(int play, long time, SniffEventType type, string? text = null) =>
        new() { TimeMs = play * Minute + time, Type = type, Entry = Sentinel, Guid = $"{play}", Text = text, ObjectType = UniversalHighGuid.Creature };

    private static SceneStep Step(long time, string? text = null) => new() { Kind = text == null ? SceneStepKind.Cast : SceneStepKind.Talk, Entry = Sentinel, Actor = "0", Time = time, Text = text };

    /// <param name="pauses">of each play, null = it goes away after the first line</param>
    /// <param name="goneAfter">when it goes away then</param>
    /// <param name="goes">how</param>
    private static LooseLine? Find(IReadOnlyList<int?> pauses, long goneAfter = 12_000, SniffEventType goes = SniffEventType.Despawn)
    {
        List<SniffEvent> events = [.. pauses.SelectMany((pause, play) => new[] { Event(play, 0, SniffEventType.Chat, Hello), pause is { } ms ? Event(play, ms, SniffEventType.Chat, Bye) : Event(play, goneAfter, goes) })];
        return new LooseLineFinder(events, events.ToLookup(e => e.Guid!)).Find([Step(0, Hello), Step(pauses[0]!.Value, Bye)]).SingleOrDefault();
    }

    [Test]
    public void ALineWithAnotherPauseEachTimeIsLoose()
    {
        var loose = Find([12_000, 2_100, 8_900])!;
        Assert.That((loose.Said, loose.Plays, loose.After, loose.IsSeldom), Is.EqualTo((3, 3, new TimeRange(2_100, 12_000), false)));
    }

    [Test]
    public void TheSamePauseIsOfAScript() => Assert.That(Find([5_000, 5_300, 5_100, 4_900]), Is.Null);

    [TestCase(12_000, SniffEventType.Despawn, true)]
    [TestCase(3_000, SniffEventType.Despawn, false, Description = "it had no time to say it")]
    [TestCase(12_000, SniffEventType.OutOfRange, false, Description = "nobody hears it any more")]
    [TestCase(12_000, SniffEventType.CombatEnter, false, Description = "a fight stops the scene")]
    public void ALineWhichIsMissingMostlyIsSeldom(long goneAfter, SniffEventType goes, bool isSeldom) =>
        Assert.That(Find([10_000, null, null, null, null], goneAfter, goes)?.IsSeldom ?? false, Is.EqualTo(isSeldom));

    [Test]
    public void AnotherLineInsteadOfItIsRandom()
    {
        List<SniffEvent> events = [.. Enumerable.Range(0, 6).SelectMany(play => new[] { Event(play, 0, SniffEventType.Chat, Hello), Event(play, 5_000, SniffEventType.Chat, $"{play}") })];
        Assert.That(new LooseLineFinder(events, events.ToLookup(e => e.Guid!)).Find([Step(0, Hello), Step(5_000, "0")]), Is.Empty);
    }

    [Test]
    public void WhatComesWithTheLineGoesWithIt()
    {
        List<SceneStep> steps = [Step(0, Hello), Step(200), Step(12_000), Step(12_100, Bye), Step(13_000)];
        var rest = LooseLineFinder.CutAt(steps, new LooseLine(steps[3], steps[0], 1, 5, default));
        Assert.That(steps.Select(s => s.Time), Is.EqualTo(new long[] { 0, 200 }));
        Assert.That(rest.Select(s => s.Time), Is.EqualTo(new long[] { 12_000, 12_100, 13_000 }));
    }
}
