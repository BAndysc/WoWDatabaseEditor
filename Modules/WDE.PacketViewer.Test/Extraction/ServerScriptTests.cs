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
}
