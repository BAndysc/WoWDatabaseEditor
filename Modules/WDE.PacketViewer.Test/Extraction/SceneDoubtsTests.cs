using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.DBC;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Processing.Processors.Utils;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneDoubtsTests
{
    [TestCase(1300, true, Description = "each one speaks at its own spawn")]
    [TestCase(9000, false, Description = "they were there for a while")]
    public void LinesAtTheSpawnsAreNoScene(long sinceSpawn, bool isDoubtful)
    {
        var sniff = new SniffEventCollector(Substitute.For<IWaypointProcessor>(), Substitute.For<IChatEmoteSoundProcessor>(), Substitute.For<IRandomMovementDetector>(),
            Substitute.For<IDespawnDetector>(), Substitute.For<ISpellCastProcessor>(), Substitute.For<IAuraSlotTracker>(), Substitute.For<IUpdateObjectFollower>(),
            Substitute.For<IPlayerGuidFollower>(), Substitute.For<IMapAreaStore>());
        var lines = new List<SniffEvent>();
        for (int i = 0; i < 3; ++i)
        {
            sniff.Events.Add(Of(SniffEventType.Spawn, i, i * 10_000));
            lines.Add(Of(SniffEventType.Chat, i, i * 10_000 + sinceSpawn));
        }
        sniff.Events.AddRange(lines);
        var doubt = SceneDoubts.Find([new SeenScene { Sniff = 0, Lines = lines, FromPacket = 1, ToPacket = 2, StartMs = sinceSpawn }], [sniff]);
        Assert.That(doubt, isDoubtful ? Is.Not.Null : Is.Null);
    }

    private static SniffEvent Of(SniffEventType type, int kobold, long time) =>
        new() { Type = type, Guid = $"kobold{kobold}", Entry = 42024, ObjectType = UniversalHighGuid.Creature, Text = $"line {kobold}", TimeMs = time };
}
