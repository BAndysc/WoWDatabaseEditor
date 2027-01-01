using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SynchronousGestureTests
{
    private const uint Goma = 1, Zazo = 2;
    private const int EveryMs = 5000;

    private static SniffEvent Emote(uint entry, long time, string? guid = null) =>
        new() { Type = SniffEventType.Emote, Emote = 396, Entry = entry, Guid = guid ?? $"{entry}", TimeMs = time, ObjectType = UniversalHighGuid.Creature };

    private static SynchronousGesture? Find(int times, int laterMs, int alone = 0) => SynchronousGesture.Find([[
        .. Enumerable.Range(0, times).SelectMany(i => new[] { Emote(Goma, i * EveryMs), Emote(Zazo, i * EveryMs + laterMs) }),
        .. Enumerable.Range(times, alone).Select(i => Emote(Goma, i * EveryMs))]], Goma, Near);

    private static bool Near(string guid, string other) => true;

    [Test]
    public void FarAwayTheirTimersOnlyBeganTogether() =>
        Assert.That(SynchronousGesture.Find([[.. Enumerable.Range(0, 8).SelectMany(i => new[] { Emote(Goma, i * EveryMs), Emote(Zazo, i * EveryMs) })]], Goma, (_, _) => false), Is.Null);

    [TestCase(8, 0, 0, true)]
    [TestCase(8, 0, 1, true, Description = "the partner was not there once")]
    [TestCase(8, 0, 8, false, Description = "it plays alone, too")]
    [TestCase(2, 0, 0, false, Description = "chance")]
    [TestCase(8, 1500, 0, false, Description = "an answer")]
    public void OneScriptPlaysBoth(int times, int laterMs, int alone, bool isTogether) => Assert.That(Find(times, laterMs, alone)?.Partner, Is.EqualTo(isTogether ? Zazo : (uint?)null));

    [TestCase(0, false, true)]
    [TestCase(0, true, false, Description = "the first spell makes it cast")]
    [TestCase(1500, false, false)]
    public void TwoWhichCastInTheSameMomentPlayAScene(int laterMs, bool isTriggered, bool isScene)
    {
        const uint wound = 95695, breath = 95691;
        SniffEvent Cast(uint entry, uint spell, long time, bool triggered = false) =>
            new() { Type = SniffEventType.SpellCast, Spell = spell, Entry = entry, Guid = $"{entry}", TimeMs = time, Triggered = triggered, ObjectType = UniversalHighGuid.Creature };
        SniffEvent[] events = [.. Enumerable.Range(0, 5).SelectMany(i => new[] { Cast(Goma, wound, i * EveryMs), Cast(Zazo, breath, i * EveryMs + laterMs, isTriggered) })];
        Assert.That(SynchronousGesture.FindCasts([events], Goma, new HashSet<uint> { wound })?.Partner, Is.EqualTo(isScene ? Zazo : (uint?)null));
    }

    [Test]
    public void AnotherOneOfTheEntryCanBeThePartner() =>
        Assert.That(SynchronousGesture.Find([[.. Enumerable.Range(0, 5).SelectMany(i => new[] { Emote(Goma, i * EveryMs, "a"), Emote(Goma, i * EveryMs, "b") })]], Goma, Near)?.Partner, Is.EqualTo(Goma));

    /// <summary>Two of the twelve Snowplain Shamans 27279.</summary>
    [Test]
    public void TwoTimersOfAnEntryCanBeginTogether()
    {
        const int ofOthers = 400;
        SniffEvent[] events = [.. Enumerable.Range(0, 5).SelectMany(i => Enumerable.Range(0, 6).Select(unit => Emote(Goma, i * EveryMs + (unit < 2 ? 0 : unit * ofOthers), $"{unit}")))];
        Assert.That(SynchronousGesture.Find([events], Goma, Near), Is.Null);
    }

    [Test]
    public void PartnersWhichChangeAreChance() =>
        Assert.That(SynchronousGesture.Find([[.. Enumerable.Range(0, 8).SelectMany(i => new[] { Emote(Goma, i * EveryMs), Emote(Zazo, i * EveryMs, $"{i % 4}") })]], Goma, Near), Is.Null);
}
