using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Pools;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

/// <summary>Attackers which come one after the other.</summary>
public class SpawnWavesTests
{
    private const uint Attacker = 38531;

    [TestCase(1_000, 4, false)]
    [TestCase(60_000, 4, true, Description = "ordinary creatures")]
    [TestCase(1_000, 1, true, Description = "only one, it can really be so quick")]
    public async Task TheNextOfAWaveIsNoRespawn(long after, int spawnsInDatabase, bool canApply)
    {
        var sniff = SceneDoubtsTests.NewSniff();
        List<SniffedObject> units = [];
        for (int i = 0; i < 4; ++i)
        {
            units.AddRange([Unit($"dead{i}", i * 20, null), Unit($"next{i}", i * 20, null)]);
            sniff.Events.Add(new SniffEvent { Type = SniffEventType.Death, Guid = $"dead{i}", TimeMs = 0 });
            sniff.Events.Add(new SniffEvent { Type = SniffEventType.Spawn, Guid = $"next{i}", TimeMs = after, Position = [i * 20, 0, 0] });
        }
        List<SniffCandidate> found = [];
        await new RespawnExtractor(Substitute.For<ICachedDatabaseProvider>(), Substitute.For<IQueryGenerator<CreatureRespawnUpdate>>(), Substitute.For<IQueryGenerator<GameObjectRespawnUpdate>>())
            .Extract(ContextOf(sniff, units, [.. Enumerable.Range(1, spawnsInDatabase).Select(i => Spawn((uint)i, 0))]), found, default);
        Assert.That(found.Single().CreateQuery != null, Is.EqualTo(canApply));
        Assert.That(found[0].Confidence == ExtractionConfidence.Low, Is.EqualTo(!canApply));
    }

    [TestCase(3, 3, Description = "each can be a slip")]
    [TestCase(4, 1)]
    public async Task ManySpotsWithSeveralSpawnsAreOneSuggestion(int spots, int suggestions)
    {
        List<ICreature> spawns = [.. Enumerable.Range(0, spots * 2).Select(i => Spawn((uint)i + 1, i / 2 * 50))];
        var database = Substitute.For<ICachedDatabaseProvider>();
        database.GetCreaturesByMapAsync(0).Returns(spawns);
        database.GetGameEventCreaturesAsync().Returns([]);
        List<SniffCandidate> found = [];
        await new DoubledSpawnExtractor(database, null!, []).Extract(ContextOf(SceneDoubtsTests.NewSniff(), [.. Enumerable.Range(0, spots).Select(i => Unit($"{i}", i * 50, spawns[i * 2]))], spawns), found, default);
        Assert.That(found, Has.Count.EqualTo(suggestions));
        if (suggestions == 1)
            Assert.That(found[0].Title, Does.EndWith($"{spots * 2} spawns are on only {spots} spots"));
    }

    private static SniffExtractionContext ContextOf(SniffEventCollector sniff, List<SniffedObject> units, IReadOnlyList<ICreature> spawns) => new()
    {
        Sniffs = [sniff], Creatures = units, GameObjects = [], UnknownEntries = [], CreatureSpawns = new Dictionary<uint, IReadOnlyList<ICreature>> { [Attacker] = spawns }, GameObjectSpawns = new GameObjectSpawns(), Addons = new CreatureAddons(Substitute.For<IDatabaseProvider>(), true),
        OtherScripts = CreatureScriptUses.None, Spells = Substitute.For<IDbcSpellService>(), CoreMajorVersion = 0, WanderDistances = new SeenWanderDistances([])
    };

    private static ICreature Spawn(uint guid, float x)
    {
        var spawn = Substitute.For<ICreature>();
        spawn.Guid.Returns(guid);
        spawn.Entry.Returns(Attacker);
        spawn.X.Returns(x);
        spawn.Respawn.Returns(new RespawnTime(300));
        return spawn;
    }

    private static SniffedObject Unit(string guid, float x, ICreature? spawn) => new()
    {
        Guid = new UniversalGuid { Entry = Attacker, Type = UniversalHighGuid.Creature }, GuidString = guid, Map = 0, DatabaseCreature = spawn,
        Sightings = { new Sighting(0, new SniffObjectInfo { Entry = Attacker, FirstPosition = [x, 0, 0], LastPacket = 10 }) }
    };
}
