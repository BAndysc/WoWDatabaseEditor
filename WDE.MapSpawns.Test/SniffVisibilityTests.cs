extern alias parser;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Processing.Processors.Utils;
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
    public void WhatLeavesTheRangeDoesSoFromTheRangeOn()
    {
        var seen = new SniffVisibility();
        // the server notices late: most just behind 100 yards, fewer and fewer further behind
        for (int i = 0; i < 300; ++i)
            seen.AddLeaving(100 + i % 10);
        for (int i = 0; i < 80; ++i)
            seen.AddLeaving(110 + i % 30);
        seen.AddLeaving(64);
        Assert.That(seen.LeavingRange, Is.EqualTo(100));
    }

    [Test]
    public void StraySightingsFarAwayAreNoSecondPile()
    {
        var seen = new SniffVisibility();
        for (int i = 0; i < 4000; ++i)
            seen.Add(60 + i % 40);
        // now and then the server moves the player and tells of what is around its new place
        for (int i = 0; i < 40; ++i)
            seen.Add(200 + i * 14);
        Assert.That(seen.Range, Is.EqualTo(100));
        Assert.That(seen.FarRange, Is.EqualTo(0));
    }

    [Test]
    public void TheRangeIsToldToTheYard()
    {
        var seen = new SniffVisibility();
        // as a real sniff has it: about the same in every yard up to the range, a few just past it
        for (int yard = 55; yard < 92; ++yard)
            for (int i = 0; i < 200; ++i)
                seen.Add(yard + 0.5f);
        for (int i = 0; i < 40; ++i)
            seen.Add(92.5f);
        for (int i = 0; i < 12; ++i)
            seen.Add(93.5f);
        seen.Add(95.5f);
        Assert.That(seen.Range, Is.EqualTo(92));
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

    [Test]
    public void TheDumperNamesWhatIsSeenFromFurtherAwayThanTheRest()
    {
        var player = SniffPackets.Player(1);
        var packets = new SniffPackets();
        for (uint i = 0; i < 40; ++i)
        {
            long time = 1000 + i * 1000;
            packets.Add(time, p => p.ClientMove = new Written.PacketClientMove { Mover = player, Position = SniffPackets.Place(0, 0, 10) });
            packets.Create(time + 100, SniffPackets.Creature(299, i + 1), 98, 0, 10, comesIntoRange: true);
            if (i < 5)
                packets.Create(time + 150, SniffPackets.Creature(34832, 1000 + i), 0, 395, 10, comesIntoRange: true);
        }
        var dumper = new WDE.PacketViewer.Processing.Processors.VisibilityDumper(NSubstitute.Substitute.For<WDE.Common.Database.ICachedDatabaseProvider>());
        packets.Feed(dumper);
        var text = dumper.Generate().Result;

        Assert.That(text, Does.Contain("from about 100 yards"));
        var line = text.Split('\n').Single(l => l.Contains("34832"));
        Assert.That(line, Does.Contain("395").And.Contain("5 / 5"));
        Assert.That(text, Does.Not.Contain(" 299 "));
    }

    [Test]
    public void ASniffWithoutThePlaceOfThePlayerTellsNoRange()
    {
        var packets = new SniffPackets();
        for (uint i = 0; i < 60; ++i)
            packets.Create(1000 + i * 100, SniffPackets.Creature(299, i + 1), 700 + i, 0, 10, comesIntoRange: true);
        Assert.That(packets.Build().Visibility.Range, Is.EqualTo(0));
    }
}
