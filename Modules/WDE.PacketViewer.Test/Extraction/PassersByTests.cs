using System.Linq;
using System.Numerics;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.DBC;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Processing.Processors.Utils;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class PassersByTests
{
    private const float Walk = 2.5f, Run = 8;

    private SniffEventCollector sniff = null!;

    [SetUp]
    public void Create()
    {
        sniff = new SniffEventCollector(Substitute.For<IWaypointProcessor>(), Substitute.For<IChatEmoteSoundProcessor>(), Substitute.For<IRandomMovementDetector>(),
            Substitute.For<IDespawnDetector>(), Substitute.For<ISpellCastProcessor>(), Substitute.For<IAuraSlotTracker>(), Substitute.For<IUpdateObjectFollower>(),
            Substitute.For<IPlayerGuidFollower>(), Substitute.For<IUnitPositionFollower>(), Substitute.For<IMapAreaStore>());
        sniff.Events.Add(new SniffEvent { Type = SniffEventType.InRange, Packet = 1 });
    }

    private static SniffedObject Creature(float x, float speed, UniversalGuid guid = default)
    {
        var track = new MovementTrack();
        track.Points.Add(new TrackPoint { Position = new Vector3(x, 0, 0) });
        track.Points.Add(new TrackPoint { Position = new Vector3(x + speed * 10, 0, 0) });
        track.MoveSeconds = 10;
        var info = new SniffObjectInfo { FirstPacket = 1, LastPacket = 9, FirstPosition = [x, 0, 0] };
        return new SniffedObject { Guid = guid, GuidString = guid.ToHexString(), Map = 0, Sightings = { new Sighting(0, info) }, Tracks = { track } };
    }

    [TestCase(4, Run, 3, true)]
    [TestCase(3, Run, 3, false, Description = "too few")]
    [TestCase(4, Walk, 3, false, Description = "they live there")]
    [TestCase(4, Run, 100, false, Description = "far from each other")]
    public void AHerdPasses(int count, float speed, float between, bool passes)
    {
        var herd = Enumerable.Range(0, count).Select(i => Creature(i * between, speed)).ToList();
        Assert.That(new PassersBy([sniff], herd).Find(new SeenPlace(default, [herd[0]])), passes ? Is.Not.Null : Is.Null);
    }

    [TestCase(UniversalHighGuid.Player, true)]
    [TestCase(UniversalHighGuid.Creature, false)]
    public void WhatAPlayerDrivesHasItsHomeSomewhereElse(UniversalHighGuid rider, bool driven)
    {
        var guid = new UniversalGuid { Entry = 7, Type = UniversalHighGuid.Vehicle };
        var vehicle = Creature(0, Walk, guid);
        sniff.Objects[new UniversalGuid { Entry = 1 }] = new SniffObjectInfo { ObjectType = rider, RidesOn = guid };
        Assert.That(new PassersBy([sniff], [vehicle]).Find(new SeenPlace(default, [vehicle])), driven ? Is.Not.Null : Is.Null);
    }

    [TestCase(94, 800, true)]
    [TestCase(100, 800, false, Description = "it only saw the player")]
    [TestCase(94, 9000, false, Description = "the player can have done that")]
    public void WhoIsHurtAtFirstSightWasFighting(float health, long after, bool passes)
    {
        var creature = Creature(0, Walk);
        sniff.Events.Add(new SniffEvent { Type = SniffEventType.InRange, Guid = creature.GuidString });
        sniff.Events.Add(new SniffEvent { Type = SniffEventType.AiReaction, Guid = creature.GuidString, TimeMs = after, HealthPct = health });
        Assert.That(new PassersBy([sniff], [creature]).Find(new SeenPlace(default, [creature])), passes ? Is.Not.Null : Is.Null);
    }

    [TestCase(true, true)]
    [TestCase(false, false)]
    public void WhoFightsAndVanishesAliveIsOfABattle(bool fought, bool passes)
    {
        var info = new SniffObjectInfo { FirstPacket = 1, LastPacket = 9, DespawnPacket = 9, FoughtAtFirst = fought };
        var creature = new SniffedObject { Guid = default, GuidString = "", Map = 0, Sightings = { new Sighting(0, info) } };
        Assert.That(new PassersBy([sniff], [creature]).Find(new SeenPlace(default, [creature])), passes ? Is.Not.Null : Is.Null);
    }
}
