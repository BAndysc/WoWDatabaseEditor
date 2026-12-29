using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class PlayerPhasesTests
{
    private static SniffEvent Shift(int packet, params uint[] phases) => new() { Type = SniffEventType.PhaseShift, Packet = packet, TimeMs = packet * 1000L, Phases = [.. phases] };
    private static SniffEvent Seen(int packet) => new() { Type = SniffEventType.InRange, Packet = packet, TimeMs = packet * 1000L };

    private static readonly List<SniffEvent> Sniff = [Seen(1), Shift(5, 378), Seen(10), Seen(19), Shift(20, 379), Seen(25), Shift(30, 380)];

    [TestCase(10, 15, new uint[] { 378 })]
    [TestCase(10, 25, new uint[] { 378, 379 })]
    [TestCase(19, 19, new uint[] { 378, 379 }, Description = "it came together with the phase")]
    [TestCase(1, 40, null, Description = "nobody told them yet")]
    public void OnlyThePhasesOfItsTimeCount(int first, int last, uint[]? phases) =>
        Assert.That(new PlayerPhases(Sniff).During(new SniffObjectInfo { FirstPacket = first, LastPacket = last }), phases == null ? Is.Null : Is.EquivalentTo(phases));

    [TestCase(378, true)]
    [TestCase(380, false)]
    [TestCase(169, true, Description = "everybody is in it")]
    [TestCase(0, true)]
    public void ASpawnOfAnotherPhaseWasNotSeen(int phase, bool isSeen)
    {
        var item = new SniffedObject { Guid = default, GuidString = "", Map = 0 };
        item.Add(new Sighting(0, new SniffObjectInfo { FirstPacket = 10, LastPacket = 12 }), new PlayerPhases(Sniff));
        Assert.That(item.CanBeIn((uint)phase), Is.EqualTo(isSeen));
        Assert.That(PlayerPhases.CanSee(item.PhasesOfPlayer, null), "the core has masks");
    }
}
