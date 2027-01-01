using System.Text.RegularExpressions;
using NUnit.Framework;
using WDE.PacketViewer.Mcp;

namespace WDE.PacketViewer.Test.Mcp;

public class PacketGetToolTests
{
    private const string Packet = "ServerToClient: SMSG_SPELL_GO Number: 5\r\nCaster GUID: 0x1\r\nSpell ID: 7\r\n(Cast) (Target) Unit: 0x2";

    [TestCase("spell id|target", "ServerToClient: SMSG_SPELL_GO Number: 5\nSpell ID: 7\n(Cast) (Target) Unit: 0x2")]
    [TestCase("nothing", "ServerToClient: SMSG_SPELL_GO Number: 5", Description = "the first line tells which packet it is")]
    public void OnlyTheLinesAskedForStay(string lines, string text) => Assert.That(PacketGetTool.MatchingLines(Packet, new Regex(lines, RegexOptions.IgnoreCase)), Is.EqualTo(text));
}
