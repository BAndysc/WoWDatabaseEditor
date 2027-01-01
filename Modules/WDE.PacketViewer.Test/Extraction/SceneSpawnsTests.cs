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

    [TestCase(2, 0, 2, Description = "a timer brings them, and the player talked to somebody by chance")]
    [TestCase(1, 0, 0, Description = "the other one can have another reason")]
    [TestCase(2, 1, 0, Description = "it was the same option")]
    public void WhoComesWithoutTheClickAsWellDoesNotNeedIt(int others, int withClick, int expected)
    {
        var events = new List<SniffEvent>();
        for (int i = 0; i <= others; ++i)
        {
            if (i == 0 || i <= withClick)
                events.Add(new SniffEvent { Type = SniffEventType.GossipSelect, Packet = i * 10, TimeMs = 100_000 * (i + 1) - 500, Entry = 30726, Id = 10082, Value = 5 });
            events.Add(new SniffEvent { Type = SniffEventType.Spawn, Packet = i * 10 + 1, TimeMs = 100_000 * (i + 1), Entry = Defender, Guid = $"c{i}", Position = [5, 5, 5] });
        }
        var spawn = SceneTrigger.Of(events[1])! with { Before = SceneTrigger.Of(events[0]) };

        Assert.That(spawn.Before, Is.Not.Null);
        Assert.That(SceneSpawns.CountWithoutCause(events, spawn), Is.EqualTo(expected));
    }
}
