using System.Collections.Generic;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Test.Extraction;

public class OtherScriptsTests
{
    private const uint Beam = 52681;

    [TestCase(2, true)]
    [TestCase(3, false, Description = "one of them has no script which casts it")]
    public void ScriptsOfSpawnsHaveToBeThereForAllWhoCast(int creatures, bool isThere)
    {
        var scripts = new OtherScripts(new HashSet<uint> { 1, 2 }, [new CastOfOther(Beam, "a", 1), new CastOfOther(Beam, "b", 2)]);
        Assert.That(scripts.Cast([Beam], creatures), Is.EqualTo(isThere));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void OnlyAScriptWhichSurelyCastsItCounts(bool isSure) =>
        Assert.That(new OtherScripts(new HashSet<uint>(), [new CastOfOther(Beam, "a list", null, isSure)]).Cast([Beam], 5), Is.EqualTo(isSure));

    [Test]
    public void AScriptOfPathPointsIsNoTimer()
    {
        var scripts = new OtherScripts(new HashSet<uint>(), [new CastOfOther(Beam, "waypoint_scripts 1198", 7) { IsAtPoints = true }]);
        Assert.That(scripts.Cast([Beam], 1), Is.False);
        Assert.That(scripts.Describe(3, Substitute.For<IDbcSpellService>()), Does.Contain("take the scripts out of the points").And.Not.Contain("add no second cast"));
    }

    [TestCase(true, "the script of the entry runs for it, too")]
    [TestCase(false, "leave out of the draft what only it does")]
    public void OnSomeCoresBothScriptsRun(bool runsBoth, string expected) =>
        Assert.That(new OtherScripts(new HashSet<uint> { 7 }, []) { RunsBoth = runsBoth }.Describe(3, Substitute.For<IDbcSpellService>()), Does.EndWith(expected));

    [Test]
    public void SaysThatTheScriptOfTheEntryDoesNotRun()
    {
        Assert.That(new OtherScripts(new HashSet<uint> { 7 }, []).Describe(3, Substitute.For<IDbcSpellService>()), Does.StartWith("1 of the 3 spawns has a script of its own (7)"));
        Assert.That(OtherScripts.None.Describe(3, Substitute.For<IDbcSpellService>()), Is.Null);
    }
}
