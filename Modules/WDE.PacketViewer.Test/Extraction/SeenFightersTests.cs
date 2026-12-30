using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SeenFightersTests
{
    private static SeenPlace Place(uint entry, string guid) => new(default, [new SniffedObject { Guid = new UniversalGuid { Entry = entry }, GuidString = guid, Map = 0, Sightings = { new Sighting(0, new SniffObjectInfo { Entry = entry }) } }]);

    [Test]
    public void AllOfAnEntryAreOneSuggestionWithoutSql()
    {
        var fighters = new SeenFighters();
        fighters.Add(Place(5, "a"), 100);
        fighters.Add(Place(5, "b"), null);
        fighters.Add(Place(6, "c"), null);
        var all = fighters.Suggest("spawn").ToList();
        Assert.That(all.Select(c => c.Entry), Is.EquivalentTo(new uint[] { 5, 6 }));
        Assert.That(all.Select(c => c.CreateQuery), Is.All.Null);
        Assert.That(all[0].SniffGuids, Is.EqualTo(new[] { "a", "b" }));
        Assert.That(string.Join(" ", all[0].Notes), Does.Contain("100"));
    }
}
