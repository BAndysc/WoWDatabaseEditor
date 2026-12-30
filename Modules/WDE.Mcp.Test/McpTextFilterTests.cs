using NUnit.Framework;
using WDE.Common.Services.Mcp;

namespace WDE.Mcp.Test;

public class McpTextFilterTests
{
    [TestCase(null, "Wait", true)]
    [TestCase("", null, true)]
    [TestCase("wait|link", "Wait for previous", true)]
    [TestCase("^wait$", "Wait for previous", false)]
    [TestCase("after (", "After (a while)", true, Description = "no valid regex")]
    [TestCase("wait", null, false)]
    public void ARegexOrAPlainText(string? filter, string? text, bool expected) => Assert.That(McpTextFilter.Of(filter)(text), Is.EqualTo(expected));
}
