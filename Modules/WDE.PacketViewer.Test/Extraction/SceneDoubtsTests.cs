using WDE.PacketViewer.Extraction.Combat;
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
        var sniff = NewSniff();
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

    [TestCase(true, true)]
    [TestCase(false, false, Description = "no spell hits them")]
    public void AnswersToASpellAreNoScene(bool areHit, bool areAnswers)
    {
        const int minute = 60_000;
        var sniff = NewSniff();
        for (int i = 0; i < 5; ++i)
        {
            if (areHit)
                sniff.Events.Add(new SniffEvent { Type = SniffEventType.SpellCast, Guid = "player", Spell = 80987, Targets = [$"kobold{i}"], TimeMs = i * minute });
            sniff.Events.Add(Of(SniffEventType.Chat, i, i * minute + 3000));
        }
        var lines = sniff.Events.Where(e => e.Type == SniffEventType.Chat).Take(3).ToList();
        Assert.That(SceneDoubts.AreAnswers(new SeenScene { Sniff = 0, Lines = lines, FromPacket = 1, ToPacket = 2, StartMs = 0 }, new HitLineFinder([sniff])), Is.EqualTo(areAnswers));
    }

    internal static SniffEventCollector NewSniff(IPlayerGuidFollower? player = null)
    {
        var waypoints = Substitute.For<IWaypointProcessor>();
        waypoints.State.Returns([]);
        return new(waypoints, Substitute.For<IChatEmoteSoundProcessor>(), Substitute.For<IRandomMovementDetector>(),
            Substitute.For<IDespawnDetector>(), Substitute.For<ISpellCastProcessor>(), Substitute.For<IAuraSlotTracker>(), Substitute.For<IUpdateObjectFollower>(),
            player ?? Substitute.For<IPlayerGuidFollower>(), Substitute.For<IUnitPositionFollower>(), Substitute.For<IMapAreaStore>());
    }

    private static SniffEvent Of(SniffEventType type, int kobold, long time) =>
        new() { Type = type, Guid = $"kobold{kobold}", Entry = 42024, ObjectType = UniversalHighGuid.Creature, Text = $"line {kobold}", TimeMs = time };

    [TestCase(13_300, 4_900, 2_400, true, Description = "the thanks for a rescue, after any call for help")]
    [TestCase(4_900, 5_000, 6_100, false)]
    [TestCase(300, 900, 1_500, false, Description = "too short to tell")]
    public void AScriptWaitsTheSameTimeInEveryPlay(long first, long second, long third, bool isDoubt)
    {
        Assert.That(SceneDoubts.Find([Play(first), Play(second), Play(third)], []), isDoubt ? Is.Not.Null : Is.Null);
        Assert.That(SceneDoubts.Find([Play(first), Play(second)], []), Is.Null);
    }

    [TestCase("bunny1", "bunny2", true)]
    [TestCase("bunny1", "bunny1", false)]
    [TestCase("bunny1", null, false)]
    public void CommentsOnPlacesAreNoScene(string first, string? second, bool isDoubt)
    {
        var scene = new SeenScene { Sniff = 0, Lines = [To(first, 0), To(second, 19_400)], FromPacket = 1, ToPacket = 2, StartMs = 0 };
        var sniff = NewSniff();
        foreach (var bunny in new[] { "bunny1", "bunny2" })
            sniff.Events.Add(new SniffEvent { Type = SniffEventType.Spawn, Guid = bunny, ObjectType = UniversalHighGuid.Creature });
        Assert.That(SceneDoubts.Find([scene], [sniff]), isDoubt ? Is.Not.Null : Is.Null);

        static SniffEvent To(string? target, long time) => new()
            { Type = SniffEventType.Chat, Guid = "companion", Entry = 28215, Text = $"line {time}", TimeMs = time, Target = target };
    }

    [Test]
    public void WhatFollowsIsTheSameInEveryPlay() => Assert.That(SceneDoubts.Find([Play(2000), Play(2000, "I'll be out of here!")], []), Is.Not.Null);

    private static SeenScene Play(long pause, string then = "I'm grateful.") =>
        new() { Sniff = 0, Lines = [LineOf(1, 0, "Get me out of here!"), LineOf(2, pause, then)], FromPacket = 1, ToPacket = 2, StartMs = 0 };

    private static SniffEvent LineOf(int packet, long time, string text) =>
        new() { Packet = packet, TimeMs = time, Type = SniffEventType.Chat, Guid = "prisoner", Entry = 47621, ObjectType = UniversalHighGuid.Creature, Text = text };
}
