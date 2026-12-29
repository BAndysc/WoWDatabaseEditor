using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneEscortTests
{
    private const string Miner = "miner";

    private static SniffEvent Event(int packet, long time, SniffEventType type, string? text = null) =>
        new() { Packet = packet, TimeMs = time, Type = type, Guid = Miner, Entry = 29434, ObjectType = UniversalHighGuid.Creature, Text = text, Map = 571 };

    private static SniffEvent Move(int packet, long time, float x, uint durationMs)
    {
        var move = Event(packet, time, SniffEventType.Move);
        (move.Position, move.DurationMs) = ([x, 0, 0], durationMs);
        return move;
    }

    private static List<SniffEvent> Comes(params IEnumerable<SniffEvent> then)
    {
        var comes = Event(1, 0, SniffEventType.InRange);
        comes.Position = [0, 0, 0];
        return [comes, .. then];
    }

    private static readonly SniffEvent Asks = Event(10, 200000, SniffEventType.GossipSelect);

    [Test]
    public void ItGoesOnUntilTheLastThingAfterTheWay()
    {
        var events = Comes(Asks, Event(11, 200100, SniffEventType.Chat, "Let me know when you're ready"), Move(12, 201000, 400, 60000), Event(13, 262000, SniffEventType.Chat, "I'm going to bring it to Ricket"),
            Move(14, 266000, 430, 4000), Event(15, 271000, SniffEventType.Despawn), Event(16, 280000, SniffEventType.Chat, "Later"));
        var escort = SceneEscort.Of(events).Single();
        Assert.That((escort.StartPacket, escort.EndPacket, escort.Yards), Is.EqualTo((10, 15, 430f)));

        // the silence on the way does not end the scene
        var scene = SceneExtractor.Find(events, [new SniffObjectInfo { Guid = Miner, Entry = 29434, ObjectType = UniversalHighGuid.Creature, FirstPosition = [0, 0, 0] }], 0).Single();
        Assert.That(scene.Lines.Select(l => l.Packet), Is.EqualTo(new[] { 11, 13 }));
        Assert.That((scene.ToPacket, scene.Escort), Is.EqualTo((15, escort)));
    }

    [Test]
    public void ItSetsOffWithoutAWord()
    {
        var events = Comes(Asks, Move(12, 201000, 400, 60000), Event(13, 262000, SniffEventType.Chat, "I'm going to bring it to Ricket"));
        var scene = SceneExtractor.Find(events, [new SniffObjectInfo { Guid = Miner, Entry = 29434, ObjectType = UniversalHighGuid.Creature, FirstPosition = [0, 0, 0] }], 0).Single();
        Assert.That((scene.FromPacket, scene.ToPacket, scene.StartMs, scene.Trigger?.Kind), Is.EqualTo((12, 13, 201000L, SceneTriggerKind.GossipSelect)));
    }

    [Test]
    public void AFightOnTheWayDoesNotEndIt()
    {
        var events = Comes(Asks, Move(11, 201000, 50, 8000), Event(12, 205000, SniffEventType.CombatEnter), Move(13, 206000, 500, 1000), Event(14, 290000, SniffEventType.CombatExit), Move(15, 291000, 100, 8000));
        var escort = SceneEscort.Of(events).Single();
        Assert.That(escort.EndPacket, Is.EqualTo(15));
    }

    [Test]
    public void AShortWayIsNone() => Assert.That(SceneEscort.Of(Comes(Asks, Move(11, 201000, 20, 3000))), Is.Empty);

    [Test]
    public void WhoWalksAnywayIsNotEscorted() =>
        Assert.That(SceneEscort.Of(Comes(Move(2, 180000, 40, 8000), Asks, Move(11, 201000, 200, 30000))), Is.Empty);

    [Test]
    public void WhoFollowsThePlayerIsNotEscorted() =>
        Assert.That(SceneEscort.Of(Comes(Enumerable.Range(1, 20).Select(i => Move(10 + i, 200000 + i * 1000, i * 10, 3000)).Prepend(Asks))), Is.Empty);
}
