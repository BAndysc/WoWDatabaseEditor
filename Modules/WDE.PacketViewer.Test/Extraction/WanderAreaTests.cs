using System.Numerics;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class WanderAreaTests
{
    private static SniffedObject Creature(float randomRatio, params (float x, float y)[] places)
    {
        var creature = new SniffedObject { Guid = new UniversalGuid(), GuidString = "", Map = 0, Moves = places.Length, RandomRatio = randomRatio };
        var track = new MovementTrack();
        foreach (var (x, y) in places)
            track.Points.Add(new TrackPoint(new Vector3(x, y, 0)));
        creature.Tracks.Add(track);
        return creature;
    }

    [Test]
    public void TheHomeIsAPlaceInTheMiddle() =>
        Assert.That(WanderArea.Of([Creature(1, (-10, 0), (0, 10), (1, 0), (10, 0), (0, -10))])?.Home, Is.EqualTo(new Vector3(1, 0, 0)));

    [Test]
    public void WhereItWasCalledToIsNotInItsArea()
    {
        var area = WanderArea.Of([Creature(1, (-10, 0), (0, 10), (0, 0), (10, 0), (0, -10), (50, 50))]);
        Assert.That(area, Is.EqualTo(new WanderArea(Vector3.Zero, 10, 10)));
    }

    [Test]
    public void WhoComesBackToTheSpawnLivesThere()
    {
        SniffedObject[] often = [Creature(1, (0, 0), (10, 0), (12, 5), (0.1f, 0), (14, 2), (8, 6))], once = [Creature(1, (0, 0), (10, 0), (12, 5), (14, 2), (8, 6))];
        Assert.That(WanderArea.DistanceFromSpawn(often, Vector3.Zero), Is.EqualTo(13).Within(2));
        Assert.That(WanderArea.DistanceFromSpawn(once, Vector3.Zero), Is.Null);
    }

    [Test]
    public void WhoFollowsAPathHasNoArea() => Assert.That(WanderArea.Of([Creature(0, (0, 0), (10, 0), (20, 0), (30, 0))]), Is.Null);

    [TestCase(1, true)]
    [TestCase(10, false, Description = "too far for one which wanders")]
    public void UnclearMovementInASmallAreaIsRandom(float scale, bool isArea) =>
        Assert.That(WanderArea.Of([Creature(0.5f, (0, 0), (6 * scale, 0), (2 * scale, 5 * scale), (-4 * scale, 3 * scale), (1 * scale, -5 * scale), (0, 0))]) != null, Is.EqualTo(isArea));

    /// <summary>It goes to corpses and back: its moves are not random, but it lives there.</summary>
    [TestCase(1, true)]
    [TestCase(8, false, Description = "it goes somewhere else")]
    public void WhoComesAndGoesInASmallAreaLivesThere(float scale, bool stays)
    {
        var unit = Creature(0, (0, 0), (10 * scale, 0), (12 * scale, 5 * scale));
        unit.Tracks.AddRange(Creature(0, (11 * scale, 4 * scale), (2 * scale, 8 * scale), (5 * scale, 3 * scale)).Tracks);
        Assert.That(WanderArea.StaysAround(unit) != null, Is.EqualTo(stays));
    }

    [Test]
    public void WhoWasSeenOnceOnlyPassed() => Assert.That(WanderArea.StaysAround(Creature(0, (0, 0), (10, 0), (12, 5), (11, 4), (2, 8))), Is.Null);

    [Test]
    public void FewMovesAreNoArea() => Assert.That(WanderArea.Of([Creature(1, (0, 0), (3, 3))]), Is.Null);

    [TestCase(0, true)]
    [TestCase(3, false, Description = "it ran to enemies and back")]
    public void MovesOfAFightAreNoRandomOnes(int fightMoves, bool isArea)
    {
        var creature = Creature(1, (0, 0), (10, 0), (0, 0), (0, 10), (0, 0));
        creature.FightMoves = fightMoves;
        Assert.That(WanderArea.Of([creature]) != null, Is.EqualTo(isArea));
    }

    [TestCase(100, false, Description = "a flying one")]
    [TestCase(200, true)]
    public void WhoRoamsVeryFarIsTold(float yards, bool isTooWide)
    {
        var area = WanderArea.Of([Creature(1, (-yards, 0), (0, yards), (0, 0), (yards, 0), (0, -yards))])!.Value;
        Assert.That((area.IsTooWide, area.Seen), Is.EqualTo((isTooWide, yards)));
        Assert.That(area.Distance < yards, Is.EqualTo(isTooWide));
    }

    [TestCase(8, true)]
    [TestCase(8.7f, false, Description = "close to it, but a new place")]
    public void WhoGoesBetweenTwoPlacesHasAPath(float again, bool isPath) =>
        Assert.That(WanderArea.ComesBackToPlaces([Creature(0, (8, 0), (20, 0), (again, 0), (again * 2.5f, 0))], Vector3.Zero), Is.EqualTo(isPath));
}
