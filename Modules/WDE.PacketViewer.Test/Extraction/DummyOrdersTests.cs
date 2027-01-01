using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class DummyOrdersTests
{
    private const uint Jokkum = 30105, Order = 61319, Answer = 56541;
    private const long Start = 5000;

    private static SniffEvent Cast(long time, uint spell, bool byPlayer = true) => new()
        { Type = SniffEventType.SpellCast, TimeMs = Start + time, Spell = spell, ObjectType = byPlayer ? UniversalHighGuid.Player : UniversalHighGuid.Creature, Guid = byPlayer ? "player" : "jokkum" };

    private static List<string> Notes(SpellEffectType effect, params SniffEvent[] answers)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Order).Returns(true);
        spells.GetSpellEffectsCount(Order).Returns(1);
        spells.GetSpellEffectType(Order, 0).Returns(effect);
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Cast, Entry = Jokkum, Time = 0, Id = Order, TargetsPlayer = true }];
        return [.. DummyOrders.NotesOf(steps, Start, [Cast(0, Order, false), .. answers], spells)];
    }

    [Test]
    public void WhatThePlayerCastsAfterADummyIsTold() =>
        Assert.That(Notes(SpellEffectType.Dummy, Cast(600, Answer)).Single(), Does.Contain($"{Answer}").And.Contain("spell_script_names"));

    [Test]
    public void ASpellWhichDoesSomethingNeedsNoAnswer() => Assert.That(Notes(SpellEffectType.SchoolDamage, Cast(600, Answer)), Is.Empty);

    [Test]
    public void WhatThePlayerCastsAtOtherTimesTooIsNoAnswer() => Assert.That(Notes(SpellEffectType.Dummy, Cast(600, Answer), Cast(60000, Answer)), Is.Empty);

    [TestCase(3, false, "56541")]
    [TestCase(600, false, "", Description = "that is only a question")]
    [TestCase(3, true, "", Description = "its hit starts the scene: it would never end")]
    public void WhatThePlayerCastsInTheSameMomentIsDrafted(long at, bool hitsCaster, string expected)
    {
        var answer = Cast(at, Answer);
        answer.Target = hitsCaster ? "jokkum" : null;
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(default).ReturnsForAnyArgs(true);
        spells.GetSpellEffectsCount(Order).Returns(1);
        spells.GetSpellEffectType(Order, 0).Returns(SpellEffectType.Dummy);
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Cast, Entry = Jokkum, Actor = "jokkum", Time = 0, Id = Order }, new() { Kind = SceneStepKind.Despawn, Entry = Jokkum, Time = 1600 }];
        List<string> notes = [];
        DummyOrders.Add(steps, Start, [Cast(0, Order, false), answer], spells, notes);
        Assert.That(string.Join(" ", steps.Skip(1).SkipLast(1).Select(s => s.Id)), Is.EqualTo(expected));
        Assert.That(notes, Has.Count.EqualTo(expected == "" ? 0 : 1));
    }
}
