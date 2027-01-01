using System.Numerics;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;

namespace WDE.PacketViewer.Test.Extraction;

public class ScriptedSummonsTests
{
    private const uint Worgen = 26683, Furbolg = 26684;

    [TestCase(Worgen, 262.2f, false, "The summon group 1 of 26687")]
    [TestCase(Worgen, 266, false, null, Description = "it stands beside the place")]
    [TestCase(Worgen, 266, true, "The summon group 1 of 26687", Description = "it walks")]
    [TestCase(Worgen, 290, true, null, Description = "elsewhere")]
    [TestCase(Furbolg, 262.2f, false, null, Description = "nothing tells where")]
    public void WhoIsSummonedOnThePlaceNeedsNoSpawn(uint entry, float x, bool walks, string? by)
    {
        var summons = new ScriptedSummons();
        summons.Add(false, Worgen, new Vector3(262.195f, -440.5f, 105), "The summon group 1 of 26687");
        summons.Add(false, Furbolg);
        Assert.That(summons.FindAt(false, entry, new Vector3(x, -440.5f, 105), walks), Is.EqualTo(by));
        Assert.That(summons.Contains(false, entry));
        Assert.That(summons.Contains(true, entry), Is.False);
    }
}
