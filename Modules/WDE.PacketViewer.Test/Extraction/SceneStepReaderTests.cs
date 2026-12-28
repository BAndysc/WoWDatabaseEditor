using System;
using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneStepReaderTests
{
    private const uint Raise = 5;
    private const int CastTimeMs = 1500;

    private static SniffEvent Cast(SniffEventType type, int timeMs) => new()
    {
        Packet = timeMs, TimeMs = timeMs, Type = type, Guid = "a", Entry = 7, Spell = Raise, Target = "player", ObjectType = UniversalHighGuid.Creature
    };

    [TestCase(new[] { 100, 900, 2000 }, 3500, new[] { 2000 }, Description = "a player clicks it again and again")]
    [TestCase(new[] { 100, 5000 }, 6500, new[] { 100, 5000 }, Description = "the end of the first one was not seen")]
    public void ACastWhichBeginsAgainWasInterrupted(int[] starts, int end, int[] steps)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.GetSpellCastingTime(Raise).Returns(TimeSpan.FromMilliseconds(CastTimeMs));
        var objects = new Dictionary<string, SniffObjectInfo> { ["a"] = new() { Entry = 7, ObjectType = UniversalHighGuid.Creature } };
        List<SniffEvent> events = [.. starts.Select(s => Cast(SniffEventType.SpellCastStart, s)), Cast(SniffEventType.SpellCast, end)];
        var read = SceneStepReader.Read(events, new HashSet<string> { "a" }, objects, 0, 10000, spells, null);
        Assert.That(read.Select(s => s.Packet), Is.EqualTo(steps));
    }
}
