using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class KillCreditsTests
{
    private const uint Crusader = 28090, Speaker = 28000, CreditSpell = 100, OtherSpell = 101;
    private const long Start = 5000;

    private readonly List<string> notes = new();
    private readonly IDbcSpellService spells = Substitute.For<IDbcSpellService>();

    [SetUp]
    public void Setup()
    {
        notes.Clear();
        spells.Exists(CreditSpell).Returns(true);
        spells.GetSpellEffectsCount(CreditSpell).Returns(1);
        spells.GetSpellEffectType(CreditSpell, 0).Returns(SpellEffectType.KillCredit2);
        spells.GetSpellEffectMiscValueA(CreditSpell, 0).Returns(Crusader);
    }

    private static SceneStep Say(uint entry, long time) => new() { Kind = SceneStepKind.Talk, Entry = entry, Actor = $"guid of {entry}", Time = time, Text = "We can win this war!" };

    private static SniffEvent Credit(long time, string? victim = null) =>
        new() { Type = SniffEventType.QuestKillCredit, Packet = 10, TimeMs = Start + time, Id = Crusader, Quest = 12509, Guid = victim, ObjectType = victim != null ? UniversalHighGuid.Creature : null };

    private List<SceneStep> Add(params SniffEvent[] events)
    {
        List<SceneStep> steps = [Say(Speaker, 0), Say(Crusader, 2000), Say(Speaker, 2500), Say(Speaker, 9000)];
        KillCredits.Add(steps, Start, events, 1, 20, spells, notes);
        return steps;
    }

    [Test]
    public void TheActorOfTheCreditGivesIt()
    {
        var steps = Add(Credit(2600));
        Assert.That(steps.Select(s => (s.Kind, s.Entry, s.Time)).ElementAt(3), Is.EqualTo((SceneStepKind.KillCredit, Crusader, 2600L)));
        Assert.That(notes.Single(), Does.Contain($"with the script of {Crusader}"));
    }

    [Test]
    public void TheSameMomentHasOneTime() => Assert.That(Add(Credit(9050)).Last(), Has.Property(nameof(SceneStep.Time)).EqualTo(9000L).And.Property(nameof(SceneStep.Entry)).EqualTo(Speaker));

    [Test]
    public void ACreditWithACauseIsNotOfTheScript()
    {
        const string victim = "victim";
        Assert.That(Add(Credit(2000, victim), new SniffEvent { Type = SniffEventType.Death, TimeMs = Start + 1900, Guid = victim }), Has.Count.EqualTo(4));
        Assert.That(Add(Credit(2000), new SniffEvent { Type = SniffEventType.Death, TimeMs = Start + 1900, Guid = victim, Entry = Crusader, ObjectType = UniversalHighGuid.Creature }), Has.Count.EqualTo(4));
        Assert.That(Add(Credit(2000), new SniffEvent { Type = SniffEventType.SpellCast, TimeMs = Start + 1900, Spell = CreditSpell }), Has.Count.EqualTo(4));
        Assert.That(notes, Is.Empty);
        Assert.That(Add(Credit(2000), new SniffEvent { Type = SniffEventType.SpellCast, TimeMs = Start + 1900, Spell = OtherSpell }), Has.Count.EqualTo(5));
    }

    [Test]
    public void WithoutAnActorItIsOnlyANote()
    {
        Assert.That(Add(Credit(6000)), Has.Count.EqualTo(4));
        Assert.That(notes.Single(), Does.Contain("no actor does something"));
    }
}
