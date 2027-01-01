using System.Linq;
using System.Numerics;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class EmptyPlacesTests
{
    [TestCase(30, 19, 11)]
    [TestCase(30, 28, null, Description = "a few spawns are wrong")]
    [TestCase(3, 2, null, Description = "a single one can be wrong")]
    public void OnlySomeOfThePlacesHaveOne(int places, int filled, int? empty)
    {
        Vector3[] passed = [.. Enumerable.Range(0, places).Select(i => new Vector3(i * 50, 0, 0))];
        Assert.That(EmptyPlaces.Compare(passed, [.. passed.Take(filled)])?.Empty, Is.EqualTo(empty));
    }

    [TestCase(GameobjectType.Chest, 29u, true, Description = "Peacebloom before the newest cores")]
    [TestCase(GameobjectType.Chest, 57u, false)]
    [TestCase(GameobjectType.Goober, 29u, false)]
    [TestCase(GameobjectType.GatheringNode, 0u, true)]
    public void HerbsAndOresAreKnownByTheirLock(GameobjectType type, uint lockId, bool expected)
    {
        var template = Substitute.For<IGameObjectTemplate>();
        template.Type.Returns(type);
        template[0].Returns(lockId);
        var locks = Substitute.For<ILockStore>();
        locks.IsForGathering(29).Returns(true);
        Assert.That(SpawnDoubts.IsNode(template, locks), Is.EqualTo(expected));
    }

    [TestCase(575, 10, true)]
    [TestCase(575, 50, false)]
    [TestCase(571, 10, false, Description = "the same place of another map")]
    public void ThePlayerWasNear(int map, float yards, bool expected)
    {
        var player = new PlayerTrack();
        player.Add(0, new ScenePosition(0, 0, 0), 575);
        Assert.That(player.WasNear(map, new ScenePosition(yards, 0, 0), 30), Is.EqualTo(expected));
    }
}
