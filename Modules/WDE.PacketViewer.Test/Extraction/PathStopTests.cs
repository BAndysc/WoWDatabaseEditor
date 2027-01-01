using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Processing.Processors.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class PathStopTests
{
    private const uint Entry = 7, Point = 25, Talk = 1;
    private const string Guid = "a";
    private const int VisitMs = 10000, BetweenMs = 60000;

    private SniffEventCollector sniff = null!;
    private SniffedObject unit = null!;

    [SetUp]
    public void Create()
    {
        sniff = new SniffEventCollector(Substitute.For<IWaypointProcessor>(), Substitute.For<IChatEmoteSoundProcessor>(), Substitute.For<IRandomMovementDetector>(),
            Substitute.For<IDespawnDetector>(), Substitute.For<ISpellCastProcessor>(), Substitute.For<IAuraSlotTracker>(), Substitute.For<IUpdateObjectFollower>(),
            Substitute.For<IPlayerGuidFollower>(), Substitute.For<IUnitPositionFollower>(), Substitute.For<IMapAreaStore>());
        unit = new SniffedObject { Guid = new UniversalGuid(), GuidString = Guid, Map = 0 };
        unit.Tracks.Add(new MovementTrack());
    }

    private void Add(SniffEventType type, long time, uint emote = 0, string? text = null) => sniff.Events.Add(new SniffEvent
    {
        Type = type, TimeMs = time, Packet = sniff.Events.Count, Guid = Guid, Entry = Entry, ObjectType = UniversalHighGuid.Creature, Emote = (int)emote, Text = text
    });

    /// <summary>It comes to the same place again, and does something so long after it.</summary>
    private void Visit(params (long After, uint Emote)[] emotes) => VisitAt(0, emotes);

    private void VisitAt(float place, params (long After, uint Emote)[] emotes)
    {
        long comes = unit.Tracks[0].Stops.Count * BetweenMs;
        foreach (var (after, emote) in emotes)
            Add(SniffEventType.Emote, comes + after, emote);
        Leave(comes, place);
    }

    private void Leave(long came, float place = 0) => unit.Tracks[0].Stops.Add(new TrackStop(new System.Numerics.Vector3(place, 0, 0), default(DateTime).AddMilliseconds(came), default(DateTime).AddMilliseconds(came + VisitMs), int.MaxValue));

    private string Read() => string.Join("; ", new PathStopReader([sniff], Substitute.For<IDbcSpellService>()).Read([unit])
        .Select(stop => $"{stop.Visits}: {string.Join(" ", stop.Steps.Select(s => $"{s.Kind}{s.Id}@{s.Time}{(s.Text == null ? "" : string.Join("/", s.Texts))}"))}"));

    [Test]
    public void WhatItDoesEachTimeIsOfTheStop()
    {
        Visit((800, Point), (4800, Talk));
        Visit((700, Point), (4700, Talk));
        Visit((900, Point), (4900, Talk), (6000, 99));
        Assert.That(Read(), Is.EqualTo("3: Emote25@800 Emote1@4800"));
    }

    [TestCase(0u, VisitMs, Description = "the point has no time for it: as long as in the sniff")]
    [TestCase(20000u, 20000)]
    public void ItGetsUpWhenItGoesOn(uint waitMs, int end)
    {
        const uint kneels = 8;
        var steps = new List<SceneStep> { new() { Kind = SceneStepKind.StandState, Entry = Entry, Time = 3100, Id = kneels }, new() { Kind = SceneStepKind.Emote, Entry = Entry, Time = 4478, Id = Talk } };
        var stop = new PathStop(default, 2, steps, []) { StayMs = VisitMs }.ForScript(waitMs);
        Assert.That(stop.Steps.Select(s => (s.Kind, s.Id, s.Time)), Is.EqualTo(new[] { (SceneStepKind.StandState, kneels, 3000L), (SceneStepKind.Emote, Talk, 4500L), (SceneStepKind.StandState, 0u, end) }));
    }

    [Test]
    public void AnAuraOfOneStopEndsAtAnother()
    {
        const uint carriesLogs = 99;
        for (int i = 0; i < 2; ++i)
        {
            long comes = unit.Tracks[0].Stops.Count * BetweenMs;
            AddSpell(SniffEventType.SpellCast, comes + 3000);
            AddSpell(SniffEventType.AuraApplied, comes + 3000);
            Leave(comes);
            comes += BetweenMs;
            AddSpell(SniffEventType.AuraRemoved, comes + 5000);
            Leave(comes, 50);
        }
        Assert.That(Read(), Is.EqualTo("2: Cast99@3000; 2: RemoveAura99@5000"));

        void AddSpell(SniffEventType type, long time) => sniff.Events.Add(new SniffEvent
            { Type = type, TimeMs = time, Packet = sniff.Events.Count, Guid = Guid, Entry = Entry, ObjectType = UniversalHighGuid.Creature, Spell = carriesLogs });
    }

    [TestCase(378u, new[] { 333u, 378u }, Description = "it marches")]
    [TestCase(0u, new[] { 333u, 0u })]
    [TestCase(333u, new[] { 333u }, Description = "it always looks like that")]
    public void ItGoesOnLikeItCame(uint before, uint[] states)
    {
        SceneStep aims = new() { Kind = SceneStepKind.EmoteState, Entry = Entry, Time = 500, Id = 333, Previous = before };
        var stop = new PathStop(default, 2, [aims], []) { StayMs = VisitMs }.ForScript(VisitMs);
        Assert.That(stop.Steps.Select(s => s.Id), Is.EqualTo(states));
    }

    [TestCase(4800, "1: Emote1@4800; 1: Emote1@5000; 1: Emote1@4900")]
    [TestCase(9500, "", Description = "a timer")]
    public void WhatItDoesAtEachStopNeedsNoSecondVisit(int atFirst, string expected)
    {
        VisitAt(0, (atFirst, Talk));
        VisitAt(50, (5000, Talk));
        VisitAt(100, (4900 - (atFirst - 4800), Talk));
        Assert.That(Read(), Is.EqualTo(expected));
    }

    [TestCase(4600, 1)]
    [TestCase(9500, 0, Description = "at another time")]
    public void WhatAllOfTheEntryDoAtTheirStopsNeedsOneVisit(int after, int stops)
    {
        Visit((after, Talk));
        var reader = new PathStopReader([sniff], Substitute.For<IDbcSpellService>(), _ => [new StopHabit(new StepKind(SceneStepKind.Emote, Talk), 5000, false, 20)]);
        Assert.That(reader.Read([unit]), Has.Count.EqualTo(stops));
    }

    [TestCase(false, "1: Emote1@5000; 1: Emote1@5000; 1: Emote1@5000")]
    [TestCase(true, "", Description = "it does it on its way as well")]
    public void AStopWhoseEndNobodySawIsNoOtherPlace(bool walks, string expected)
    {
        for (int i = 0; i < 3; ++i)
            VisitAt(i * 50, (5000, Talk));
        for (int i = 3; i < 6; ++i)
        {
            Add(SniffEventType.InRange, i * BetweenMs);
            if (walks)
                sniff.Events.Add(new SniffEvent { Type = SniffEventType.Move, TimeMs = i * BetweenMs, DurationMs = BetweenMs / 2, Packet = sniff.Events.Count, Guid = Guid, Entry = Entry, ObjectType = UniversalHighGuid.Creature });
            Add(SniffEventType.Emote, i * BetweenMs + 7000, Talk);
            Add(SniffEventType.OutOfRange, i * BetweenMs + 8000);
        }
        Assert.That(Read(), Is.EqualTo(expected));
    }

    [Test]
    public void ATimerDoesNotCareAboutTheStop()
    {
        Visit((800, Point));
        Visit((5000, Point));
        Visit((9000, Point));
        Assert.That(Read(), Is.Empty);
    }

    [TestCase(new[] { 0f, 10, 20 }, new[] { 0, 1 }, 2)]
    [TestCase(new[] { 0f, 10, 20 }, new[] { 0 }, null, Description = "a single step is no scene")]
    [TestCase(new[] { 0f, 10, 20, 30 }, new[] { 0, 1 }, null, Description = "it only passes most of them")]
    [TestCase(new[] { 0f, 10, 0 }, new[] { 0, 1 }, null, Description = "it came back: a path")]
    public void WhoIsBusyOnItsOnlyWayPlaysAScene(float[] places, int[] busy, int? expected)
    {
        for (int i = 0; i < places.Length; ++i)
            VisitAt(places[i], busy.Contains(i) ? [(800, Point)] : []);
        Assert.That(new PathStopReader([sniff], Substitute.For<IDbcSpellService>()).BusyStopsOfScene([unit]), Is.EqualTo(expected));
    }

    [Test]
    public void OneVisitProvesNothing()
    {
        Visit((800, Point));
        Assert.That(Read(), Is.Empty);
    }

    [Test]
    public void LinesAreRandomOnesOfOneStep()
    {
        Add(SniffEventType.Chat, 1000, text: "Drink this.");
        Leave(0);
        Add(SniffEventType.Chat, BetweenMs + 1000, text: "You'll live.");
        Leave(BetweenMs);
        Assert.That(Read(), Is.EqualTo("2: Talk0@1000You'll live./Drink this."));
    }

    [Test]
    public void WhatItDoesForAPlayerIsNotOfTheStop()
    {
        Visit((800, Point));
        Visit((800, Point));
        Add(SniffEventType.GossipHello, 2 * BetweenMs + 100);
        Visit((3000, 5));
        Assert.That(Read(), Is.EqualTo("2: Emote25@800"));
    }

    [Test]
    public void AnAnswerToTheVehicleOfAPlayerIsNotOfTheStop()
    {
        for (int visit = 0; visit < 3; ++visit)
        {
            sniff.Events.Add(new SniffEvent { Type = SniffEventType.SpellCast, TimeMs = visit * BetweenMs + 100, Packet = sniff.Events.Count, Guid = "vehicle", ObjectType = UniversalHighGuid.Vehicle, Spell = 44562, ByPlayer = true, Targets = [Guid] });
            Visit((800, Point));
        }
        Assert.That(Read(), Is.Empty);
    }

    [Test]
    public void ARegularTimerIsNoPartOfTheStop()
    {
        for (int visit = 0; visit < 3; ++visit)
            Visit((300 * visit, Talk), (300 * visit + 1200, Talk), (300 * visit + 2400, Talk), (300 * visit + 3600, Talk));
        Assert.That(Read(), Is.Empty);
    }

    [TestCase(1, true)]
    [TestCase(4, false, Description = "a timer, which only met the stops")]
    public void WhatItDoesOnItsWayAsWellIsNotOfTheStop(int others, bool isOfStop)
    {
        for (int visit = 0; visit < 3; ++visit)
            Visit((800, Point));
        for (int other = 0; other < others; ++other)
            Add(SniffEventType.Emote, 3 * BetweenMs + VisitMs * other, Point);
        Assert.That(Read(), Is.EqualTo(isOfStop ? "3: Emote25@800" : ""));
    }

    [TestCase(1.05f, true)]
    [TestCase(3f, false, Description = "it looks at something else each time")]
    public void ATurnAtOnceIsTheFacingOfThePoint(float second, bool isFacing)
    {
        foreach (var facing in new[] { 1f, second })
        {
            long comes = unit.Tracks[0].Stops.Count * BetweenMs;
            sniff.Events.Add(new SniffEvent { Type = SniffEventType.Turn, TimeMs = comes + 600, Packet = sniff.Events.Count, Guid = Guid, Entry = Entry, ObjectType = UniversalHighGuid.Creature, Orientation = facing });
            Leave(comes);
        }
        var stops = new PathStopReader([sniff], Substitute.For<IDbcSpellService>()).Read([unit]);
        Assert.That(stops.Select(s => (s.Steps.Count, s.Facing)), Is.EqualTo(isFacing ? new (int, float?)[] { (0, 1f) } : []));
    }

    // ---- drafts ------------------------------------------------------------------------------------

    private static PathStop Stop(params (long After, uint Emote)[] emotes) =>
        new(default, 2, [.. emotes.Select(e => new SceneStep { Kind = SceneStepKind.Emote, Entry = Entry, Time = e.After, Id = e.Emote, TargetsSelf = true })], []);

    private static PathWithStops Path(WaypointTables table, uint id, params (uint Point, PathStop Stop)[] stops) =>
        new(new SpawnPath(table, id, []), [.. stops.Select(s => new StopOnPath([new PointsOfVisit([s.Point])], s.Stop))], 100);

    private static string Json(IReadOnlyList<SniffScriptDraft> drafts) => string.Join("\n", drafts.Select(d => System.Text.Json.JsonSerializer.Serialize(d.Arguments)));

    /// <summary>One visit has one script, also when the path has several points there.</summary>
    [TestCase("1 2 3 5 6 9", "5/6 9/1/2/3", Description = "from the last point it goes on with the first one")]
    [TestCase("2 3 5", "2/3 5")]
    [TestCase("1 2 3 4 5 6 7 8 9", "1/2/3/4/5/6/7/8/9")]
    public void PointsAtTheSamePlaceAreOneVisit(string there, string visits)
    {
        var path = new SpawnPath(WaypointTables.WaypointData, 1000, [.. Enumerable.Range(1, 9).Select(i => new SpawnPathPoint((uint)i, default, false))]);
        var ids = there.Split(' ').Select(uint.Parse).ToList();
        var stop = StopOnPath.Of(path, [.. path.Points.Where(p => ids.Contains(p.Id))], Stop((0, Talk)));
        Assert.That(string.Join(" ", stop.Visits.Select(v => string.Join("/", v.Points))), Is.EqualTo(visits));
    }

    [Test]
    public async Task ThePointsStartDbScripts()
    {
        var writer = new MangosScriptDraftWriter(DispatchProxy.Create<IDatabaseProvider, SmartScriptDraftWriterTests.EmptyDatabase>(),
            DispatchProxy.Create<IMySqlExecutor, MangosScriptDraftWriterTests.NoRows>(), new NoMcpToolCaller());
        var drafts = await writer.AtStops(Entry, [Path(WaypointTables.MangosCreatureMovement, 100, (3, Stop((800, Point)))),
            Path(WaypointTables.MangosCreatureMovementTemplate, Entry, (5, Stop((900, Point))), (6, Stop((800, Talk))))], []);

        Assert.That(drafts.Select(d => d.Tool), Is.EqualTo(new[] { "dbscript_update", "table_change", "table_change", "dbscript_update", "table_change" }), "the same stop has the same script");
        var json = Json(drafts);
        Assert.That(json, Does.Contain("\"creature_movement\"").And.Contain("[100,3]").And.Contain("\"creature_movement_template\"").And.Contain("[7,0,5]").And.Contain("[7,0,6]"));
        Assert.That(json, Does.Contain("\"ScriptId\":701").And.Contain("\"ScriptId\":702"));
    }

    [TestCase(false, "\"Id\":40")]
    [TestCase(true, "\"Id\":108")]
    public async Task ThePointsAreEventsOfTheCreature(bool isAzeroth, string expected)
    {
        ISmartScriptDialect dialect = isAzeroth ? new AzerothSmartScriptDialect() : new WrathSmartScriptDialect();
        var writer = new SmartScriptDraftWriter(DispatchProxy.Create<IDatabaseProvider, NoScripts>(), new NoMcpToolCaller(), dialect);
        var json = Json(await writer.AtStops(Entry, [Path(WaypointTables.WaypointData, 1000, (3, Stop((800, Point))))], []));
        Assert.That(json, Does.Contain(expected).And.Contain("[3,1000]"));
    }

    [TestCase(SceneStepKind.EmoteState, true, Description = "the script plays it only once")]
    [TestCase(SceneStepKind.Emote, false)]
    public async Task APointWithAnEventIsTold(SceneStepKind seen, bool isQuestion)
    {
        const uint point = 3, path = 1000, works = 69;
        var line = Substitute.For<ISmartScriptLine>();
        line.EventType.Returns((int)SmartEventType.WaypointReached);
        line.EventParam1.Returns(point);
        line.EventParam2.Returns(path);
        line.ActionType.Returns((int)SmartActionType.Emote);
        line.ActionParam1.Returns(works);
        var database = Substitute.For<IDatabaseProvider>();
        database.GetCreatureTextsByEntryAsync(Entry).Returns([]);
        database.GetScriptForAsync(Entry, (int)Entry, SmartScriptType.Creature).Returns([line]);
        database.GetScriptForAsync(0, -100, SmartScriptType.Creature).Returns([]);
        var stop = new PathStop(default, 2, [new SceneStep { Kind = seen, Entry = Entry, Time = 0, Id = works }], []);
        var notes = new List<string>();
        Assert.That(await new SmartScriptDraftWriter(database, new NoMcpToolCaller(), new WrathSmartScriptDialect()).AtStops(Entry, [Path(WaypointTables.WaypointData, path, (point, stop))], notes), Is.Empty);
        Assert.That(notes.Select(DraftQuestion.Is), Is.EqualTo(new[] { isQuestion }));
    }

    [Test]
    public void EachCoreHasTheFacingInItsTable()
    {
        string Face(ISniffScriptDraftWriter writer, WaypointTables table) => Json([writer.ChangePoint(new SpawnPath(table, 1000, []), 3, new PathPointChange(1.234567f, null))]);
        var (database, caller) = (DispatchProxy.Create<IDatabaseProvider, NoScripts>(), new NoMcpToolCaller());
        var mangos = new MangosScriptDraftWriter(database, DispatchProxy.Create<IMySqlExecutor, MangosScriptDraftWriterTests.NoRows>(), caller);
        Assert.That(Face(mangos, WaypointTables.MangosCreatureMovementTemplate), Does.Contain("\"creature_movement_template\"").And.Contain("[1000,0,3]").And.Contain("\"Orientation\":1.2346"));
        Assert.That(Face(new SmartScriptDraftWriter(database, caller, new AzerothSmartScriptDialect()), WaypointTables.WaypointData), Does.Contain("\"waypoint_data\"").And.Contain("\"orientation\":1.2346"));
        Assert.That(Face(new SmartScriptDraftWriter(database, caller, new MasterSmartScriptDialect()), WaypointTables.WaypointData), Does.Contain("\"waypoint_path_node\"").And.Contain("\"Orientation\":1.2346"));
    }

    [Test]
    public void AStayIsChangedWithoutTheFacing()
    {
        var writer = new SmartScriptDraftWriter(DispatchProxy.Create<IDatabaseProvider, NoScripts>(), new NoMcpToolCaller(), new MasterSmartScriptDialect());
        var json = Json([writer.ChangePoint(new SpawnPath(WaypointTables.WaypointData, 1000, []), 3, new PathPointChange(null, 8500))]);
        Assert.That(json, Does.Contain("\"Delay\":8500").And.Not.Contain("Orientation"));
    }

    public class NoScripts : SmartScriptDraftWriterTests.EmptyDatabase
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method!.Name == nameof(IDatabaseProvider.GetScriptForAsync) ? Task.FromResult<IReadOnlyList<ISmartScriptLine>>([]) : base.Invoke(method, args);
    }
}
