using NUnit.Framework;
using WDE.Common.Services;
using WDE.DbcStore.Spells;

namespace WDE.DbcStore.Test;

public class SpellEffectSlotsTests
{
    [TestCase(new uint[] { 0, 1, 2 }, "0,1,2")]
    [TestCase(new uint[] { 1, 0 }, "0,1", Description = "a later effect can come first in the file")]
    [TestCase(new uint[] { 2, 0, 1 }, "0,1,2")]
    [TestCase(new uint[] { 0, 2 }, "0,,2", Description = "one can be missing")]
    public void NoEffectIsLost(uint[] order, string expected)
    {
        string[]? effects = null;
        foreach (var index in order)
            SpellEffectSlots.Put(ref effects, index, index.ToString());
        Assert.AreEqual(expected, string.Join(",", effects!));
    }

    [TestCase(new[] { SpellEffectType.None, SpellEffectType.KnockBack, SpellEffectType.SchoolDamage }, 3, Description = "the first slot can be empty")]
    [TestCase(new[] { SpellEffectType.Dummy, SpellEffectType.None, SpellEffectType.Dummy }, 3)]
    [TestCase(new[] { SpellEffectType.Dummy, SpellEffectType.None, SpellEffectType.None }, 1)]
    [TestCase(new[] { SpellEffectType.None, SpellEffectType.None, SpellEffectType.None }, 0)]
    public void EmptySlotsBeforeTheLastOneCount(SpellEffectType[] effects, int expected) =>
        Assert.AreEqual(expected, new FixedEffectTypeArray3 { A = effects[0], B = effects[1], C = effects[2] }.UsedSlots);
}
