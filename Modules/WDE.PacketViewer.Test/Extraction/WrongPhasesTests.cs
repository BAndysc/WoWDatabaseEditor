using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Utils;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Pools;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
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

    [TestCase(2, 2)]
    [TestCase(3, 1, Description = "one line for all")]
    public async Task AWholeVillageIsOneSuggestion(int count, int suggestions)
    {
        var writer = Substitute.For<ISpawnPhaseProvider>();
        writer.PhaseIdColumn.Returns("PhaseId");
        writer.PhaseGroupColumn.Returns("PhaseGroup");
        var all = new WrongPhaseSuggestions(writer);
        for (uint guid = 1; guid <= count; ++guid)
            all.Add(new WrongPhase(Seen(321), new PlacedSpawn(guid, 0, Vector3.Zero) { Phases = new SmallReadOnlyList<int>(327) }, [321], guid == 1 ? ["the same", "only one"] : ["the same"]));
        var suggested = all.Suggest().ToList();
        Assert.That(suggested, Has.Count.EqualTo(suggestions));
        if (suggestions > 1)
            return;
        Assert.That(suggested[0].Title, Does.EndWith("are in phase 321, and their spawns in 327, 3 spawns (map 0)"));
        Assert.That(suggested[0].Notes, Has.Member("the same").And.Member("1 of them: only one"));
        Assert.That((await suggested[0].CreateQuery!(false))!.QueryString, Does.Contain("`guid` IN (1, 2, 3)"));
    }

    private static SeenPlace Seen(uint phaseOfPlayer)
    {
        var item = new SniffedObject { Guid = new UniversalGuid { Entry = Mathias }, GuidString = $"{phaseOfPlayer}", Map = 0 };
        var shift = new SniffEvent { Type = SniffEventType.PhaseShift, Phases = [phaseOfPlayer] };
        item.Add(new Sighting(0, new SniffObjectInfo { FirstPacket = 10, LastPacket = 12 }), new PlayerPhases([shift]));
        return new SeenPlace(Vector3.Zero, [item]);
    }
}
