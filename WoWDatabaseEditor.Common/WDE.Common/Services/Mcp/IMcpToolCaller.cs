using System.Threading;
using System.Threading.Tasks;
using WDE.Module.Attributes;

namespace WDE.Common.Services.Mcp;

/// <summary>
/// Calls a tool from the editor itself, the same way an MCP client does. For features which already have the input of a
/// tool in their hands (a draft of a script), without a reference to the module with the editor.
/// </summary>
[UniqueProvider]
public interface IMcpToolCaller
{
    /// <summary>False when the tool doesn't exist or doesn't apply to the current core.</summary>
    bool Has(string tool);

    /// <param name="tool">name of the tool</param>
    /// <param name="arguments">an object which serializes to the input of the tool</param>
    /// <param name="token">cancels the call</param>
    /// <returns>the text answer, JSON for most tools</returns>
    /// <exception cref="McpToolException">the tool refused or failed</exception>
    Task<string> Call(string tool, object arguments, CancellationToken token = default);
}

[FallbackAutoRegister]
public class NoMcpToolCaller : IMcpToolCaller
{
    public bool Has(string tool) => false;

    public Task<string> Call(string tool, object arguments, CancellationToken token = default) => throw new McpToolException($"There is no tool {tool}");
}
