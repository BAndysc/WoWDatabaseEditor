using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Pools;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class SharedSpotsTests
{
    private const uint Man = 5, Woman = 6, Child = 7;

    private readonly List<ICreature> spawns = [];
    private readonly List<SpawnChoice<ICreature>> choices = [];

    private ICreature AddSpawn(uint guid, uint entry, float x)
    {
        var spawn = Substitute.For<ICreature>();
        spawn.Guid.Returns(guid);
        spawn.Entry.Returns(entry);
        spawn.X.Returns(x);
        spawn.O.Returns(1);
        spawns.Add(spawn);
        return spawn;
    }

    private static SeenPlace Seen(uint entry, float x, int first = 0, int last = 10) => new(new Vector3(x, 0, 0), [new SniffedObject
    {
        Guid = new UniversalGuid { Entry = entry }, GuidString = $"{entry}/{x}", Map = 0,
        Sightings = { new Sighting(0, new SniffObjectInfo { Entry = entry, FirstPacket = first, LastPacket = last, FirstPosition = [x, 0, 0], FirstOrientation = 1 }) }
    }]);

    private SharedSpots Find(params SeenPlace[] places) => Find([], places);

    /// <param name="others">seen as well, with spawns</param>
    /// <param name="places">without spawns</param>
    private SharedSpots Find(IEnumerable<SniffedObject> others, params SeenPlace[] places)
    {
        var spots = new SharedSpots();
        spots.Add([.. others, .. places.SelectMany(p => p.Units)], [.. spawns.Select(OwnedSpot.Of)], choices.ToLookup(c => c.Spawn.Guid, c => c.Entry), _ => default, places);
        return spots;
    }

    [TestCase(1, false, ExtractionConfidence.Low, Description = "two single persons: one takes the place of the other")]
    [TestCase(1, true, ExtractionConfidence.Medium)]
    [TestCase(3, true, ExtractionConfidence.High)]
    public void ManySpotsAreNoChance(int spots, bool hasOtherSpawns, ExtractionConfidence confidence)
    {
        for (uint i = 0; i < spots; ++i)
            AddSpawn(100 + i, Man, i * 50);
        if (hasOtherSpawns)
        {
            AddSpawn(200, Man, 1000);
            AddSpawn(201, Woman, 1050);
        }
        var places = Enumerable.Range(0, spots).Select(i => Seen(Woman, i * 50)).ToArray();
        var found = Find(places);
        Assert.That(places.Select(p => found.Of(p)!.Confidence), Is.All.EqualTo(confidence));
        Assert.That(found.Of(places[0])!.Entries, Is.EqualTo(new[] { Man, Woman }));
    }

    [TestCase(0, true)]
    [TestCase(0.2f, false, Description = "it could be somebody beside it")]
    public void OnTheVerySameSpotTheFacingDoesNotMatter(float yards, bool isShared)
    {
        AddSpawn(100, Man, 0);
        var place = Seen(Woman, yards);
        place.Units[0].First.FirstOrientation = 2;
        Assert.That(Find(place).Of(place) != null, Is.EqualTo(isShared));
    }

    [TestCase(false, true)]
    [TestCase(true, false, Description = "the one of the database was there another time")]
    public void WhatNobodyEverSawThereIsReplaced(bool sawKnown, bool isReplaced)
    {
        const int spots = 5;
        for (uint i = 0; i < spots; ++i)
            AddSpawn(100 + i, Man, i * 50);
        var man = Seen(Man, 0, 20, 30).Units[0];
        man.DatabaseCreature = spawns[0];
        var places = Enumerable.Range(0, spots).Select(i => Seen(Woman, i * 50)).ToArray();
        var found = Find(sawKnown ? [man] : [], places);
        Assert.That(places.Select(p => found.Of(p)!.IsReplaced), Is.All.EqualTo(isReplaced));
    }

    [TestCase(3, 1000, true, Description = "the spawn is in the middle of the circle")]
    [TestCase(3, 1030, true, Description = "the spawn is on the circle")]
    [TestCase(3, 1015, false)]
    [TestCase(2, 1000, false, Description = "the two are not known to share spots")]
    public void WhoCirclesAroundTheSpawnOfItsTwinSharesIt(int exactSpots, float spawnX, bool isShared)
    {
        for (uint i = 0; i < exactSpots; ++i)
            AddSpawn(100 + i, Man, i * 50);
        AddSpawn(300, Man, spawnX);
        var circle = new MovementTrack { IsCyclic = true, Flies = true };
        for (var i = 0; i < 16; ++i)
            circle.Points.Add(new TrackPoint(new Vector3(1000 + 30 * MathF.Cos(i * MathF.Tau / 16), 30 * MathF.Sin(i * MathF.Tau / 16), 10)));
        var flyer = Seen(Woman, 970);
        flyer.Units[0].Moves = 1;
        flyer.Units[0].Tracks.Add(circle);
        var found = Find([.. Enumerable.Range(0, exactSpots).Select(i => Seen(Woman, i * 50)), flyer]);

        Assert.That(found.Of(flyer)?.Spawn.Guid, isShared ? Is.EqualTo(300) : Is.Null);
        if (isShared)
            Assert.That(found.Of(flyer)!.Confidence, Is.EqualTo(ExtractionConfidence.Medium));
    }

    /// <summary>A round of 60 yd, which begins at another point for each of them.</summary>
    [TestCase(0, 10, true)]
    [TestCase(0, 0, false, Description = "both walk there at the same time")]
    [TestCase(40, 10, false, Description = "only a part of the way is the same")]
    public void WhoWalksTheWayOfAnotherOneTakesTurnsWithIt(float aside, int first, bool isShared)
    {
        AddSpawn(100, Man, 0);
        AddSpawn(101, Man, 500);
        AddSpawn(102, Woman, 600);
        var (man, woman) = (Seen(Man, 0), Seen(Woman, aside + 60, first, first + 10));
        man.Units[0].DatabaseCreature = spawns[0];
        foreach (var (walker, x) in new[] { (man, 0f), (woman, aside) })
        {
            var round = new MovementTrack { IsCyclic = true };
            for (var i = 0; i < 16; ++i)
                round.Points.Add(new TrackPoint(new Vector3(x + 30 - 30 * MathF.Cos(i * MathF.Tau / 16), 30 * MathF.Sin(i * MathF.Tau / 16), 0)));
            walker.Units[0].Moves = 1;
            walker.Units[0].Tracks.Add(round);
        }
        var spot = Find(man.Units, woman).Of(woman);
        Assert.That(spot?.Spawn.Guid, isShared ? Is.EqualTo(100) : Is.Null);
        Assert.That(spot?.IsSameWay, isShared ? Is.True : Is.Null);
    }

    [TestCase(3, new[] { Child })]
    [TestCase(2, new uint[0], Description = "they can have met there by chance")]
    public void WhoSharesOtherSpotsWithAllOfThemIsOfTheGroup(int spots, uint[] partners)
    {
        for (uint i = 0; i < 3; ++i)
            AddSpawn(100 + i, Man, i * 50);
        for (uint i = 0; i < spots; ++i)
            AddSpawn(200 + i, Woman, 1000 + i * 50);
        var places = Enumerable.Range(0, 3).SelectMany(i => new[] { Seen(Woman, i * 50), Seen(Child, i * 50, 20, 30) }).Concat(Enumerable.Range(0, spots).Select(i => Seen(Child, 1000 + i * 50)));
        var found = Find([.. places]);

        Assert.That(found.PartnersOf(false, [Man, Woman], (_, _) => false), Is.EqualTo(partners));
        Assert.That(found.PartnersOf(true, [Man, Woman], (_, _) => false), Is.Empty);
    }

    [TestCase(true, new[] { Woman })]
    [TestCase(false, new uint[0])]
    public void OneSpotIsEnoughForTheSameThing(bool isSameThing, uint[] partners)
    {
        var found = Find(Seen(Man, 0), Seen(Woman, 0, 20, 30));
        Assert.That(found.PartnersOf(false, [Man], (_, _) => isSameThing), Is.EqualTo(partners));
    }

    [Test]
    public void AnotherSpawnOfTheGroupOnTheSpotIsAPartOfIt()
    {
        for (uint i = 0; i < 4; ++i)
        {
            AddSpawn(100 + i, Man, i * 50);
            AddSpawn(200 + i, Woman, 1000 + i * 50);
        }
        AddSpawn(300, Child, 0);
        SeenPlace[] places = [.. Enumerable.Range(1, 3).SelectMany(i => new[] { Seen(Woman, i * 50), Seen(Child, i * 50, 20, 30) }), .. Enumerable.Range(0, 4).Select(i => Seen(Child, 1000 + i * 50)), Seen(Woman, 0)];
        var spot = Find(places).Of(places[^1])!;
        Assert.That(spot.Spawn.Guid, Is.EqualTo(100));
        Assert.That(spot.AlsoThere.Select(s => s.Guid), Is.EqualTo(new[] { 300u }));
        Assert.That(spot.Entries, Is.EqualTo(new[] { Man, Child, Woman }));
    }

    [Test]
    public void AllWhichAppearThereAreOneSpot()
    {
        AddSpawn(100, Man, 0);
        SeenPlace woman = Seen(Woman, 0), child = Seen(Child, 0.1f);
        var found = Find(woman, child);
        Assert.That(found.Of(woman), Is.SameAs(found.Of(child)));
        Assert.That(found.Of(woman)!.Entries, Is.EqualTo(new[] { Man, Woman, Child }));
    }

    [Test]
    public void ASpawnWithSeveralCreaturesGetsOneMore()
    {
        var spawn = AddSpawn(100, 0, 0);
        choices.AddRange([new SpawnChoice<ICreature>(spawn, Man), new SpawnChoice<ICreature>(spawn, Woman)]);
        SeenPlace child = Seen(Child, 0), woman = Seen(Woman, 0);
        var found = Find(child, woman);
        Assert.That(found.Of(child)!.Entries, Is.EqualTo(new[] { Man, Woman, Child }));
        Assert.That(found.Of(woman), Is.Null, "the database knows it");
    }

    [Test]
    public void AnEggInItsNestIsNotInTurn()
    {
        AddSpawn(100, Man, 0);
        AddSpawn(101, Man, 50);
        var (emptyNest, otherNest) = (Seen(Woman, 0), Seen(Woman, 50));
        var found = Find(Seen(Man, 50).Units.Select(u => { u.DatabaseCreature = spawns[1]; return u; }), emptyNest, otherNest);
        Assert.That(found.Of(emptyNest), Is.Null, "somebody took the egg out of this one");
        Assert.That(found.Of(otherNest), Is.Null);
    }

    [TestCase(true, Description = "another one of the phase of the spawn was around: the player saw that phase")]
    [TestCase(false, Description = "each phase has its own")]
    public void ASpawnOfAnotherPhaseIsTheSameSpotWhenThatPhaseWasSeen(bool sawPhase)
    {
        AddSpawn(100, Man, 0).PhaseMask.Returns(2u);
        AddSpawn(101, Child, 50).PhaseMask.Returns(2u);
        var woman = Seen(Woman, 0);
        List<SniffedObject> all = [.. woman.Units];
        if (sawPhase)
            all.AddRange(Seen(Child, 50).Units.Select(u => { u.DatabaseCreature = spawns[1]; return u; }));
        var spots = new SharedSpots();
        spots.Add(all, [.. spawns.Select(OwnedSpot.Of)], choices.ToLookup(c => c.Spawn.Guid, c => c.Entry), _ => default(SiblingSpawns) with { PhaseMask = 1 }, [woman]);
        Assert.That(spots.Of(woman), sawPhase ? Is.Not.Null : Is.Null);
    }

    [TestCase(20, true)]
    [TestCase(5, false, Description = "both were there at once")]
    public void TwoWithoutSpawnsCanTakeTurns(int first, bool inTurn)
    {
        var (man, woman) = (Seen(Man, 0), Seen(Woman, 0.1f, first, 30));
        Assert.That(Find(man, woman).InTurnWith(woman), Is.EqualTo(inTurn ? man : null));
    }

    [Test]
    public void ANewPoolChoosesWhatIsThere()
    {
        var plan = SpawnPoolPlan.ForSpotOf([new PlacedSpawn(100, 0, Vector3.Zero)], "Man / Woman");
        Assert.That(plan, Has.Property(nameof(plan.IsOfSpot)).True);
        Assert.That((plan.Step, plan.Pool.Limit, plan.Pool.Spawns.Single().Guid), Is.EqualTo((SpawnPoolStep.ShareSpot, 1u, 100u)));
    }
}
