using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SpawnsElsewhereTests
{
    private const int SeenMap = 1, OtherMap = 648;

    private static ICreature Spawn(uint guid, int map, float x)
    {
        var spawn = Substitute.For<ICreature>();
        spawn.Guid.Returns(guid);
        spawn.Map.Returns(map);
        spawn.X.Returns(x);
        return spawn;
    }

    private static SniffedObject Seen(string guid, float x, ICreature? spawn = null)
    {
        var seen = new SniffedObject { Guid = new UniversalGuid(), GuidString = guid, Map = SeenMap, DatabaseCreature = spawn };
        seen.Sightings.Add(new Sighting(0, new SniffObjectInfo { Guid = guid, FirstPosition = [x, 0, 0] }));
        return seen;
    }

    [Test]
    public void TheSpawnsWhichDidItAreTold()
    {
        ICreature first = Spawn(5, SeenMap, 0), second = Spawn(6, SeenMap, 10);
        var elsewhere = SpawnsElsewhere.Find([first, second, Spawn(7, OtherMap, 0), Spawn(8, SeenMap, 5000)],
            [Seen("A", 0, first), Seen("B", 10, second), Seen("C", 20)], new HashSet<string> { "A", "C" });
        Assert.That(elsewhere!.Value.Count, Is.EqualTo(2));
        Assert.That(elsewhere.Value.Seen, Is.EqualTo(new uint[] { 5 }));
    }

    [Test]
    public void OneOfManyIsNoOtherPlace()
    {
        var spawns = Enumerable.Range(0, 9).Select(i => Spawn((uint)i, SeenMap, i)).Append(Spawn(9, OtherMap, 0)).ToList();
        Assert.That(SpawnsElsewhere.Find(spawns, [Seen("A", 0)], new HashSet<string> { "A" }), Is.Null);
        Assert.That(SpawnsElsewhere.Find([], [Seen("A", 0)], new HashSet<string> { "A" }), Is.Null);
    }

    [TestCase(2, 1, false)]
    [TestCase(1, 2, true)]
    public void MostAreMoreThanAHalf(int here, int away, bool areMost)
    {
        var spawns = Enumerable.Range(0, here).Select(i => Spawn((uint)i, SeenMap, 0)).Concat(Enumerable.Range(here, away).Select(i => Spawn((uint)i, OtherMap, 0))).ToList();
        Assert.That(SpawnsElsewhere.Find(spawns, [Seen("A", 0)], new HashSet<string>())!.Value.AreMost, Is.EqualTo(areMost));
    }

    [TestCase(false, true, Description = "its spawn is on a ship")]
    [TestCase(true, false)]
    public void TheOnlySpawnIsTheOneWhichCameAlong(bool hasSpawnHere, bool isSame)
    {
        List<ICreature> spawns = hasSpawnHere ? [Spawn(5, OtherMap, 0), Spawn(6, SeenMap, 0)] : [Spawn(5, OtherMap, 0)];
        Assert.That(SpawnsElsewhere.Find(spawns, [Seen("A", 0)], new HashSet<string> { "A" }) == null, Is.EqualTo(isSame));
    }
}
