using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SeenWanderDistancesTests
{
    private const uint Kobold = 6, Wolf = 7;
    private const int ManyMoves = 20, FewMoves = 4;

    private static SniffedObject Creature(uint entry, float distance, int moves, int map = 0)
    {
        var creature = new SniffedObject { Guid = new UniversalGuid { Entry = entry }, GuidString = "", Map = map, Moves = moves, RandomRatio = 1 };
        var track = new MovementTrack();
        track.Points.Add(new TrackPoint(new Vector3(0, 0, 0)));
        for (int i = 0; i < moves; ++i)
        {
            var (y, x) = MathF.SinCos(MathF.Tau * i / moves);
            track.Points.Add(new TrackPoint(new Vector3(x * distance, y * distance, 0)));
        }
        creature.Tracks.Add(track);
        return creature;
    }

    private static readonly SeenWanderDistances Seen = new([
        Creature(Kobold, 9.5f, ManyMoves), Creature(Kobold, 7.5f, ManyMoves), Creature(Kobold, 24.5f, ManyMoves), Creature(Kobold, 1.5f, FewMoves),
        Creature(Wolf, 9.5f, ManyMoves), Creature(Wolf, 9.5f, ManyMoves)
    ]);

    [Test]
    public void WhoWasSeenShortlyGoesAsFarAsTheOthers()
    {
        List<string> notes = [];
        Assert.That(Seen.Settle(Creature(Kobold, 2.5f, FewMoves), 3, FewMoves, notes), Is.EqualTo(10));
        Assert.That(notes, Is.EqualTo(new[] { "It was seen going only 3 yd far, but most others of the entry wander up to 10 yd" }));
    }

    [Test]
    public void WhoNeverGoesFarInManyMovesHasItsOwnDistance()
    {
        List<string> notes = [];
        Assert.That(Seen.Settle(Creature(Kobold, 2.5f, ManyMoves), 3, ManyMoves, notes), Is.EqualTo(3));
        Assert.That(notes, Is.Empty);
    }

    [Test]
    public void WhoWasSeenFurtherAwayStaysThere()
    {
        List<string> notes = [];
        Assert.That(Seen.Settle(Creature(Kobold, 14.5f, FewMoves), 15, FewMoves, notes), Is.EqualTo(15));
        Assert.That(notes, Is.Empty);
    }

    [Test]
    public void WhoWasSeenABitFurtherAwayIsLikeTheOthers()
    {
        List<string> notes = [];
        Assert.That(Seen.Settle(Creature(Kobold, 10.5f, ManyMoves), 11, ManyMoves, notes), Is.EqualTo(10));
        Assert.That(notes, Is.Empty);
    }

    [Test]
    public void TwoSayNothingAboutTheOthers() => Assert.That(Seen.Of(Creature(Wolf, 1, FewMoves)), Is.Null);

    [TestCase(5, false)]
    [TestCase(6, true)]
    public void ManyWhichWereSeenShortlyTellItTogether(int wolves, bool isKnown)
    {
        var seen = new SeenWanderDistances(Enumerable.Range(0, wolves).Select(_ => Creature(Wolf, 9.5f, FewMoves)));
        Assert.That(seen.Of(Creature(Wolf, 1, FewMoves)), Is.EqualTo(isKnown ? 10 : null));
    }

    [TestCase(9.5f, true)]
    [TestCase(25, false)]
    public void ItStaysWhereTheOthersWander(float distance, bool explains) =>
        Assert.That(Seen.Explains([Creature(Kobold, 1, FewMoves), Creature(Kobold, distance, FewMoves)]), Is.EqualTo(explains));

    [Test]
    public void WhoWasSeenShortlyCanBeAsFarAwayAsTheOthersGo() => Assert.That(Seen.CanBeAway(Creature(Kobold, 1, FewMoves - 1)), Is.EqualTo(10));

    [Test]
    public void WhoFollowsAPathIsNotAway()
    {
        var patrol = Creature(Kobold, 50, ManyMoves);
        patrol.RandomRatio = 0;
        Assert.That(Seen.CanBeAway(patrol), Is.Zero);
    }

    [Test]
    public void AWandererComesBackWhereItWalked()
    {
        var first = Creature(Kobold, 10, ManyMoves);
        var places = new List<SeenPlace> { new(Vector3.Zero, [first]) };
        var again = Creature(Kobold, 1, FewMoves);
        Assert.That(SpawnExtractor.SamePlace(places, again, new Vector3(0, 12, 0)), Is.Null);
        Assert.That(SpawnExtractor.SamePlace(places, again, new Vector3(0, 12, 0), wanders: true), Is.EqualTo(places[0]));
        Assert.That(SpawnExtractor.SamePlace(places, again, new Vector3(0, 30, 0), wanders: true), Is.Null);
    }

    [Test]
    public void AnotherMapSaysNothing() => Assert.That(Seen.Of(Creature(Kobold, 1, FewMoves, map: 1)), Is.Null);
}
