using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneSpawnsTests
{
    private const uint Defender = 10948;

    [TestCase(1, 2, false, Description = "the others can be too far away to hear them")]
    [TestCase(1, 3, true)]
    [TestCase(2, 4, false)]
    public void ASceneCanBeOnlyOfSomeOfTheSpawns(int playing, int silent, bool isOnlyOfSome)
    {
        var events = new List<SniffEvent>();
        for (int i = 0; i < playing + silent; ++i)
        {
            events.Add(new SniffEvent { Type = SniffEventType.Spawn, Entry = Defender, Guid = $"c{i}" });
            if (i < playing)
                events.Add(new SniffEvent { Type = SniffEventType.Chat, Entry = Defender, Guid = $"c{i}", Text = "To arms!" });
        }
        var spawns = SceneSpawns.Count(events, Defender, [new SceneStep { Kind = SceneStepKind.Talk, Entry = Defender, Text = "To arms!", Time = 0 }]);

        Assert.That((spawns, spawns.IsOnlyOfSome), Is.EqualTo((new SceneSpawns(playing, silent), isOnlyOfSome)));
        Assert.That(SceneSpawns.Count(events, Defender, []), Is.EqualTo(default(SceneSpawns)));
    }
}
