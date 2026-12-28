using NUnit.Framework;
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
}
