using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Mcp;

public class KnownSceneScriptsTests
{
    private static readonly SniffScriptUse Relay = new(DbScriptTable.Relay, 1), Path = new(DbScriptTable.CreatureMovement, 2), OfAnother = new(DbScriptTable.Relay, 3), Ai = new(null, 4);

    private static IEnumerable<SniffScriptUse> Find(IReadOnlyList<IReadOnlyList<SniffScriptUse>> ofLines, params SniffScriptUse[] ofActors) => KnownSceneScripts.ScriptsOfAllLines(ofLines, ofActors.ToHashSet());

    [Test]
    public void OneScriptSaysAllLines()
    {
        Assert.That(Find([[Relay, Path], [Relay]]), Is.EqualTo(new[] { Relay }), "nobody knows who acts in it");
        Assert.That(Find([[Relay], []], Relay), Is.Empty, "a line is new");
        Assert.That(Find([]), Is.Empty);
    }

    [Test]
    public void ScriptsOfTheActorsSayThemTogether()
    {
        Assert.That(Find([[Relay], [Ai]], Relay, Ai), Is.EquivalentTo(new[] { Relay, Ai }));
        Assert.That(Find([[Relay], [OfAnother]], Relay), Is.Empty, "another creature has the same line");
    }

    [Test]
    public void AScriptOfAnotherCreatureWithTheSameLinesIsNotNamed() => Assert.That(Find([[Path, OfAnother], [Path, OfAnother]], Path), Is.EqualTo(new[] { Path }));
}
