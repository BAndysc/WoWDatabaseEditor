using NUnit.Framework;
using WDE.Common.Services.Mcp;

namespace WDE.Mcp.Test;

public class McpErrorsTests
{
    [Test]
    public void AllMistakesAreToldAtOnce()
    {
        var errors = new McpErrors();
        bool isChecked = false;
        errors.Try(() => throw new McpToolException("rows[0]: no such command"));
        errors.Try(() => isChecked = true);
        errors.Try(() => throw new McpToolException("rows[2]: no such parameter"));
        Assert.That(isChecked);
        Assert.That(Assert.Throws<McpToolException>(errors.ThrowIfAny)!.Message, Is.EqualTo("2 mistakes:\n- rows[0]: no such command\n- rows[2]: no such parameter"));
    }

    [Test]
    public void OneMistakeIsAsItIs()
    {
        var errors = new McpErrors();
        errors.ThrowIfAny();
        errors.Try(() => throw new McpToolException("rows[0]: no such command"));
        Assert.That(Assert.Throws<McpToolException>(errors.ThrowIfAny)!.Message, Is.EqualTo("rows[0]: no such command"));
    }
}
