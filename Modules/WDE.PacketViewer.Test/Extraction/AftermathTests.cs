using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class AftermathTests
{
    private const int Minute = 60_000;
    private const uint Sleeps = 3;

    private static SniffEvent Event(SniffEventType type, long time, string guid) => new() { TimeMs = time, Type = type, Guid = guid };

    /// <summary>It wakes up, says thanks, walks off and is gone.</summary>
    private static Aftermath.Answer Answer(int number, int walks = 1500, int gone = 7400, bool stands = true)
    {
        var (guid, time) = (number.ToString(), (long)number * Minute);
        var line = Event(SniffEventType.Chat, time, guid);
        var events = new List<SniffEvent> { line, Event(SniffEventType.Move, time + walks, guid), Event(SniffEventType.Despawn, time + gone, guid) };
        if (stands)
            events.Insert(0, new SniffEvent { TimeMs = time - 50, Type = SniffEventType.StandState, Guid = guid, Id = 0, OldValue = Sleeps });
        return new Aftermath.Answer(events, line);
    }

    [Test]
    public void WhatComesEachTimeBelongsToTheAnswer() =>
        Assert.That(Aftermath.Find([Answer(1), Answer(2, gone: 7600), Answer(3, gone: 7300)]), Is.EqualTo(new Aftermath(new PoseChange(0, Sleeps), 1500, new TimeRange(7300, 7600), 3)));

    [TestCase(false, 7400, null, 7400, Description = "only one stood up")]
    [TestCase(true, 11500, 0u, 9450, Description = "a longer way")]
    [TestCase(true, 40000, 0u, null, Description = "that is something else")]
    public void WhatComesOnlySometimesIsLeftOut(bool stands, int gone, uint? pose, int? expected)
    {
        var after = Aftermath.Find([Answer(1), Answer(2, 1500, gone, stands), Answer(3, 1500, gone, stands)]);
        Assert.That((after?.Stands?.To, after?.Gone?.Middle), Is.EqualTo((pose, expected)));
    }

    [Test]
    public void TwoAreTooFew() => Assert.That(Aftermath.Find([Answer(1), Answer(2)]), Is.Null);

    [Test]
    public void OnlyTheLastLineOfACreatureIsFollowed() => Assert.That(Aftermath.Find([.. Enumerable.Repeat(Answer(1), 5)]), Is.Null);
}
