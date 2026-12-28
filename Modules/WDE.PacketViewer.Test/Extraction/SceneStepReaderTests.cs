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

    [TestCase(new[] { 1000, 1000 }, new int[0], 2, Description = "both casts are at once: the script does it twice")]
    [TestCase(new[] { 2500, 2500 }, new[] { 1000 }, 2, Description = "only one of them is the end of the cast")]
    [TestCase(new[] { 2500 }, new[] { 1000 }, 1)]
    public void EachCastWithoutAStartIsAStep(int[] casts, int[] starts, int steps)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.GetSpellCastingTime(Raise).Returns(TimeSpan.FromMilliseconds(CastTimeMs));
        var objects = new Dictionary<string, SniffObjectInfo> { ["a"] = new() { Entry = 7, ObjectType = UniversalHighGuid.Creature } };
        List<SniffEvent> events = [.. starts.Select(s => Cast(SniffEventType.SpellCastStart, s)), .. casts.Select(c => Cast(SniffEventType.SpellCast, c))];
        Assert.That(SceneStepReader.Read(events, new HashSet<string> { "a" }, objects, 0, 10000, spells, null), Has.Count.EqualTo(steps));
    }

    [TestCase(SpellTarget.UnitDestAreaEntry, true)]
    [TestCase(SpellTarget.UnitSrcAreaEntry, false, Description = "around the caster: it needs no target")]
    public void ASpellAtAPlaceIsForWhoIsThere(SpellTarget where, bool isOnHit)
    {
        const uint Rat = 9;
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Raise).Returns(true);
        spells.GetSpellEffectsCount(Raise).Returns(1);
        spells.GetSpellEffectTargetType(Raise, 0).Returns((where, SpellTarget.NoTarget));
        var objects = new Dictionary<string, SniffObjectInfo>
        {
            ["a"] = new() { Entry = 7, ObjectType = UniversalHighGuid.Creature }, ["rat"] = new() { Entry = Rat, ObjectType = UniversalHighGuid.Creature }
        };
        var cast = new SniffEvent
        {
            Packet = 1, TimeMs = 1, Type = SniffEventType.SpellCast, Guid = "a", Entry = 7, Spell = Raise, ObjectType = UniversalHighGuid.Creature, Position = [1, 2, 3], Targets = ["rat"]
        };
        var step = SceneStepReader.Read([cast], new HashSet<string> { "a" }, objects, 0, 10, spells, null).Single();
        Assert.That((step.TargetsSelf, step.TargetEntry), Is.EqualTo((!isOnHit, isOnHit ? Rat : (uint?)null)));
    }
}
