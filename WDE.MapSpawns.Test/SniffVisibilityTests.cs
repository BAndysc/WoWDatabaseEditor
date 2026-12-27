extern alias parser;
using NUnit.Framework;
using WDE.SniffRenderer.Rendering;
using Written = parser::WowPacketParser.Proto;

namespace WDE.MapSpawns.Test;

public class SniffVisibilityTests
{
    [Test]
    public void TheRangeIsWhereThePileOfSightingsEnds()
    {
        var seen = new SniffVisibility();
        // most come into range just under 100 yards, some nearer (they were made near, or went up to the player)
        for (int i = 0; i < 400; ++i)
            seen.Add(60 + i % 40);
        for (int i = 0; i < 40; ++i)
            seen.Add(i * 2);
        // a few which are no sightings of that kind
        seen.Add(131);
        seen.Add(177);
        Assert.That(seen.Range, Is.EqualTo(100));
        Assert.That(seen.FarRange, Is.EqualTo(0));
    }

    [Test]
    public void WhatIsSeenFromFarAwayMakesAPileOfItsOwn()
    {
        var seen = new SniffVisibility();
        for (int i = 0; i < 400; ++i)
            seen.Add(60 + i % 40);
        for (int i = 0; i < 90; ++i)
            seen.Add(340 + i % 60);
        Assert.That(seen.Range, Is.EqualTo(100));
        Assert.That(seen.FarRange, Is.EqualTo(400));
    }

    [Test]
    public void AFewSightingsSayNothing()
    {
        var seen = new SniffVisibility();
        for (int i = 0; i < 10; ++i)
            seen.Add(95);
        Assert.That(seen.Range, Is.EqualTo(0));
    }

    [Test]
    public void OnlyWhoComesIntoRangeWhileThePlaceOfThePlayerIsFreshCounts()
    {
        var player = SniffPackets.Player(1);
        var packets = new SniffPackets();
        packets.Add(0, p => p.ClientMove = new Written.PacketClientMove { Mover = player, Position = SniffPackets.Place(0, 0, 10) });
        for (uint i = 0; i < 40; ++i)
        {
            long time = 1000 + i * 1000;
            packets.Add(time, p => p.ClientMove = new Written.PacketClientMove { Mover = player, Position = SniffPackets.Place(0, 0, 10) });
            // comes into range 98 yards away, right after the client said where the player is
            packets.Create(time + 100, SniffPackets.Creature(299, i + 1), 98, 0, 10, comesIntoRange: true);
            // made out of nothing nearby: says nothing of how far the player sees
            packets.Create(time + 150, SniffPackets.Creature(300, 1000 + i), 20, 0, 10);
        }
        // long after the last word of the client: where the player is by now nobody knows
        packets.Create(100000, SniffPackets.Creature(301, 5000), 300, 0, 10, comesIntoRange: true);
        var replay = packets.Build();

        Assert.That(replay.Visibility.Range, Is.EqualTo(100));
        Assert.That(replay.Visibility.FarRange, Is.EqualTo(0));
    }
}
