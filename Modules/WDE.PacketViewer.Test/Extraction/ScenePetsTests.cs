using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class ScenePetsTests
{
    private const long Start = 5000;
    private const string Servant = "servant";

    [TestCase(false, new long[] { 0, 3000, 9000 })]
    [TestCase(true, new long[] { 0, 2000, 3000, 9000 }, Description = "a script can drive it")]
    public void WhoIsCharmedGoesWhereThePlayerWants(bool isRidden, long[] kept)
    {
        var info = new SniffObjectInfo { Guid = Servant, Entry = 28802, ObjectType = UniversalHighGuid.Creature, FirstPacket = 1, LastPacket = 9 };
        info.Controlled.Add(new ControlledTime(Start + 1000, Start + 8000));
        List<SniffEvent> events = isRidden ? [new() { Type = SniffEventType.VehicleEnter, Guid = "player", Target = Servant, TimeMs = Start + 1000 }] : [];
        List<SceneStep> steps =
        [
            .. new[] { (0, SceneStepKind.Move), (2000, SceneStepKind.Move), (3000, SceneStepKind.Talk), (9000, SceneStepKind.Move) }
                .Select(s => new SceneStep { Kind = s.Item2, Entry = 28802, Actor = Servant, Time = s.Item1 })
        ];

        var left = ScenePets.RemoveMoves(steps, events, Start, new Dictionary<string, SniffObjectInfo> { [Servant] = info });

        Assert.That(steps.Select(s => s.Time), Is.EqualTo(kept));
        Assert.That(left.Sum(l => l.Count), Is.EqualTo(4 - kept.Length));
    }
}
