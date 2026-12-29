using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Verification;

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
}
