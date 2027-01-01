using System.Linq;
using System.Numerics;
using NUnit.Framework;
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
