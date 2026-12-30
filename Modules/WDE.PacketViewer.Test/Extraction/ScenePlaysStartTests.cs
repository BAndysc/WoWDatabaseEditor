using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class ScenePlaysStartTests
{
    private const uint Goon = 5, Ejected = 90615, Common = 100;
    private const string Line = "What did that dragon do?";

    private static SniffEvent Spawn(long time) => new() { TimeMs = time, Type = SniffEventType.Spawn, Entry = Goon, Guid = "goon", ObjectType = UniversalHighGuid.Creature };
    private static SniffEvent Said(long time) => new() { TimeMs = time, Type = SniffEventType.Chat, Entry = Goon, Guid = "goon", Text = Line, ObjectType = UniversalHighGuid.Creature };
    private static SniffEvent Cast(long time, uint spell) => new() { TimeMs = time, Type = SniffEventType.SpellCast, Guid = "player", Spell = spell, ObjectType = UniversalHighGuid.Player };

    /// <summary>The player is thrown out of the vehicle, and that long after it they speak.</summary>
    private static readonly List<SniffEvent> Events =
    [
        Spawn(10_000), Cast(20_000, Common), Cast(36_800, Ejected), Said(39_000), Said(39_100),
        Cast(60_000, Common), Cast(61_000, Common), Spawn(100_000), Cast(109_900, Common), Cast(110_000, Ejected), Cast(112_000, Common), Said(112_300)
    ];

    [Test]
    public void WhatHasTheSamePauseInAllPlaysIsTheStart()
    {
        var plays = ScenePlaysStart.PlaysOf(Events, Goon, Line);
        Assert.That(plays, Is.EqualTo(new[] { 39_000L, 112_300L }), "lines at once are one play");
        var start = ScenePlaysStart.Find(Events, Goon, plays).Single();
        Assert.That((start.Example.Spell, start.After), Is.EqualTo(((uint?)Ejected, new TimeRange(2200, 2300))));
    }

    /// <summary>They say it somewhere else once more.</summary>
    [Test]
    public void OneOfThePlaysCanHaveAnotherReason()
    {
        var start = ScenePlaysStart.Find([.. Events, Said(500_000)], Goon, [39_000, 112_300, 500_000]).Single();
        Assert.That((start.Example.Spell, start.Plays), Is.EqualTo(((uint?)Ejected, 2)));
    }

    [TestCase(62_000, "Hurry!", true)]
    [TestCase(65_000, "Hurry!", false, Description = "at another moment")]
    [TestCase(62_000, Line, false)]
    public void AnotherLineAfterTheSameStartIsTold(long saidAt, string text, bool isTold)
    {
        var other = Said(saidAt);
        other.Text = text;
        SniffEvent[] events = [Spawn(10_000), Said(12_000), Spawn(60_000), other];
        SceneStep[] steps = [new() { Kind = SceneStepKind.Talk, Entry = Goon, Time = 0, Text = Line }];
        var variants = SceneLineVariants.Find(events, Goon, steps, SceneTrigger.Of(events[0])!, 12_000).ToList();
        Assert.That(variants.SelectMany(v => v.Instead).Select(e => e.Text), isTold ? Is.EqualTo(new[] { text }) : Is.Empty);
    }

    /// <summary>The creature shows its option in another menu once the player knows it.</summary>
    [TestCase("I am ready.", true)]
    [TestCase("Who are you?", false)]
    public void TheSameOptionOfAnotherMenuIsTheSameStart(string second, bool isSame)
    {
        SniffEvent[] events = [Option(10_000, 10972, "I am ready."), Said(12_000), Option(60_000, 10974, second), Said(62_000)];
        Assert.That(ScenePlaysStart.PausesOf(events, SceneTrigger.Of(events[0])!, [12_000, 62_000]), Is.EqualTo(new TimeRange(2000, isSame ? 2000 : 52_000)));

        static SniffEvent Option(long time, uint menu, string text) => new() { TimeMs = time, Type = SniffEventType.GossipSelect, Entry = Goon, Guid = "goon", Id = menu, Text = text, ObjectType = UniversalHighGuid.Creature };
    }

    [Test]
    public void OnePlayTellsNothing() => Assert.That(ScenePlaysStart.Find(Events, Goon, [39_000]), Is.Empty);

    [Test]
    public void TheSpawnHasAnotherPauseEachTime()
    {
        var spawn = SceneTrigger.Of(Events[0])!;
        var pauses = ScenePlaysStart.PausesOf(Events, spawn, [39_000, 112_300])!.Value;
        Assert.That((pauses, ScenePlaysStart.IsConstant(pauses)), Is.EqualTo((new TimeRange(12_300, 29_000), false)));
        Assert.That(ScenePlaysStart.PausesOf(Events, spawn, [5000]), Is.Null);
    }
}
