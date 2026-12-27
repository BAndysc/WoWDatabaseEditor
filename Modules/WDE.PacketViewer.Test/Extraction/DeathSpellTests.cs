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

        var found = DeathSpell.Find(new[] { events });

        Assert.That(found.Keys, Is.EquivalentTo(new[] { (1u, 20u), (2u, 30u) }));
        Assert.That(found[(1, 20)] is { OfPlayer: false, KillsCreature: false, IsUnclear: false });
        Assert.That(found[(2, 30)] is { OfPlayer: false, KillsCreature: false, IsUnclear: true });
    }

    [Test]
    public void SpellInFewDeathsKillsTheCreature()
    {
        var events = Enumerable.Range(0, 10).SelectMany(i => Fight(1, $"c{i}", i * 10000, 10, i < 4 ? 20 : null)).ToList();

        var found = DeathSpell.Find(new[] { events });

        Assert.That(found.Keys, Is.EqualTo(new[] { (1u, 20u) }));
        Assert.That(found.Values.Single().KillsCreature);
    }

    [Test]
    public void SpellInTheDeathOfManyCreaturesIsOfThePlayer()
    {
        var events = Fight(1, "a", 0, 10, 20).Concat(Fight(2, "b", 10000, 10, 20)).Concat(Fight(3, "c", 20000, 10, 20)).ToList();

        var found = DeathSpell.Find(new[] { events });

        Assert.That(found.Keys, Is.EquivalentTo(new[] { (1u, 20u), (2u, 20u), (3u, 20u) }));
        Assert.That(found.Values.All(d => d.OfPlayer), Is.True);
    }
}
