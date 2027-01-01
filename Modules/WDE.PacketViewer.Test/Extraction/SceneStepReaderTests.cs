using System;
using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;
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

    /// <summary>What it does first can also be the first step of the scene.</summary>
    [TestCase(73945u, -100L)]
    [TestCase(null, null, Description = "it could have respawned")]
    public void WhomASpellBringsRightBeforeTheSceneIsKnownToAppear(uint? spell, long? appearedAt)
    {
        var objects = new Dictionary<string, SniffObjectInfo>
        {
            ["a"] = new() { Entry = 7, ObjectType = UniversalHighGuid.Creature, CreatedBySpell = spell }, ["main"] = new() { Entry = 8, ObjectType = UniversalHighGuid.Creature }
        };
        List<SniffEvent> events = [Cast(SniffEventType.Spawn, 900), Cast(SniffEventType.SpellCast, 1000)];
        var read = SceneStepReader.Read(events, new HashSet<string> { "a", "main" }, objects, 0, 10000, Substitute.For<IDbcSpellService>(), "main");
        Assert.That(read.Single(s => s.Kind == SceneStepKind.Cast).AppearedAt, Is.EqualTo(appearedAt));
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

    [TestCase(SpellAuraType.PeriodicTriggerSpell, 0)]
    [TestCase(SpellAuraType.Dummy, 1, Description = "nothing tells that the aura does it")]
    public void ATickOfAnAuraIsNoStep(SpellAuraType type, int steps)
    {
        const uint Aura = 6;
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Aura).Returns(true);
        spells.GetSpellEffectsCount(Aura).Returns(1);
        spells.GetSpellEffectTriggerSpell(Aura, 0).Returns(Raise);
        spells.GetSpellAuraType(Aura, 0).Returns(type);
        var objects = new Dictionary<string, SniffObjectInfo> { ["a"] = new() { Entry = 7, ObjectType = UniversalHighGuid.Creature } };
        var applied = Cast(SniffEventType.AuraApplied, 10);
        applied.Spell = Aura;
        var tick = Cast(SniffEventType.SpellCast, 4000);
        tick.Triggered = true;
        Assert.That(SceneStepReader.Read([applied, tick], new HashSet<string> { "a" }, objects, 100, 10000, spells, null), Has.Count.EqualTo(steps));
    }

    [TestCase(SpellAuraType.ControlVehicle, new[] { SceneStepKind.RemoveNpcFlags }, 2u)]
    [TestCase(SpellAuraType.ModCharm, new[] { SceneStepKind.RemoveNpcFlags }, 2u)]
    [TestCase(SpellAuraType.Dummy, new[] { SceneStepKind.RemoveNpcFlags, SceneStepKind.Faction }, 0x01000002u)]
    public void WhatTheCoreChangesWithTheMasterIsNoStep(SpellAuraType type, SceneStepKind[] kinds, uint removedFlags)
    {
        const uint Aura = 6;
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Aura).Returns(true);
        spells.GetSpellEffectsCount(Aura).Returns(1);
        spells.GetSpellAuraType(Aura, 0).Returns(type);
        var objects = new Dictionary<string, SniffObjectInfo> { ["a"] = new() { Entry = 7, ObjectType = UniversalHighGuid.Creature } };
        var applied = Cast(SniffEventType.AuraApplied, 1000);
        applied.Spell = Aura;
        var read = SceneStepReader.Read([applied, Change(SniffEventType.NpcFlagsChanged, 1001, 0x01000002, 0), Change(SniffEventType.FactionChanged, 1002, 80, 2203)],
            new HashSet<string> { "a" }, objects, 0, 10000, spells, null);
        Assert.That(read.Select(s => s.Kind), Is.EqualTo(kinds));
        Assert.That(read[0].Id, Is.EqualTo(removedFlags));
    }

    [TestCase(35u, 1, Description = "it gives up when the player gets off")]
    [TestCase(74u, 0, Description = "its own one")]
    public void WhoIsLeftByItsMasterGetsOnlyItsOwnFactionBack(uint becomes, int steps)
    {
        const uint Aura = 6;
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Aura).Returns(true);
        spells.GetSpellEffectsCount(Aura).Returns(1);
        spells.GetSpellAuraType(Aura, 0).Returns(SpellAuraType.ControlVehicle);
        var info = new SniffObjectInfo { Entry = 7, ObjectType = UniversalHighGuid.Creature, Look = new SniffCreatureLook(74, 0, default, 1, 1) };
        var removed = Cast(SniffEventType.AuraRemoved, 1000);
        removed.Spell = Aura;
        Assert.That(SceneStepReader.Read([removed, Change(SniffEventType.FactionChanged, 1001, 5, becomes)], new HashSet<string> { "a" },
            new Dictionary<string, SniffObjectInfo> { ["a"] = info }, 0, 10000, spells, null), Has.Count.EqualTo(steps));
    }

    [Test]
    public void ANewTemplateBringsItsFactionAndFlags()
    {
        SniffEvent[] events =
        [
            Change(SniffEventType.UnitFlagsChanged, 1000, 256, 0), Change(SniffEventType.FactionChanged, 1000, 7, 1097), Change(SniffEventType.EntryChanged, 1000, 7, 42034),
            Change(SniffEventType.FactionChanged, 3000, 1097, 35)
        ];
        var read = SceneStepReader.Read(events, new HashSet<string> { "a" }, new Dictionary<string, SniffObjectInfo> { ["a"] = new() { Entry = 7, ObjectType = UniversalHighGuid.Creature } },
            0, 10000, Substitute.For<IDbcSpellService>(), null);
        Assert.That(read.Select(s => (s.Kind, s.Id)), Is.EqualTo(new[] { (SceneStepKind.UpdateTemplate, 42034u), (SceneStepKind.Faction, 35u) }));
    }

    private static SniffEvent Change(SniffEventType type, int timeMs, uint before, uint after) => new()
    {
        Packet = timeMs, TimeMs = timeMs, Type = type, Guid = "a", Entry = 7, Id = after, OldValue = before, ObjectType = UniversalHighGuid.Creature
    };

    /// <summary>It was seen again as a friend, but that is of the scene, too.</summary>
    [TestCase(35u, 74u, 35u)]
    [TestCase(74u, 35u, 0u, Description = "0 = back to its own")]
    public void AFactionIsItsOwnWhenItHadItAtFirstSight(uint becomes, uint before, uint expected)
    {
        var info = new SniffObjectInfo { Entry = 7, ObjectType = UniversalHighGuid.Creature, Faction = 35, Look = new SniffCreatureLook(74, 0, default, 1, 1) };
        var step = SceneStepReader.Read([Change(SniffEventType.FactionChanged, 1000, before, becomes)], new HashSet<string> { "a" }, new Dictionary<string, SniffObjectInfo> { ["a"] = info },
            0, 10000, Substitute.For<IDbcSpellService>(), null).Single();
        Assert.That(step.Id, Is.EqualTo(expected));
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

    /// <summary>The summoned creature goes away on its own after the scene: the script gave it the time.</summary>
    [TestCase(SniffEventType.Despawn, 66200, 65000)]
    [TestCase(SniffEventType.Despawn, 8000, null, Description = "a step of the scene does it")]
    [TestCase(SniffEventType.OutOfRange, 66200, null, Description = "the player went away")]
    [TestCase(SniffEventType.Death, 66200, null)]
    public void ASummonStaysAsLongAsInTheSniff(SniffEventType end, int endsAt, int? expected)
    {
        var objects = new Dictionary<string, SniffObjectInfo>
        {
            ["a"] = new() { Entry = 7, ObjectType = UniversalHighGuid.Creature }, ["b"] = new() { Entry = 8, ObjectType = UniversalHighGuid.Creature, SummonedBy = "a" }
        };
        List<SniffEvent> events =
        [
            new() { Packet = 1, TimeMs = 1000, Type = SniffEventType.Chat, Guid = "a", Entry = 7, Text = "Come!", ObjectType = UniversalHighGuid.Creature },
            new() { Packet = 2, TimeMs = 1200, Type = SniffEventType.Spawn, Guid = "b", Entry = 8, Position = [1, 2, 3], ObjectType = UniversalHighGuid.Creature },
            new() { Packet = endsAt, TimeMs = endsAt, Type = end, Guid = "b", Entry = 8, ObjectType = UniversalHighGuid.Creature }
        ];
        // (the corpse)
        if (end == SniffEventType.Death)
            events.Add(new() { Packet = 90000, TimeMs = 90000, Type = SniffEventType.Despawn, Guid = "b", Entry = 8, ObjectType = UniversalHighGuid.Creature });
        var read = SceneStepReader.Read(events, new HashSet<string> { "a", "b" }, objects, 0, 10000, Substitute.For<IDbcSpellService>(), "a");
        Assert.That(read.Single(s => s.Kind == SceneStepKind.Summon).StaysMs, Is.EqualTo(expected));
    }

    /// <summary>The dead run no script, so somebody who still does something summons it.</summary>
    [TestCase(SniffEventType.Death, "c")]
    [TestCase(SniffEventType.Emote, "a")]
    public void ADeadMainActorSummonsNobody(SniffEventType before, string summoner)
    {
        SniffObjectInfo Creature(uint entry) => new() { Entry = entry, ObjectType = UniversalHighGuid.Creature };
        var objects = new Dictionary<string, SniffObjectInfo> { ["a"] = Creature(7), ["b"] = Creature(8), ["c"] = Creature(9) };
        SniffEvent Of(int packet, SniffEventType type, string guid) =>
            new() { Packet = packet, TimeMs = packet * 1000, Type = type, Guid = guid, Entry = objects[guid].Entry, Text = "Come!", Position = [1, 2, 3], ObjectType = UniversalHighGuid.Creature };
        List<SniffEvent> events = [Of(1, SniffEventType.Chat, "a"), Of(2, SniffEventType.Chat, "c"), Of(3, before, "a"), Of(4, SniffEventType.Spawn, "b")];

        var read = SceneStepReader.Read(events, new HashSet<string> { "a", "b", "c" }, objects, 0, 10, Substitute.For<IDbcSpellService>(), "a");
        Assert.That(read.Single(s => s.Kind == SceneStepKind.Summon).Actor, Is.EqualTo(summoner));
    }

    [TestCase(400, 1, Description = "the core removes the riders with the vehicle")]
    [TestCase(9000, 2, Description = "it leaves earlier")]
    public void RidersWhichComeWithAVehicleGoWithIt(int vehicleGoesLater, int despawns)
    {
        Assert.That("0x24309898807044000032D6000007437C".TryParseGuid(37598, UniversalHighGuid.Vehicle, out var parsed), Is.True);
        var gasbot = parsed!.Value;
        var vehicle = gasbot.ToHexString();
        SniffEvent Event(int packet, long time, string guid, SniffEventType type) => new() { Packet = packet, TimeMs = time, Guid = guid, Entry = guid == vehicle ? 37598u : 37599u, Type = type, ObjectType = UniversalHighGuid.Creature };
        List<SniffEvent> events =
        [
            Event(1, 0, vehicle, SniffEventType.Spawn), Event(1, 0, "gas", SniffEventType.Spawn),
            Event(5, 10_000, "gas", SniffEventType.Despawn), Event(6, 10_000 + vehicleGoesLater, vehicle, SniffEventType.Despawn)
        ];
        var objects = new Dictionary<string, SniffObjectInfo>
        {
            [vehicle] = new() { Guid = vehicle, Entry = 37598, FirstPacket = 1, DespawnPacket = 6 }, ["gas"] = new() { Guid = "gas", Entry = 37599, FirstPacket = 1, DespawnPacket = 5, RidesOn = gasbot }
        };
        var read = SceneStepReader.Read(events, new HashSet<string> { vehicle, "gas" }, objects, 0, 10, Substitute.For<IDbcSpellService>(), vehicle);
        Assert.That(read.Count(s => s.Kind == SceneStepKind.Despawn), Is.EqualTo(despawns));
    }
}
