using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SniffCandidatePacketsTests
{
    private static readonly IReadOnlyList<IReadOnlyList<SniffEvent>> Sniffs = new[]
    {
        new[] { Event(1, "A", 1), Event(5, "B", 2), Event(5, "C", 3), Event(9, null, null) },
        new[] { Event(5, "D", 4), Event(5, "E", 5), Event(7, null, null), Event(9, null, null) }
    };

    private static SniffEvent Event(int packet, string? guid, uint? entry) => new() { Packet = packet, Type = "x", Guid = guid, Entry = entry };

    private static (int?, int) Find(uint? entry, string? guid, params int[] packets) => SniffCandidatePackets.Find(Sniffs, new SniffCandidate
    {
        Id = "", Kind = "", Title = "", Confidence = ExtractionConfidence.Low, Entry = entry,
        SniffGuids = guid == null ? new() : new() { guid }, Packets = packets.ToList()
    });

    [Test]
    public void TheSniffWhereThePacketIsAboutTheCreature()
    {
        Assert.That(Find(5, null, 5), Is.EqualTo(((int?)1, 5)));
        Assert.That(Find(null, "C", 1, 5), Is.EqualTo(((int?)0, 5)));
        Assert.That(Find(null, null, 9, 7), Is.EqualTo(((int?)1, 7)), "only one has this packet");
        Assert.That(Find(null, null, 9), Is.EqualTo(((int?)null, 9)));
        Assert.That(Find(8, null, 100), Is.EqualTo(((int?)null, 100)));
    }

    [Test]
    public void AChosenPacketOfTheCandidate()
    {
        var candidate = new SniffCandidate { Id = "", Kind = "", Title = "", Confidence = ExtractionConfidence.Low, Entry = 5, Packets = new() { 5, 7 } };
        Assert.That(SniffCandidatePackets.Find(Sniffs, candidate, new[] { 7 }), Is.EqualTo(((int?)1, 7)));
    }
}
