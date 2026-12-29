using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.Common.DBC.Structs;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class MissingMapsTests
{
    private const int Known = 571, OnlyInDatabase = 800, Newer = 1220;

    [TestCase(true, new[] { Newer })]
    [TestCase(false, new int[0], Description = "without client data nothing is known")]
    public async Task MapsWhichNeitherClientNorDatabaseHaveAreMissing(bool hasClient, int[] missing)
    {
        var client = Substitute.For<IMapAreaStore>();
        var known = Substitute.For<IMap>();
        client.Maps.Returns(hasClient ? [known] : []);
        client.GetMapById(Arg.Any<uint>()).Returns(call => hasClient && call.Arg<uint>() == Known ? known : null);
        var database = Substitute.For<IDatabaseProvider>();
        database.GetCreaturesByMapAsync(Arg.Any<int>()).Returns(call => call.Arg<int>() == OnlyInDatabase ? [Substitute.For<ICreature>()] : []);
        database.GetGameObjectsByMapAsync(Arg.Any<int>()).Returns([]);
        var sniff = SceneDoubtsTests.NewSniff();
        uint entry = 1;
        foreach (var map in new[] { Known, OnlyInDatabase, Newer })
            sniff.Objects[new UniversalGuid { Entry = entry++, Type = UniversalHighGuid.Creature }] = new SniffObjectInfo { Map = map };
        Assert.That(await MissingMaps.Find([sniff], client, database), Is.EquivalentTo(missing));
    }
}
