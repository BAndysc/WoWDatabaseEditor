using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Generators.Waypoints;

namespace WDE.MapSpawns.Test;

/// <summary>Creatures which go round in one closed spline have a movement of their own on some cores.</summary>
public class CreaturePathAttachmentTests
{
    private const uint Spawn = 5, Path = 50;

    private static readonly ICreaturePathAttachmentProvider Wrath = new TrinityCreaturePathAttachmentProvider(), Cata = new TrinityCataCreaturePathAttachmentProvider(),
        Mangos = new MangosCreaturePathAttachmentProvider();

    [Test]
    public void OnlySomeCoresKnowAClosedSpline()
    {
        Assert.That(Wrath.ClosedSpline(true), Is.EqualTo(MovementType.Waypoint));
        Assert.That(Cata.ClosedSpline(true), Is.EqualTo(MovementType.SplinePath));
        Assert.That(Cata.ClosedSpline(false), Is.EqualTo(MovementType.SplinePath));
        Assert.That(Mangos.ClosedSpline(true), Is.EqualTo(MovementType.SplinePath));
        Assert.That(Mangos.ClosedSpline(false), Is.EqualTo(MovementType.Waypoint), "the core makes a flight of every spline");
    }

    [TestCase(MovementType.SplinePath, 0, Path)]
    [TestCase(MovementType.Waypoint, Path, 0)]
    public void ACreatureHasOnlyOneOfTheTwoPaths(MovementType movement, long waypoints, long spline)
    {
        Assert.That(Cata.AttachFields(Path, movement), Is.EqualTo(new[]
        {
            ("creature_addon.waypointPathId", waypoints), ("creature_addon.cyclicSplinePathId", spline), ("MovementType", (long)movement)
        }));
        var sql = Cata.Attach(Spawn, Path, movement).QueryString;
        Assert.That(sql, Does.Contain($"`waypointPathId` = {waypoints}, `cyclicSplinePathId` = {spline}"));
        Assert.That(sql, Does.Contain($"`MovementType` = {(int)movement}"));
    }

    [Test]
    public void ThePathOfTheMovementIsFound()
    {
        var addon = Substitute.For<IBaseCreatureAddon>();
        addon.PathId.Returns(1u);
        addon.SplinePathId.Returns(2u);
        Assert.That(Cata.ResolveAttachedPathId(Spawn, addon, MovementType.SplinePath), Is.EqualTo(2));
        Assert.That(Cata.ResolveAttachedPathId(Spawn, addon, MovementType.Waypoint), Is.EqualTo(1));
        Assert.That(Mangos.ResolveAttachedPathId(Spawn, null, MovementType.SplinePath), Is.EqualTo(Spawn));
        Assert.That(Mangos.ResolveAttachedPathId(Spawn, null, MovementType.Random), Is.Null);
    }

    [Test]
    public void AnUnknownMovementBecomesAUsualPath() =>
        Assert.That(Wrath.AttachFields(Path, MovementType.SplinePath), Is.EqualTo(new[] { ("creature_addon.path_id", (long)Path), ("MovementType", 2L) }));

    [Test]
    public void ACreatureOfMangosGoesOnInItsWay() =>
        Assert.That(Mangos.AttachFields(Spawn, MovementType.LinearPath), Is.EqualTo(new[] { ("MovementType", 4L) }));
}
