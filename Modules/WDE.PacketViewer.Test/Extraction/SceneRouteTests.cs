using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneRouteTests
{
    private const uint Entry = 7;

    private static SniffEvent Move(bool isSmooth, uint durationMs, params float[][] points) =>
        new() { Type = SniffEventType.Move, From = [0, 0, 0], Points = points.ToList(), Position = points[^1], Smooth = isSmooth ? true : null, DurationMs = durationMs };

    private static SceneStep Flight() => new()
    {
        Kind = SceneStepKind.Move, Entry = Entry, Actor = "a", Time = 0, Position = [100, 0, 0], Runs = true, Route = SceneRoute.Of(Move(true, 10000, [50, 30, 0], [100, 0, 0]))
    };

    [Test]
    public void TheSpeedCountsFromTheStart()
    {
        Assert.That(SceneRoute.SpeedOf(Move(false, 1000, [7, 0, 0])), Is.EqualTo(7));
        Assert.That(SceneRoute.SpeedOf(Move(false, 2000, [7, 0, 0], [7, 7, 0])), Is.EqualTo(7));
    }

    [Test]
    public void AWayAroundAnObstacleIsNoRoute()
    {
        Assert.That(SceneRoute.Of(Move(false, 1000, [10, 5, 0], [20, 0, 0])), Is.Null);
        Assert.That(SceneRoute.Of(Move(true, 1000, [10, 5, 0], [20, 0, 0])), Is.Not.Null);
        Assert.That(SceneRoute.Of(Move(true, 1000, [20, 0, 0])), Is.Null);
    }

    [Test]
    public void PointsOnALineAreLeftOut()
    {
        var route = SceneRoute.Of(Move(false, 1000, [10, 0, 0], [20, 0, 0], [20, 15, 0], [20, 30, 0], [0, 30, 0]))!;
        Assert.That(route.Points, Is.EqualTo(new ScenePosition[] { new(20, 0, 0), new(20, 30, 0), new(0, 30, 0) }));
    }

    private static IEnumerable<ISmartScriptDialect> Dialects() => [new WrathSmartScriptDialect(), new MasterSmartScriptDialect(), new CataSmartScriptDialect(), new AzerothSmartScriptDialect()];

    /// <summary>The draft of a flight, checked with the same flight.</summary>
    [TestCaseSource(nameof(Dialects))]
    public async Task ADraftedPathIsConfirmed(ISmartScriptDialect dialect)
    {
        var database = DispatchProxy.Create<IDatabaseProvider, SmartScriptDraftWriterTests.EmptyDatabase>();
        var notes = new List<string>();
        var drafts = await new SmartScriptDraftWriter(database, new NoMcpToolCaller(), dialect).Scene(Entry, [Flight()], null, null, notes);
        Assert.That(notes, Has.Some.Contains("a path of 2 points"));
        Assert.That(drafts[0].Tool, Is.EqualTo(ScriptTools.TableChange), "the path is there before the script starts it");

        await Confirm(new SmartScriptSceneReader(database, new NoMcpToolCaller(), dialect), drafts, Flight());
    }

    [TestCaseSource(nameof(Dialects))]
    public void ADraftedFlightKeepsItsSpeed(ISmartScriptDialect dialect)
    {
        const uint path = 700;
        var route = SceneRoute.Of(Move(true, 10000, [60, 60, 0], [120, 0, 0], [200, 0, 0]))!;
        var drafts = ScriptDrafts.Of(dialect.DraftPath(path, route, true));
        var points = dialect.PathOf(drafts, path) is { Count: > 0 } ofScripts ? ofScripts : dialect.MovementPathOf(drafts, path);
        Assert.That(points, Is.Not.Empty);
        // (the table of the older core has no speeds)
        Assert.That(points.Select(p => p.Velocity), dialect.GetType() == typeof(WrathSmartScriptDialect) ? Has.All.Null : Has.All.EqualTo(route.Speed).Within(0.01));
    }

    [TestCase(14.3f, 14.3f)]
    [TestCase(null, null, Description = "the one of the creature")]
    public async Task APathOfTheDatabaseHasItsSpeed(float? ofPath, float? expected)
    {
        const uint path = 700;
        var database = Substitute.For<IDatabaseProvider>();
        IReadOnlyList<IWaypointData> points = [Substitute.For<IWaypointData>(), Substitute.For<IWaypointData>()];
        database.GetWaypointData(path).Returns(points);
        database.GetWaypointPathHeader(path).Returns(new WaypointPathHeader { PathId = path, Velocity = ofPath });
        var read = await new MasterSmartScriptDialect().PathOf(database, path);
        Assert.That(read.Select(p => p.Velocity > 0 ? p.Velocity : null), Is.EqualTo(new[] { expected, expected }));
    }

    /// <summary>The player of the quest is still the one at the end of the way.</summary>
    [TestCaseSource(nameof(Dialects))]
    public async Task TheEndOfAnEscortIsConfirmed(ISmartScriptDialect dialect)
    {
        var database = DispatchProxy.Create<IDatabaseProvider, SmartScriptDraftWriterTests.EmptyDatabase>();
        var drafts = await new SmartScriptDraftWriter(database, new NoMcpToolCaller(), dialect).Scene(Entry, Escort(), null, QuestIsAccepted, []);
        await Confirm(new SmartScriptSceneReader(database, new NoMcpToolCaller(), dialect), drafts, Escort());
    }

    [Test]
    public async Task TheEndOfAnEscortOfADbScriptIsConfirmed()
    {
        var database = DispatchProxy.Create<IDatabaseProvider, SmartScriptDraftWriterTests.EmptyDatabase>();
        var executor = DispatchProxy.Create<IMySqlExecutor, MangosScriptDraftWriterTests.NoRows>();
        var tools = new NoMcpToolCaller();
        var drafts = await new MangosScriptDraftWriter(database, executor, tools).Scene(Entry, Escort(), null, QuestIsAccepted, []);
        await Confirm(new DbScriptSceneReader(database, executor, tools, []), drafts, Escort());
    }

    private static readonly SceneTrigger QuestIsAccepted = new() { Kind = SceneTriggerKind.QuestAccept, Id = 12, Entry = Entry, TimeMs = 0, Description = "" };

    private static SceneStep[] Escort() =>
    [
        new()
        {
            Kind = SceneStepKind.Move, Entry = Entry, Actor = "a", Time = 0, MovesMs = 15000, Position = [30, 0, 0], Runs = false,
            Route = SceneRoute.Of(Move(false, 15000, [15, 12, 0], [30, 0, 0]))
        },
        new() { Kind = SceneStepKind.CompleteQuest, Entry = Entry, Actor = "a", Time = 17000, Id = 12, TargetsPlayer = true }
    ];

    /// <summary>It walks a long straight way, says something at its end and runs on.</summary>
    private static SceneStep[] StraightWays() =>
    [
        StraightWay(0, 40, runs: false),
        new() { Kind = SceneStepKind.CompleteQuest, Entry = Entry, Actor = "a", Time = 18000, Id = 12, TargetsPlayer = true },
        StraightWay(20000, 140, runs: true)
    ];

    private static SceneStep StraightWay(long time, float to, bool runs) => new()
    {
        Kind = SceneStepKind.Move, Entry = Entry, Actor = "a", Time = time, MovesMs = 16000, Position = [to, 0, 0], Runs = runs,
        StraightWay = new SceneRoute(new ScenePosition(time == 0 ? 0 : 40, 0, 0), [new ScenePosition(to, 0, 0)], time == 0 ? 40 : 100, time == 0 ? 2.5f : 7, false)
    };

    [Test]
    public async Task ALongStraightWayIsAPathWithItsOwnSpeed()
    {
        var database = DispatchProxy.Create<IDatabaseProvider, SmartScriptDraftWriterTests.EmptyDatabase>();
        var drafts = await new SmartScriptDraftWriter(database, new NoMcpToolCaller(), new MasterSmartScriptDialect()).Scene(Entry, StraightWays(), null, QuestIsAccepted, []);
        var script = drafts.Select(d => d.Arguments).OfType<SmartScriptDraft>().Single().Script;
        Assert.That(script.Events.Count(e => e.Id == SmartEventType.WaypointEnded), Is.EqualTo(1));
        await Confirm(new SmartScriptSceneReader(database, new NoMcpToolCaller(), new MasterSmartScriptDialect()), drafts, StraightWays());
    }

    [Test]
    public async Task ADraftedPathOfADbScriptIsConfirmed()
    {
        var database = DispatchProxy.Create<IDatabaseProvider, SmartScriptDraftWriterTests.EmptyDatabase>();
        var executor = DispatchProxy.Create<IMySqlExecutor, MangosScriptDraftWriterTests.NoRows>();
        var tools = new NoMcpToolCaller();
        var drafts = await new MangosScriptDraftWriter(database, executor, tools).Scene(Entry, [Flight()], null, null, []);
        await Confirm(new DbScriptSceneReader(database, executor, tools, []), drafts, Flight());
    }

    private static async Task Confirm(ISniffSceneReader reader, IReadOnlyList<SniffScriptDraft> drafts, params SceneStep[] seen)
    {
        var objects = new Dictionary<string, SniffObjectInfo> { ["a"] = new() { Guid = "a", Entry = Entry } };
        var places = new ActorPlaces([new SniffEvent { Type = SniffEventType.InRange, Guid = "a", TimeMs = 0, Position = [0, 0, 0] }], ["a"], objects, 0);
        var scene = (await reader.Read(new SceneScripts(null, null, ScriptDrafts.Of(drafts)), new SceneContent(Entry, [Entry], []) { Places = places })).First(s => s.Steps.Count > 0);
        var result = SceneVerifier.Verify(scene, [], seen, [Entry], Substitute.For<IDbcSpellService>());
        Assert.That((result.Score, result.Missing.Count), Is.EqualTo((100, 0)), string.Join("; ", result.Steps.Select(s => s.Why)));
        Assert.That(result.Notes.Where(n => n.Contains("random time")), Is.Empty, "the time of a way is an estimate");
    }

    [Test]
    public void ThePlacesOfTheWayHaveAnOrder()
    {
        ScenePosition a = new(0, 0, 0), b = new(0, 40, 0), c = new(40, 40, 0), d = new(40, 0, 0);
        var route = new SceneRoute(a, [a, b, c, d], 40, 7, true);
        Assert.That(route.DistanceFrom([a, b, c, d]), Is.LessThan(0.1f));
        Assert.That(route.DistanceFrom([new(-40, 0, 0), a, b, c, d, new(80, 0, 0)]), Is.LessThan(0.1f), "it is a part of the other");
        Assert.That(route.DistanceFrom([a, c, b, d]), Is.GreaterThan(15));
    }

    [Test]
    public void ThePartsOfTheRangeEventAreReadBack([ValueSource(nameof(Dialects))] ISmartScriptDialect dialect)
    {
        var spell = new CombatSpell { Spell = 1, Cast = CombatCast.Range, RangeMin = 5, RangeMax = 30, RepeatMin = 2000, RepeatMax = 3000 };
        Assert.That(dialect.ReadRange(dialect.Range(spell)), Is.EqualTo(new RangeEvent(5, 30, 2000, 3000)));
        Assert.That(dialect.Range(spell)[2], Is.EqualTo(2000), "the repeat time is at the same place on all cores");
    }

    [Test]
    public void AStraightMoveInsteadOfThePathDiffers()
    {
        var script = new ScriptedScene { Name = "script", Origin = ScriptOrigin.Draft };
        script.Steps.Add(new ScriptedStep { Place = new ScriptRow(script.Name, 0), Kind = SceneStepKind.Move, Entry = Entry, Time = default, Position = new ScenePosition(100, 0, 0) });
        var step = SceneVerifier.Verify(script, [], [Flight()], [Entry], Substitute.For<IDbcSpellService>()).Steps.Single();
        Assert.That(step.Result, Is.EqualTo(VerificationResult.Differs));
        Assert.That(step.Why, Does.Contain("not go straight"));
    }

    [TestCase(4, 0, 0, 4, Description = "to where it looks")]
    [TestCase(4.5f, 0, 0, null, Description = "a script has whole yards")]
    [TestCase(0, 4, 0, null, Description = "to the side")]
    [TestCase(4, 0, 9, null, Description = "it was somewhere else before")]
    public void AWalkOfSomeYardsAheadIsRightForEachSpawn(float x, float y, float movedBefore, int? yards)
    {
        var mover = new SniffObjectInfo { Guid = "a", FirstPosition = [movedBefore, 0, 0], FirstOrientation = 0.05f };
        Assert.That(SceneRoute.RelativeMoveOf(new SniffEvent { Type = SniffEventType.Move, From = [0, 0, 0], Position = [x, y, 0.5f] }, mover), Is.EqualTo(yards is { } ahead ? new RelativeMove(ahead, RelativeDirection.Ahead) : (RelativeMove?)null));
    }

    [TestCase(10, true)]
    [TestCase(10.5f, false, Description = "only close to the player")]
    public void AMoveToThePointOfThePlayerIsAMoveToThePlayer(float x, bool isToPlayer)
    {
        var player = new PlayerTrack();
        player.Add(0, new ScenePosition(10.02f, 20, 3));
        player.Add(5000, new ScenePosition(90, 90, 3));
        SniffEvent Move(long time) => new() { Type = SniffEventType.Move, TimeMs = time, From = [0, 0, 0], Position = [x, 20, 0] };
        Assert.That(SceneRoute.EndsAtPlayer(Move(4000), player), Is.EqualTo(isToPlayer));
        Assert.That(SceneRoute.EndsAtPlayer(Move(6000), player), Is.False, "the player is somewhere else by then");
        Assert.That(SceneRoute.EndsAtPlayer(Move(4000), null), Is.False);
    }

    [TestCase(50.02f, 50)]
    [TestCase(50.4f, null, Description = "a script has whole yards")]
    [TestCase(-50, null, Description = "down")]
    public void WhoFloatsStraightUpDoesItFromWhereverItIs(float up, int? yards)
    {
        var move = new SniffEvent { Type = SniffEventType.Move, From = [100, 100, 10], Position = [100, 100, 10 + up] };
        Assert.That(SceneRoute.RelativeMoveOf(move, null), Is.EqualTo(yards is { } rise ? new RelativeMove(rise, RelativeDirection.Up) : (RelativeMove?)null));
    }
}
