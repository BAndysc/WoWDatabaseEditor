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
        .. Enumerable.Range(times, alone).Select(i => Emote(Goma, i * EveryMs))]], Goma);

    [TestCase(8, 0, 0, true)]
    [TestCase(8, 0, 1, true, Description = "the partner was not there once")]
    [TestCase(8, 0, 8, false, Description = "it plays alone, too")]
    [TestCase(2, 0, 0, false, Description = "chance")]
    [TestCase(8, 1500, 0, false, Description = "an answer")]
    public void OneScriptPlaysBoth(int times, int laterMs, int alone, bool isTogether) => Assert.That(Find(times, laterMs, alone)?.Partner, Is.EqualTo(isTogether ? Zazo : (uint?)null));

    [Test]
    public void AnotherOneOfTheEntryCanBeThePartner() =>
        Assert.That(SynchronousGesture.Find([[.. Enumerable.Range(0, 5).SelectMany(i => new[] { Emote(Goma, i * EveryMs, "a"), Emote(Goma, i * EveryMs, "b") })]], Goma)?.Partner, Is.EqualTo(Goma));

    [Test]
    public void PartnersWhichChangeAreChance() =>
        Assert.That(SynchronousGesture.Find([[.. Enumerable.Range(0, 8).SelectMany(i => new[] { Emote(Goma, i * EveryMs), Emote(Zazo, i * EveryMs, $"{i % 4}") })]], Goma), Is.Null);
}
