using System.Collections.Generic;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneAurasTests
{
    private const string Actor = "actor", Player = "player";
    private const uint Spell = 28892, OtherSpell = 100;
    private const int EndPacket = 10;

    private static readonly EndedAura[] TheAura = [new(EndPacket, Actor, Spell)];

    private static HashSet<EndedAura> EndedByScript(SniffEvent? atTheEnd, bool isChannel = false, bool isCast = true, uint? durationMs = null, bool isThereAtFirst = false, bool isHitForScripts = false, SpellEffectType effectOfHit = SpellEffectType.None, bool becomesAnother = false)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Spell).Returns(true);
        spells.GetAttributes<SpellAttr1>(Spell).Returns(isChannel ? SpellAttr1.IsChannelled : default);
        spells.Exists(OtherSpell).Returns(isHitForScripts || effectOfHit != SpellEffectType.None);
        spells.GetSpellEffectsCount(OtherSpell).Returns(effectOfHit != SpellEffectType.None ? 1 : 0);
        spells.GetSpellEffectType(OtherSpell, 0).Returns(effectOfHit);
        List<SniffEvent> events = [];
        if (isThereAtFirst)
            events.Add(Event(1, 999, SniffEventType.InRange, Actor));
        if (isCast)
            events.Add(Event(1, 1000, SniffEventType.SpellCast, Actor, Spell));
        var applied = Event(2, 1000, SniffEventType.AuraApplied, Actor, Spell);
        applied.DurationMs = durationMs;
        events.Add(applied);
        if (atTheEnd != null)
            events.Add(atTheEnd);
        events.Add(Event(EndPacket, 9000, SniffEventType.AuraRemoved, Actor, Spell));
        if (becomesAnother)
            events.Add(Event(EndPacket, 9000, SniffEventType.EntryChanged, Actor));
        return SceneAuras.EndedByScript(events, new HashSet<string> { Actor }, 1, EndPacket, spells);
    }

    private static SniffEvent Event(int packet, long time, SniffEventType type, string guid, uint? spell = null) => new()
    {
        Packet = packet, TimeMs = time, Type = type, Guid = guid, Spell = spell, ObjectType = guid == Player ? UniversalHighGuid.Player : UniversalHighGuid.Creature
    };

    [Test]
    public void AnEndlessAuraIsTakenOffByTheScript() => Assert.That(EndedByScript(null), Is.EquivalentTo(TheAura));

    [Test]
    public void AnAuraWithATimeEndsAlone() => Assert.That(EndedByScript(null, durationMs: 8000), Is.Empty);

    [Test]
    public void AnAuraOfTheTemplateIsNotOfTheScript() => Assert.That(EndedByScript(null, isCast: false), Is.Empty);

    [Test]
    public void AnAuraWhichWasThereAtTheFirstSightIsTakenOffByTheScript() =>
        Assert.That(EndedByScript(null, isCast: false, isThereAtFirst: true), Is.EquivalentTo(TheAura));

    [TestCase(SniffEventType.Death, false, true)]
    [TestCase(SniffEventType.CombatEnter, false, true)]
    [TestCase(SniffEventType.Move, true, true)]
    [TestCase(SniffEventType.Move, false, false, Description = "only a channel ends with the next step")]
    public void SomethingElseEndsIt(SniffEventType type, bool isChannel, bool isExplained) =>
        Assert.That(EndedByScript(Event(9, 8990, type, Actor), isChannel), Has.Count.EqualTo(isExplained ? 0 : 1));

    [Test]
    public void WhoBecomesAnotherAndFightsLosesItByTheScript() =>
        Assert.That(EndedByScript(Event(9, 8990, SniffEventType.CombatEnter, Actor), becomesAnother: true), Is.EquivalentTo(TheAura));

    [Test]
    public void AnotherAuraOfTheSamePacketIsNotOfTheScript() =>
        Assert.That(EndedByScript(Event(EndPacket, 9000, SniffEventType.AuraRemoved, Actor, OtherSpell)), Is.EquivalentTo(TheAura));

    [TestCase(Actor, 0)]
    [TestCase("other", 1)]
    public void AHitEndsIt(string target, int ended)
    {
        var hit = Event(9, 8990, SniffEventType.SpellCast, Player, OtherSpell);
        hit.Targets = [target];
        Assert.That(EndedByScript(hit), Has.Count.EqualTo(ended));
    }

    /// <summary>A bandage wakes who only seems to be dead: the heal itself takes no aura away.</summary>
    [TestCase(SpellEffectType.Heal, 1)]
    [TestCase(SpellEffectType.Dispel, 0)]
    public void AHealEndsNoAura(SpellEffectType effect, int ended)
    {
        var hit = Event(9, 8990, SniffEventType.SpellCast, Player, OtherSpell);
        hit.Targets = [Actor];
        Assert.That(EndedByScript(hit, effectOfHit: effect), Has.Count.EqualTo(ended));
    }

    [TestCase(120000u, true, 1, Description = "it was asleep, and the player woke it")]
    [TestCase(120000u, false, 0, Description = "the spell itself can take it off")]
    [TestCase(8000u, true, 0, Description = "it ended alone at this moment")]
    [TestCase(null, true, 1)]
    public void AnAnswerToASpellEndsItTooSoon(uint? durationMs, bool isHitForScripts, int ended)
    {
        var hit = Event(9, 8990, SniffEventType.SpellCast, Player, OtherSpell);
        hit.Targets = [Actor];
        Assert.That(EndedByScript(hit, durationMs: durationMs, isHitForScripts: isHitForScripts), Has.Count.EqualTo(ended));
    }
}
