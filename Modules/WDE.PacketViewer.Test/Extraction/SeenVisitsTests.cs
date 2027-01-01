using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SeenVisitsTests
{
    private const uint Walker = 10, Pile = 20, Tree = 30;
    private const float Contact = 1;

    private readonly record struct Trip(float X, float Y, string? Faces = null, float Facing = 0)
    {
        public float[]? From { get; init; }
    }

    /// <summary>One creature makes the trips one after another.</summary>
    private static EntryVisits? Find(IReadOnlyList<Trip> trips, params (string Guid, float X, float Y)[] piles)
    {
        var walker = new SniffObjectInfo { Guid = "walker", Entry = Walker, ObjectType = UniversalHighGuid.Creature, Map = 1, FirstPosition = [0, 0, 0] };
        var objects = new Dictionary<string, SniffObjectInfo> { ["walker"] = walker };
        foreach (var (guid, x, y) in piles)
            objects[guid] = new SniffObjectInfo { Guid = guid, Entry = Pile, ObjectType = UniversalHighGuid.GameObject, Map = 1, FirstPosition = [x, y, 0] };
        var events = new List<SniffEvent>();
        for (int i = 0; i < trips.Count; ++i)
        {
            var trip = trips[i];
            events.Add(new SniffEvent { Packet = 10 * i, TimeMs = 10_000 * i, Type = SniffEventType.Move, Guid = "walker", Entry = Walker, From = trip.From, Position = [trip.X, trip.Y, 0], DurationMs = 5000 });
            if (trip.Faces != null)
                events.Add(new SniffEvent { Packet = 10 * i + 1, TimeMs = 10_000 * i + 5100, Type = SniffEventType.Turn, Guid = "walker", Entry = Walker, Target = trip.Faces, Orientation = trip.Facing });
        }
        var unseen = new Dictionary<string, UniversalGuid> { ["tree"] = new() { Type = UniversalHighGuid.GameObject, Entry = Tree } };
        return new SeenVisits(events.ToLookup(e => e.Guid!), objects, unseen).Of(Walker);
    }

    private static Trip Beside(float x, float y, float side, string? faces = null) =>
        new(x + Contact * MathF.Cos(side), y + Contact * MathF.Sin(side), faces, side + MathF.PI);

    [Test]
    public void StopsAtTheSameDistanceOfSeveralPilesAreVisits()
    {
        var visits = Find([Beside(50, 0, 0), new(5, 5), Beside(0, 50, 1), new(7, -5), Beside(50, 0, 3), Beside(0, 50, 5)], ("p1", 50, 0), ("p2", 0, 50))!;
        var target = visits.Targets.Single();
        Assert.That(target.Target, Is.EqualTo(new SpellTargetEntry(SpellTargetKind.GameObject, Pile)));
        Assert.That(target.Yards, Is.EqualTo(Contact).Within(0.01f));
        Assert.That(target.IsUnseen, Is.False);
        Assert.That(target.Visits.Select(v => v.Target), Is.EqualTo(new[] { "p1", "p2", "p1", "p2" }));
        Assert.That(visits.AreItsWay, Is.True);
        Assert.That(visits.Of(20), Is.SameAs(target));
        Assert.That(visits.Of(10), Is.Null);
    }

    /// <summary>All of them run to one point from everywhere: a search for the closest one would not find it.</summary>
    [TestCase(300, 50, true)]
    [TestCase(40, 50, false, Description = "near enough to look for it")]
    [TestCase(300, 90, false, Description = "several of them")]
    public void OneThingFarAwayIsAPlace(float from, float secondPile, bool isOnePlace)
    {
        var target = Find([.. new[] { 0f, 1, 2, 3 }.Select(side => Beside(side < 2 ? 50 : secondPile, 0, side) with { From = [50 + from, 0, 0] })], ("p1", 50, 0), ("p2", 90, 0))!.Targets.Single();
        Assert.That(target.IsOnePlace, Is.EqualTo(isOnePlace));
        Assert.That(target.Farthest, Is.EqualTo(from).Within(2));
    }

    [Test]
    public void WhoOnlyComesByStopsAnywhere() =>
        Assert.That(Find([new(50, 0.5f), new(51.2f, 0), new(52, 0), new(50, 2.8f), new(53.5f, 0)], ("p1", 50, 0)), Is.Null);

    [Test]
    public void OnePlaceBesideAThingIsACoincidence() =>
        Assert.That(Find([new(51, 0), new(0, 0), new(51, 0), new(0, 0), new(51, 0), new(0, 0), new(51, 0)], ("p1", 50, 0)), Is.Null);

    [Test]
    public void TheFacingTellsWhereTheUnseenThingIs()
    {
        var target = Find([Beside(80, 20, 0, "tree"), Beside(80, 20, 1.2f, "tree"), Beside(80, 20, 2.5f, "tree")])!.Targets.Single();
        Assert.That(target.IsUnseen, Is.True);
        Assert.That(target.Target.Entry, Is.EqualTo(Tree));
        Assert.That(target.Yards, Is.EqualTo(Contact).Within(0.01f));
        var (visitor, place) = target.UnseenPlaces.Single();
        Assert.That(visitor, Is.EqualTo("walker"));
        Assert.That(place.DistanceTo(new ScenePosition(80, 20, 0)), Is.LessThan(0.01f));
    }

    [Test]
    public void FromOneSideTheDistanceIsGuessed()
    {
        var target = Find([Beside(80, 20, 1, "tree"), Beside(80, 20, 1, "tree"), Beside(80, 20, 1, "tree")])!.Targets.Single();
        Assert.That(target.Yards, Is.Null);
        Assert.That(target.UnseenPlaces.Single().At.DistanceTo(new ScenePosition(80, 20, 0)), Is.LessThan(0.01f));
    }
}
