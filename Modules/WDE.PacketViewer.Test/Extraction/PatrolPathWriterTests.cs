using NSubstitute;
using NUnit.Framework;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Test.Extraction;

public class PatrolPathWriterTests
{
    private const uint Drake = 7;
    private const float Walk = 6, Run = 3;

    internal static PatrolPathWriter Writer(WaypointColumns columns, bool canRunFromSpawn = false)
    {
        var database = Substitute.For<ICachedDatabaseProvider>();
        var template = Substitute.For<ICreatureTemplate>();
        template.SpeedWalk.Returns(Walk);
        template.SpeedRun.Returns(Run);
        database.GetCachedCreatureTemplate(Drake).Returns(template);
        var attachment = Substitute.For<ICreaturePathAttachmentProvider>();
        attachment.BackAndForth.Returns(MovementType.LinearPath);
        attachment.ClosedSpline(true).Returns(MovementType.SplinePath);
        attachment.ClosedSpline(false).Returns(MovementType.Waypoint);
        attachment.RunFromSpawn(default).ReturnsForAnyArgs(canRunFromSpawn ? Substitute.For<IQuery>() : null);
        var schema = Substitute.For<IWaypointSchemaInfoProvider>();
        schema.Columns(Arg.Any<WaypointTables>()).Returns(columns);
        return new PatrolPathWriter(database, [attachment], [schema], Substitute.For<IQueryGenerator<IWaypointData>>(), Substitute.For<IQueryGenerator<IMangosCreatureMovement>>(),
            Substitute.For<IQueryGenerator<IMangosCreatureMovementTemplate>>(), Substitute.For<IQueryGenerator<IMangosWaypoint>>(), Substitute.For<IQueryGenerator<IMangosWaypointsPathName>>(),
            Substitute.For<IQueryGenerator<IWaypointPathHeader>>(), Substitute.For<IQueryGenerator<CreatureAddonUpdate>>());
    }

    private static PatrolPath Path(float speed, bool flies = true, PatrolShape shape = PatrolShape.Loop, bool isCyclic = true) =>
        new() { Shape = shape, Points = [], Length = 1, Reason = "", Confidence = ExtractionConfidence.High, IsCyclic = isCyclic, Flies = flies, Speed = speed };

    [Test]
    public void OnlyAFlightIsAClosedSpline()
    {
        var writer = Writer(WaypointColumns.None);
        Assert.That(writer.MovementOf(Path(5)), Is.EqualTo(MovementType.SplinePath));
        Assert.That(writer.MovementOf(Path(5, flies: false)), Is.EqualTo(MovementType.Waypoint));
        Assert.That(writer.MovementOf(Path(5, shape: PatrolShape.BackAndForth, isCyclic: false)), Is.EqualTo(MovementType.LinearPath));
    }

    [TestCase(21, false, "has to let it run")]
    [TestCase(21, true, null)]
    [TestCase(15, true, "needs a script which lets it walk", Description = "all others of the entry run")]
    public void WhoRunsNeedsAScript(float speed, bool? runsByScript, string? expected)
    {
        var note = Writer(WaypointColumns.None).SpeedNote(Path(speed, isCyclic: false), Drake, runsByScript);
        Assert.That(note, expected == null ? Is.Null : Does.Contain(expected));
    }

    [TestCase(15, false)]
    [TestCase(19, true)]
    public void ABigCreatureWalksFasterThanOthersRun(float speed, bool runs) => Assert.That(Writer(WaypointColumns.MoveType).Runs(Path(speed, isCyclic: false), Drake), Is.EqualTo(runs));

    [TestCase(21, false, "the spawn gets the setting")]
    [TestCase(21, true, null)]
    [TestCase(15, null, null, Description = "it walks")]
    public void ACoreWithASettingForItNeedsNoScript(float speed, bool? runsByScript, string? expected)
    {
        var note = Writer(WaypointColumns.None, canRunFromSpawn: true).SpeedNote(Path(speed, isCyclic: false), Drake, runsByScript);
        Assert.That(note, expected == null ? Is.Null : Does.Contain(expected));
    }

    [TestCase(34, WaypointColumns.None, "walk speed of its template: 15 yd/s")]
    [TestCase(16, WaypointColumns.None, null, Description = "nearly the walk speed")]
    [TestCase(34, WaypointColumns.MoveType, "run speed of its template: 21 yd/s")]
    [TestCase(34, WaypointColumns.Velocity, null)]
    [TestCase(34, WaypointColumns.PathHeader, null)]
    public void ASpeedWhichTheTablesCannotHoldIsTold(float speed, WaypointColumns columns, string? expected)
    {
        var note = Writer(columns).SpeedNote(Path(speed), Drake);
        Assert.That(note, expected == null ? Is.Null : Does.Contain(expected));
    }
}
