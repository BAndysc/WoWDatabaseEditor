using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneJumpsTests
{
    private const uint Knockback = 50, Bolt = 51;

    [TestCase(Knockback, "jumper", 0, true)]
    [TestCase(Knockback, "jumper", 1500, true)]
    [TestCase(Knockback, "jumper", 9000, false)]
    [TestCase(Knockback, "another", 0, false)]
    [TestCase(Bolt, "jumper", 0, false)]
    public void TheJumpOfAKnockbackIsLeftOut(uint spell, string target, int jumpsAfter, bool isLeftOut)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Arg.Any<uint>()).Returns(true);
        spells.GetSpellEffectsCount(Arg.Any<uint>()).Returns(1);
        spells.GetSpellEffectType(Knockback, 0).Returns(SpellEffectType.KnockBack);
        spells.GetSpellEffectType(Bolt, 0).Returns(SpellEffectType.SchoolDamage);
        const long start = 100000;
        SniffEvent[] events = [new() { Packet = 1, TimeMs = start, Type = SniffEventType.SpellCast, Guid = "caster", Spell = spell, Targets = [target] }];
        var steps = new List<SceneStep> { new() { Kind = SceneStepKind.Jump, Entry = 7, Actor = "jumper", Time = jumpsAfter, Packet = 2 } };

        var left = SceneJumps.RemoveOfSpells(steps, events, start, spells);

        Assert.That((left.Count, steps.Count), Is.EqualTo(isLeftOut ? (1, 0) : (0, 1)));
        Assert.That(left.Select(j => j.Spell), Is.All.EqualTo(Knockback));
    }
}
