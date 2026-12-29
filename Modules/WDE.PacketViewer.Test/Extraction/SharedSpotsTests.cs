using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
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

    private readonly IDatabaseProvider database = Substitute.For<IDatabaseProvider>();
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

    private static SeenPlace Seen(uint entry, float x) => new(new Vector3(x, 0, 0), [new SniffedObject
    {
        Guid = new UniversalGuid { Entry = entry }, GuidString = $"{entry}/{x}", Map = 0,
        Sightings = { new Sighting(0, new SniffObjectInfo { Entry = entry, FirstPacket = 0, LastPacket = 10, FirstPosition = [x, 0, 0], FirstOrientation = 1 }) }
    }]);

    private Task<SharedSpots> Find(params SeenPlace[] places)
    {
        database.GetCreaturesByMapAsync(0).Returns(spawns);
        database.GetCreatureSpawnChoicesAsync().Returns(choices);
        return SharedSpots.Find([.. places.SelectMany(p => p.Units)], new Dictionary<uint, IReadOnlyList<ICreature>>(), database, places);
    }

    [TestCase(1, false, ExtractionConfidence.Low, Description = "two single persons: one takes the place of the other")]
    [TestCase(1, true, ExtractionConfidence.Medium)]
    [TestCase(3, true, ExtractionConfidence.High)]
    public async Task ManySpotsAreNoChance(int spots, bool hasOtherSpawns, ExtractionConfidence confidence)
    {
        for (uint i = 0; i < spots; ++i)
            AddSpawn(100 + i, Man, i * 50);
        if (hasOtherSpawns)
        {
            AddSpawn(200, Man, 1000);
            AddSpawn(201, Woman, 1050);
        }
        var places = Enumerable.Range(0, spots).Select(i => Seen(Woman, i * 50)).ToArray();
        var found = await Find(places);
        Assert.That(places.Select(p => found.Of(p)!.Confidence), Is.All.EqualTo(confidence));
        Assert.That(found.Of(places[0])!.Entries, Is.EqualTo(new[] { Man, Woman }));
    }

    [Test]
    public async Task AllWhichAppearThereAreOneSpot()
    {
        AddSpawn(100, Man, 0);
        SeenPlace woman = Seen(Woman, 0), child = Seen(Child, 0.1f);
        var found = await Find(woman, child);
        Assert.That(found.Of(woman), Is.SameAs(found.Of(child)));
        Assert.That(found.Of(woman)!.Entries, Is.EqualTo(new[] { Man, Woman, Child }));
    }

    [Test]
    public async Task ASpawnWithSeveralCreaturesGetsOneMore()
    {
        var spawn = AddSpawn(100, 0, 0);
        choices.AddRange([new SpawnChoice<ICreature>(spawn, Man), new SpawnChoice<ICreature>(spawn, Woman)]);
        SeenPlace child = Seen(Child, 0), woman = Seen(Woman, 0);
        var found = await Find(child, woman);
        Assert.That(found.Of(child)!.Entries, Is.EqualTo(new[] { Man, Woman, Child }));
        Assert.That(found.Of(woman), Is.Null, "the database knows it");
    }

    [Test]
    public void ANewPoolChoosesWhatIsThere()
    {
        var plan = SpawnPoolPlan.ForSpotOf(new PlacedSpawn(100, 0, Vector3.Zero), "Man / Woman");
        Assert.That(plan, Has.Property(nameof(plan.IsOfSpot)).True);
        Assert.That((plan.Step, plan.Pool.Limit, plan.Pool.Spawns.Single().Guid), Is.EqualTo((SpawnPoolStep.ShareSpot, 1u, 100u)));
    }
}
