using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class ServerScriptTests
{
    [TestCase("", false)]
    [TestCase("npc_guard", true)]
    public void OnlyAScriptOfTheServerIsNoted(string scriptName, bool isNoted)
    {
        var template = Substitute.For<ICreatureTemplate>();
        template.ScriptName.Returns(scriptName);
        Assert.That(ServerScript.NoteOf(template) != null, Is.EqualTo(isNoted));
    }

    [Test]
    public void TheNameStaysWhenTheDatabaseHasAScriptToo()
    {
        var template = Substitute.For<ICreatureTemplate>();
        template.ScriptName.Returns("npc_guard");
        Assert.That(ServerScript.NoteOf(template), Does.Contain("clear its ScriptName"));
        Assert.That(ServerScript.NoteOf(template, true), Does.Contain("keep the ScriptName"));
    }

    private const uint Before = 29281, After = 26668, Other = 23954;

    [TestCase(After, "boss_svala", Description = "it keeps the AI of the one it was")]
    [TestCase(Before, "boss_svala")]
    [TestCase(Other, null)]
    public void WhoTurnsIntoAnotherKeepsItsScript(uint entry, string? script)
    {
        var database = Substitute.For<ICachedDatabaseProvider>();
        foreach (var known in new[] { Before, After, Other })
            database.GetCachedCreatureTemplate(known).Returns(new AbstractCreatureTemplate { Entry = known, Name = "Svala", ScriptName = known == Before ? "boss_svala" : "" });
        var sniff = SceneDoubtsTests.NewSniff();
        sniff.Events.Add(new SniffEvent { Type = SniffEventType.EntryChanged, Packet = 7, Id = After, OldValue = Before });
        var scripts = new ServerScripts([sniff], database);
        Assert.That(scripts.NameOf(entry), Is.EqualTo(script));
        Assert.That(scripts.NoteOf(entry), script == null ? Is.Null : Does.Contain(entry == After ? "turns into" : "creature_template.ScriptName"));
    }
}
