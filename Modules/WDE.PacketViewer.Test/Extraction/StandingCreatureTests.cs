using System.Linq;
using System.Numerics;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class StandingCreatureTests
{
    private static uint StoodFor(params (SniffEventType Type, long Time, float X)[] events) =>
        StandingCreature.StoodFor(events.Select(e => new SniffEvent { Type = e.Type, TimeMs = e.Time, Position = [e.X, 0, 0] }), 1000, new Vector3(5, 0, 0));

    [Test]
    public void UntilItFights() => Assert.That(StoodFor((SniffEventType.CombatExit, 500, 5), (SniffEventType.StandState, 3000, 5), (SniffEventType.CombatEnter, 9000, 5)), Is.EqualTo(8000));

    [Test]
    public void ACorpseDoesNotStand() => Assert.That(StoodFor((SniffEventType.Death, 700, 4), (SniffEventType.StandState, 3000, 5), (SniffEventType.Despawn, 9000, 5)), Is.Zero);

    [Test]
    public void ARespawnedOneStands() =>
        Assert.That(StoodFor((SniffEventType.Death, 100, 4), (SniffEventType.Spawn, 700, 4), (SniffEventType.CombatEnter, 9000, 5)), Is.EqualTo(8000));

    [TestCase(20000, 19000u)]
    [TestCase(90000, 0u)]
    public void OutOfSightOnTheWay(long back, uint stood) =>
        Assert.That(StoodFor((SniffEventType.OutOfRange, 900, 4), (SniffEventType.InRange, back, 5), (SniffEventType.Move, back + 1000, 5)), Is.EqualTo(stood));

    [TestCase(20000, 5, 29000u, Description = "it is still there")]
    [TestCase(20000, 50, 3000u, Description = "it was somewhere else")]
    [TestCase(90000, 5, 3000u, Description = "it can have come back")]
    public void OutOfSight(long back, float x, uint stood) =>
        Assert.That(StoodFor((SniffEventType.OutOfRange, 4000, 5), (SniffEventType.InRange, back, x), (SniffEventType.CombatEnter, back + 10000, x)), Is.EqualTo(stood));
}
