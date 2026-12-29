using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class RepeatedRoundTests
{
    private const int Second = 1000;

    private static List<SniffEvent> Emotes(int rounds, params (int Emote, int At, int Every)[] deeds) =>
        [.. deeds.SelectMany(d => Enumerable.Range(0, rounds).Select(i => new SniffEvent { Type = SniffEventType.Emote, Emote = d.Emote, TimeMs = (d.At + i * d.Every) * Second }))
            .OrderBy(e => e.TimeMs).Select((e, i) => { e.Packet = i; return e; })];

    [Test]
    public void OneListWhichBeginsAgain()
    {
        var round = RepeatedRound.Find(Emotes(3, (1, 0, 60), (2, 5, 60), (3, 12, 61), (4, 30, 60)));
        Assert.That(round, Is.EqualTo(new RepeatedRound(60 * Second, 3, 4, 0, 3)));
    }

    [Test]
    public void SomeRoundsWereNotSeen()
    {
        var events = Emotes(5, (1, 0, 60), (2, 5, 60), (3, 12, 60), (4, 30, 60)).Where(e => e.TimeMs is < 60 * Second or > 100 * Second).ToList();
        Assert.That(RepeatedRound.Find(events)?.PeriodMs, Is.EqualTo(60 * Second));
    }

    [Test]
    public void TimersOfTheirOwnAreNoRound() => Assert.That(RepeatedRound.Find(Emotes(4, (1, 0, 60), (2, 5, 40), (3, 12, 85), (4, 30, 25))), Is.Null);

    [Test]
    public void AllAtOnceIsOneTimer() => Assert.That(RepeatedRound.Find(Emotes(4, (1, 0, 60), (2, 0, 60), (3, 0, 60), (4, 0, 60))), Is.Null);
}
