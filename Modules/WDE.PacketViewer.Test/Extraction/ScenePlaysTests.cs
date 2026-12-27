using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class ScenePlaysTests
{
    private static SniffEvent Emote(int packet, long time, int emote, string guid = "actor") =>
        new() { Packet = packet, TimeMs = time, Type = "emote", Emote = emote, Guid = guid };

    private static IEnumerable<SniffEvent> Play(int packet, long time) => new[]
    {
        Emote(packet, time, 5), Emote(packet + 1, time + 1000, 1, "other"), Emote(packet + 2, time + 10000, 5), Emote(packet + 3, time + 12000, 6)
    };

    [Test]
    public void FindsAllPlays()
    {
        var events = Play(10, 1000).Concat(Play(20, 200500)).Concat(new[] { Emote(25, 250000, 5) }).Concat(Play(30, 400000)).ToList();
        var plays = SceneBuilder.FindPlays(events, "actor", 20, 23);
        Assert.That(plays, Is.EqualTo(new[] { (10, 1000L), (20, 200500L), (30, 400000L) }));
    }

    [Test]
    public void SameStepsWithOtherPausesAreNotTheScene()
    {
        var events = Play(10, 1000).Concat(new[] { Emote(20, 100000, 5), Emote(21, 150000, 5), Emote(22, 160000, 6) }).ToList();
        Assert.That(SceneBuilder.FindPlays(events, "actor", 10, 13), Has.Count.EqualTo(1));
    }
}
