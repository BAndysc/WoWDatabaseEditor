using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class DeathSpellTests
{
    private static IEnumerable<SniffEvent> Fight(uint entry, string guid, long time, uint combatSpell, uint? deathSpell)
    {
        SniffEvent Event(SniffEventType type, long at, uint? spell = null) => new() { Type = type, TimeMs = at, Guid = guid, Entry = entry, ObjectType = UniversalHighGuid.Creature, Spell = spell };
        yield return Event(SniffEventType.SpellCast, time, combatSpell);
        yield return Event(SniffEventType.Death, time + 5000);
        if (deathSpell != null)
            yield return Event(SniffEventType.SpellCast, time + 5100, deathSpell);
    }

    [Test]
    public void OnlySpellsOfTheMomentOfDeath()
    {
        var events = Fight(1, "a", 0, 10, 20).Concat(Fight(1, "b", 10000, 10, 20))
            .Concat(Fight(2, "c", 20000, 10, 30)) // once tells nothing
            .Concat(Fight(3, "d", 30000, 40, 40)).Concat(Fight(3, "e", 40000, 40, 40)).ToList(); // it is cast in the fight too

        var found = DeathSpells.Find([events], _ => false, _ => true);

        Assert.That(found.Select(d => (d.Entry, d.Spell)), Is.EquivalentTo(new[] { (1u, 20u), (2u, 30u) }));
        Assert.That(found.Of(1, 20, DeathSpellReason.Death), Is.Not.Null);
        Assert.That(found.Of(2, 30, DeathSpellReason.Unclear), Is.Not.Null);
    }

    [TestCase(true, DeathSpellReason.EndOfSpell)]
    [TestCase(false, DeathSpellReason.Death)]
    public void TheEndOfAnotherSpellIsNoEventOfTheDeath(bool isTriggered, DeathSpellReason reason)
    {
        const uint fervor = 15, stun = 20;
        var events = Enumerable.Range(0, 5).SelectMany(i => Fight(1, $"c{i}", i * 10000, i < 3 ? fervor : 10, i < 3 ? stun : null)).ToList();
        foreach (var cast in events.Where(e => e.Spell == stun))
            cast.Triggered = isTriggered;
        var found = DeathSpells.Find([events], _ => false, _ => true).Single();
        Assert.That((found.Reason, found.EndOf), Is.EqualTo((reason, isTriggered ? fervor : (uint?)null)));
    }

    [TestCase(10, 100, true, true)]
    [TestCase(98, 100, true, false)]
    // killed in the moment of the aggro
    [TestCase(0, 0, false, true)]
    [TestCase(0, 0, true, false)]
    public void ACastOnTheEnemyInAFightWhichJustBeganOpensIt(int castMs, int deathMs, bool isForTheDead, bool isOpening)
    {
        var events = Enumerable.Range(0, 4).SelectMany(i =>
        {
            SniffEvent Event(SniffEventType type, int after) => new() { Type = type, TimeMs = i * 10000 + after, Guid = $"c{i}", Entry = 1, ObjectType = UniversalHighGuid.Creature };
            var cast = Event(SniffEventType.SpellCast, castMs);
            (cast.Spell, cast.Target) = (20, "player");
            return new[] { Event(SniffEventType.AiReaction, 0), cast, Event(SniffEventType.Death, deathMs) };
        }).ToList();

        Assert.That(DeathSpells.Find([events], _ => false, _ => isForTheDead).Contains(1, 20), Is.EqualTo(!isOpening));
    }

    [Test]
    public void OthersTellThatACastOnTheEnemyIsOfTheDeath()
    {
        SniffEvent Event(uint entry, SniffEventType type, long time, uint? spell = null) => new()
            { Type = type, TimeMs = time, Guid = $"c{entry}", Entry = entry, Spell = spell, Target = spell == null ? null : "player", ObjectType = UniversalHighGuid.Creature };
        SniffEvent[] killedAtOnce = [Event(1, SniffEventType.AiReaction, 0), Event(1, SniffEventType.SpellCast, 0, 20), Event(1, SniffEventType.Death, 0)];
        SniffEvent[] killedLater = [Event(2, SniffEventType.AiReaction, 100), Event(2, SniffEventType.Death, 9000), Event(2, SniffEventType.SpellCast, 9000, 20)];

        Assert.That(DeathSpells.Find([killedAtOnce], _ => false, _ => false), Is.Empty);
        Assert.That(DeathSpells.Find([[.. killedAtOnce, .. killedLater]], _ => false, _ => false).Select(s => s.Entry), Is.EquivalentTo(new[] { 1, 2 }));
    }

    [TestCase(20, true)]
    [TestCase(12, false, Description = "many deaths have none of them")]
    public void EachDeathDrawsOneOfTwoSpells(int withSpell, bool isOneOfSeveral)
    {
        var events = Enumerable.Range(0, 20).SelectMany(i => Fight(1, $"c{i}", i * 10000, 10, i < 3 ? 21 : i < withSpell ? 20 : null)).ToList();
        var found = DeathSpells.Find([events], _ => false, _ => true);
        Assert.That(found.Select(d => d.IsOneOfSeveral), Is.All.EqualTo(isOneOfSeveral));
        if (isOneOfSeveral)
            Assert.That((found.Of(1, 20, DeathSpellReason.Death)!.ChanceIn(20), found.Of(1, 21, DeathSpellReason.Death)!.ChanceIn(20)), Is.EqualTo((100, 15)));
    }

    [TestCase(4, 500, true)]
    [TestCase(4, 3000, false, Description = "long before the death")]
    [TestCase(2, 500, false, Description = "too few to call one an outlier")]
    public void OneOfManyDeathsCanBeToldLate(int others, int untilDeath, bool isOfDeath)
    {
        var events = Enumerable.Range(0, others).SelectMany(i => Fight(1, $"c{i}", i * 10000, 10, 20)).ToList();
        SniffEvent Early(SniffEventType type, long at, uint? spell = null) => new() { Type = type, TimeMs = 90000 + at, Guid = "early", Entry = 1, ObjectType = UniversalHighGuid.Creature, Spell = spell };
        events.AddRange([Early(SniffEventType.SpellCast, 5000 - untilDeath, 20), Early(SniffEventType.Death, 5000)]);

        Assert.That(DeathSpells.Find([events], _ => false, _ => true).Contains(1, 20), Is.EqualTo(isOfDeath));
    }

    [TestCase("captive", null, true)]
    [TestCase(null, "captive", true, Description = "only the list of the targets is known")]
    [TestCase("c0", null, false)]
    [TestCase(null, null, false)]
    public void ADeathSpellCanBeForSomebodyElse(string? target, string? onlyInList, bool isNeverOnSelf)
    {
        var events = Fight(1, "c0", 0, 10, 20).ToList();
        (events[^1].Target, events[^1].Targets) = (target, onlyInList == null ? null : [onlyInList]);

        Assert.That(DeathSpells.Find([events], _ => false, _ => true).Single().IsNeverOnSelf, Is.EqualTo(isNeverOnSelf));
    }

    [Test]
    public void SpellInFewDeathsKillsTheCreature()
    {
        var events = Enumerable.Range(0, 10).SelectMany(i => Fight(1, $"c{i}", i * 10000, 10, i < 4 ? 20 : null)).ToList();

        var found = DeathSpells.Find([events], _ => false, _ => true);

        Assert.That(found.Select(d => (d.Entry, d.Spell)), Is.EqualTo(new[] { (1u, 20u) }));
        Assert.That(found.Single().Reason, Is.EqualTo(DeathSpellReason.KillsCreature));
    }

    [Test]
    public void SpellInTheDeathOfManyCreaturesIsOfThePlayer()
    {
        var events = Fight(1, "a", 0, 10, 20).Concat(Fight(2, "b", 10000, 10, 20)).Concat(Fight(3, "c", 20000, 10, 20)).ToList();

        var found = DeathSpells.Find([events], _ => false, _ => true);

        Assert.That(found.Select(d => (d.Entry, d.Spell)), Is.EquivalentTo(new[] { (1u, 20u), (2u, 20u), (3u, 20u) }));
        Assert.That(found.Select(d => d.Reason), Is.All.EqualTo(DeathSpellReason.OfMany));
    }

    [Test]
    public void WhatComesWithASuicideDoesNotComeWithTheDeath()
    {
        const uint suicide = 50, credit = 51, blood = 52, always = 53;
        var events = new List<SniffEvent>();
        for (int i = 0; i < 6; ++i)
        {
            SniffEvent Event(SniffEventType type, uint? spell = null, bool? triggered = null) => new() { Type = type, TimeMs = i * 10000, Guid = $"c{i}", Entry = 1, ObjectType = UniversalHighGuid.Creature, Spell = spell, Triggered = triggered };
            events.Add(Event(SniffEventType.SpellCast, always));
            if (i < 5)
                events.AddRange([Event(SniffEventType.SpellCast, credit), Event(SniffEventType.SpellCast, blood, true), Event(SniffEventType.SpellCast, suicide)]);
            events.Add(Event(SniffEventType.Death));
        }

        var found = DeathSpells.Find([events], spell => spell == suicide, _ => true);

        Assert.That(found.Because(DeathSpellReason.KillsCreature).Select(d => d.Spell), Is.EquivalentTo(new[] { suicide, credit }));
        Assert.That(found.Select(d => d.Spell), Does.Not.Contain(blood));
        Assert.That(found.Of(1, always, DeathSpellReason.Death) is { Deaths: 6 });
    }

    [TestCase(3, DeathSpellReason.NeedsAura)]
    [TestCase(1, DeathSpellReason.Death, Description = "one death without it can be an accident")]
    public void ItNeedsTheAuraOfSomebodyElse(int without, DeathSpellReason reason)
    {
        const uint soul = 20, totem = 30;
        var events = Enumerable.Range(0, 5 + without).SelectMany(i => Fight(1, $"c{i}", i * 10000, 10, i < 5 ? soul : null)).ToList();
        for (int i = 0; i < 5; ++i)
            events.Add(new SniffEvent { Type = SniffEventType.AuraApplied, TimeMs = i * 10000 + 4000, Guid = $"c{i}", Entry = 1, ObjectType = UniversalHighGuid.Creature, Spell = totem });
        var found = DeathSpells.Find([events.OrderBy(e => e.TimeMs).ToList()], _ => false, _ => true).Single();
        Assert.That((found.Reason, found.Aura), Is.EqualTo((reason, reason == DeathSpellReason.NeedsAura ? totem : (uint?)null)));
    }
}
