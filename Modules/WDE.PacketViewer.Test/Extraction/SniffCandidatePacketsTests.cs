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

    private static SniffEvent Event(int packet, string? guid, uint? entry) => new() { Packet = packet, Type = SniffEventType.Chat, Guid = guid, Entry = entry };

    private static PacketOfSniff Find(uint? entry, string? guid, params int[] packets) => SniffCandidatePackets.Find(Sniffs, new SniffCandidate
    {
        Id = "", Kind = "", Title = "", Confidence = ExtractionConfidence.Low, Entry = entry,
        SniffGuids = guid == null ? new() : new() { guid }, Packets = packets.ToList()
    });

    [Test]
    public void TheSniffWhereThePacketIsAboutTheCreature()
    {
        Assert.That(Find(5, null, 5), Is.EqualTo(new PacketOfSniff(1, 5)));
        Assert.That(Find(null, "C", 1, 5), Is.EqualTo(new PacketOfSniff(0, 5)));
        Assert.That(Find(null, null, 9, 7), Is.EqualTo(new PacketOfSniff(1, 7)), "only one has this packet");
        Assert.That(Find(null, null, 9), Is.EqualTo(new PacketOfSniff(null, 9)));
        Assert.That(Find(8, null, 100), Is.EqualTo(new PacketOfSniff(null, 100)));
    }

    [Test]
    public void TheCreatureOfThePacket()
    {
        SniffCandidate Candidate(uint? entry, params string[] guids) => new() { Id = "", Kind = "", Title = "", Confidence = ExtractionConfidence.Low, Entry = entry, SniffGuids = guids.ToList() };
        Assert.That(SniffCandidatePackets.FindGuid(Sniffs[0], Candidate(3, "A", "C"), 5), Is.EqualTo("C"));
        Assert.That(SniffCandidatePackets.FindGuid(Sniffs[0], Candidate(2), 5), Is.EqualTo("B"));
        Assert.That(SniffCandidatePackets.FindGuid(Sniffs[0], Candidate(8, "X", "Y"), 9), Is.EqualTo("X"));
        Assert.That(SniffCandidatePackets.FindGuid(Sniffs[0], Candidate(null), 9), Is.Null);
    }

    [Test]
    public void AChosenPacketOfTheCandidate()
    {
        var candidate = new SniffCandidate { Id = "", Kind = "", Title = "", Confidence = ExtractionConfidence.Low, Entry = 5, Packets = new() { 5, 7 } };
        Assert.That(SniffCandidatePackets.Find(Sniffs, candidate, new[] { 7 }), Is.EqualTo(new PacketOfSniff(1, 7)));
    }
}
