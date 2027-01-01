using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Formations;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class KnownElsewhereTests
{
    private const uint Entry = 5, OtherEntry = 6, SpawnGuid = 100, PathId = 1000, ScriptedPath = 2000;

    private readonly IDatabaseProvider database = Substitute.For<IDatabaseProvider>();
    private readonly List<SniffedObject> seen = [];
    private readonly Dictionary<uint, IReadOnlyList<ICreature>> spawns = new();

    /// <summary>The spawn walks through these places.</summary>
    private float[] path = [];

    private static SniffedObject Unit(uint entry, float x, int first, int last, bool fought = false) => new()
    {
        Guid = new UniversalGuid { Entry = entry }, GuidString = $"{entry}/{x}/{first}", Map = 0,
        Sightings = { new Sighting(0, new SniffObjectInfo { Entry = entry, FirstPacket = first, LastPacket = last, FirstPosition = [x, 0, 0], FirstOrientation = 1, FoughtAtFirst = fought }) }
    };

    private async Task<string?> Find(uint spawnEntry, float spawnX, SniffedObject unit, float height = 0)
    {
        var spawn = Substitute.For<ICreature>();
        spawn.Guid.Returns(SpawnGuid);
        spawn.Entry.Returns(spawnEntry);
        spawn.X.Returns(spawnX);
        spawn.O.Returns(1);
        spawn.PhaseMask.Returns(1u);
        foreach (var known in seen)
            known.DatabaseCreature = spawn;
        spawn.MovementType.Returns(path.Length > 0 ? MovementType.Waypoint : MovementType.Idle);
        var walks = Substitute.For<ICreaturePathAttachmentProvider>();
        walks.PathTable.Returns(WaypointTables.WaypointData);
        walks.ResolveAttachedPathId(SpawnGuid, Arg.Any<IBaseCreatureAddon?>(), MovementType.Waypoint).Returns(PathId);
        var points = path.Select((x, i) =>
        {
            var point = Substitute.For<IWaypointData>();
            point.PointId.Returns((uint)i);
            point.X.Returns(x);
            return point;
        }).ToList();
        database.GetWaypointData(PathId).Returns(points);
        if (path.Length > 0)
            spawns[spawnEntry] = [spawn];
        var place = new SeenPlace(new Vector3(unit.First.FirstPosition![0], 0, height), [unit]);
        var spots = new SharedSpots();
        spots.Add([.. seen, unit], [OwnedSpot.Of(spawn)], Array.Empty<SpawnChoice<ICreature>>().ToLookup(c => c.Spawn.Guid, c => c.Entry), item => SiblingSpawns.Of(spawns.GetValueOrDefault(item.Entry) ?? [], 0), [place]);
        var elsewhere = new KnownElsewhere([.. seen, unit], spawns, spots, new SpawnPaths(database, [walks]), new SpawnFormations(new Dictionary<uint, FormationPlace>()), new CreatureAddons(database, false),
            new ScriptedPaths(database, new WrathSmartScriptDialect()));
        return await elsewhere.Find(place);
    }

    [TestCase(OtherEntry, 10.1f, true, Description = "over the border of a cell")]
    [TestCase(OtherEntry, 11f, false, Description = "next to it")]
    [TestCase(Entry, 10.1f, false, Description = "a twin of the same entry is told in another place")]
    public async Task AnotherOneOfTheSpawn(uint entry, float x, bool isKnown) => Assert.That(await Find(entry, x, Unit(Entry, 9.95f, 0, 100)) != null, Is.EqualTo(isKnown));

    [TestCase(60, true)]
    [TestCase(58, false, Description = "between two points nobody waits")]
    public async Task WhoWaitsAtAPointOfAPathIsTheSpawnWhichWalksIt(float x, bool isKnown)
    {
        path = [0, 30, 60];
        Assert.That(await Find(Entry, 0, Unit(Entry, x, 0, 100)) != null, Is.EqualTo(isKnown));
    }

    [TestCase(1, true, Description = "it hovers")]
    [TestCase(10, false, Description = "another floor")]
    public async Task WhoWaitsAtAPointCanHoverAboveIt(float height, bool isKnown)
    {
        path = [0, 30, 60];
        Assert.That(await Find(Entry, 0, Unit(Entry, 60, 0, 100), height) != null, Is.EqualTo(isKnown));
    }

    /// <summary>The spawn has no path of its own, and stands somewhere else.</summary>
    [TestCase(60, true)]
    [TestCase(45, false)]
    public async Task ThePathOfAScriptIsKnownAsWell(float x, bool isKnown)
    {
        var line = Substitute.For<ISmartScriptLine>();
        line.ActionType.Returns((int)SmartActionType.WaypointStart);
        line.ActionParam2.Returns((int)ScriptedPath);
        database.GetScriptForAsync(Entry, (int)Entry, SmartScriptType.Creature).Returns([line]);
        var point = Substitute.For<IWaypointData>();
        point.X.Returns(60);
        database.GetWaypointData(ScriptedPath).Returns([point]);
        var spawn = Substitute.For<ICreature>();
        spawn.Guid.Returns(SpawnGuid);
        spawn.Entry.Returns(Entry);
        spawns[Entry] = [spawn];
        Assert.That(await Find(OtherEntry, 0, Unit(Entry, x, 0, 100)) != null, Is.EqualTo(isKnown));
    }

    [TestCase(50, false, Description = "both were there at once")]
    [TestCase(200, true, Description = "one came after the other")]
    public async Task OnlyOneOfThemAppears(int first, bool isKnown)
    {
        seen.Add(Unit(OtherEntry, 10, 0, 100));
        Assert.That(await Find(OtherEntry, 10, Unit(Entry, 10, first, 300)) != null, Is.EqualTo(isKnown));
    }

    [TestCase(1u, true)]
    [TestCase(2u, false, Description = "the entry is of the phase after a quest: both have a spawn there")]
    [TestCase(3u, true, Description = "of both phases")]
    public async Task OtherPhasesHaveTheirOwnSpawns(uint mask, bool isKnown)
    {
        var sibling = Substitute.For<ICreature>();
        sibling.PhaseMask.Returns(mask);
        spawns[Entry] = [sibling];
        Assert.That(await Find(OtherEntry, 10, Unit(Entry, 10, 0, 100)) != null, Is.EqualTo(isKnown));
    }

    [Test]
    public void WhereItFightsIsNotItsHome()
    {
        var (fighter, other) = (Unit(Entry, 10, 0, 100, fought: true), Unit(Entry, 10, 200, 300));
        Assert.That(new SeenPlace(default, [fighter]).IsOnlyOfFights, Is.True);
        Assert.That(new SeenPlace(default, [fighter, other]).IsOnlyOfFights, Is.False);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task WhereACorpseLiesIsNotItsHome(bool isDead)
    {
        var unit = Unit(Entry, 500, 0, 100);
        unit.First.WasDeadAtFirst = isDead;
        Assert.That(await Find(OtherEntry, 10, unit) != null, Is.EqualTo(isDead));
    }
}
