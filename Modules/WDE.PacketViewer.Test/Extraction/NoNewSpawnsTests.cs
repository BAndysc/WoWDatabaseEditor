using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class NoNewSpawnsTests
{
    private readonly NoNewSpawns known = new("spawn");

    private void Add(uint entry, string guid, NoNewSpawn why) => known.Add(
        new SniffCandidate { Id = guid, Kind = "spawn", Entry = entry, SniffGuids = [guid], Packets = [1], Notes = ["own"], Confidence = ExtractionConfidence.Low, Title = guid },
        new SeenPlace(default, [new SniffedObject { Guid = new UniversalGuid { Entry = entry }, GuidString = guid, Map = 0, Sightings = { new Sighting(0, new SniffObjectInfo { Entry = entry }) } }]), why);

    [Test]
    public void AllOfAnEntryAreOneSuggestion()
    {
        Add(5, "a", new NoNewSpawn(NoSpawnReason.UnseenSpawn, 100));
        Add(5, "b", new NoNewSpawn(NoSpawnReason.OnlyInFight));
        Add(5, "c", new NoNewSpawn(NoSpawnReason.OnlyInFight));
        Add(6, "d", new NoNewSpawn(NoSpawnReason.OnTheWay));
        var all = known.Suggest().ToList();
        Assert.That(all.Select(c => c.Entry), Is.EqualTo(new uint[] { 5, 6 }));
        Assert.That(all[0].SniffGuids, Is.EqualTo(new[] { "a", "b", "c" }));
        Assert.That(all[0].Notes.Count(n => n.StartsWith("1 of them") && n.Contains("100") || n.StartsWith("2 of them")), Is.EqualTo(2));
        // (one alone keeps what is told about it)
        Assert.That(all[1].Notes, Is.EqualTo(new[] { "own" }));
    }
}
