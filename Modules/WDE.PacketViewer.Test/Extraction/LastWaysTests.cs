using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class LastWaysTests
{
    private const uint Captive = 38643;

    [TestCase(200f, 12400, true)]
    [TestCase(2f, 12400, false, Description = "all start at the same place")]
    [TestCase(200f, 30000, false, Description = "it stays there for a while")]
    public void TheDespawnWaitsForTheArrival(float otherAt, long gone, bool waits)
    {
        var objects = new[] { 0f, otherAt }.Select(x => new SniffObjectInfo { Guid = $"{x}", ObjectType = UniversalHighGuid.Creature, Entry = Captive, FirstPosition = [x, 0, 0] }).ToDictionary(o => o.Guid);
        List<SceneStep> steps =
        [
            new() { Kind = SceneStepKind.Move, Entry = Captive, Actor = "0", Time = 7500, MovesMs = 4800, Position = [50, 0, 0] },
            new() { Kind = SceneStepKind.Despawn, Entry = Captive, Actor = "0", Time = gone }
        ];
        LastWays.Mark(steps, objects);
        Assert.That(steps[0].WaitsForArrival, Is.EqualTo(waits));
    }
}
