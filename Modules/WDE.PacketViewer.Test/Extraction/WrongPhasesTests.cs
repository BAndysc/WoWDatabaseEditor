using System.Numerics;
using NUnit.Framework;
using WDE.Common.Utils;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Pools;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class WrongPhasesTests
{
    private const uint Mathias = 47592;

    [TestCase(327, 0.4f, true)]
    [TestCase(327, 5, false, Description = "another one of the entry")]
    [TestCase(321, 0.4f, false, Description = "the player has the phase: it was matched, or is somebody else's place")]
    public void TheSpawnOnTheSpotIsInAnotherPhase(int phaseOfSpawn, float yards, bool isFound)
    {
        var spawn = new PlacedSpawn(5, 0, new Vector3(yards, 0, 0)) { Phases = new SmallReadOnlyList<int>(phaseOfSpawn) };
        var phases = new WrongPhases(_ => [spawn]);
        Assert.That(phases.Find(Seen(321))?.Guid, isFound ? Is.EqualTo(5) : Is.Null);
        Assert.That(phases.Find(Seen(331)) == null || !isFound, Is.True, "it is moved only once");
    }

    [TestCase(321u, 321u, true)]
    [TestCase(327u, 321u, false, Description = "it is there already")]
    [TestCase(169u, 397u, false, Description = "the player had a phase which the database does not know: rather it is of that one")]
    [TestCase(169u, 169u, true)]
    public void ItIsOnlyMovedToAPhaseWhichIsSure(uint phase, uint phaseOfPlayer, bool canMove)
    {
        var spawn = new PlacedSpawn(5, 0, Vector3.Zero) { Phases = new SmallReadOnlyList<int>(327) };
        Assert.That(WrongPhases.CanMoveTo(phase, Seen(phaseOfPlayer).Units[0], spawn), Is.EqualTo(canMove));
    }

    private static SeenPlace Seen(uint phaseOfPlayer)
    {
        var item = new SniffedObject { Guid = new UniversalGuid { Entry = Mathias }, GuidString = $"{phaseOfPlayer}", Map = 0 };
        var shift = new SniffEvent { Type = SniffEventType.PhaseShift, Phases = [phaseOfPlayer] };
        item.Add(new Sighting(0, new SniffObjectInfo { FirstPacket = 10, LastPacket = 12 }), new PlayerPhases([shift]));
        return new SeenPlace(Vector3.Zero, [item]);
    }
}
