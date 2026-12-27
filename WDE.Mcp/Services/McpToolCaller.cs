using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol.Protocol;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;

namespace WDE.Mcp.Services;

[AutoRegister]
[SingleInstance]
public class McpToolCaller : IMcpToolCaller
{
    private readonly Lazy<IMcpToolRegistry> registry;

    // lazy: the registry needs all tools, and a tool may need a service which calls tools
    public McpToolCaller(Lazy<IMcpToolRegistry> registry)
    {
        this.registry = registry;
    }

    public bool Has(string tool) => registry.Value.ListTools().Any(t => t.Name == tool);

    public async Task<string> Call(string tool, object arguments, CancellationToken token = default)
    {
        var json = JsonSerializer.SerializeToElement(arguments, arguments.GetType(), McpToolSerialization.Options);
        var result = await registry.Value.CallTool(tool, json.EnumerateObject().ToDictionary(p => p.Name, p => p.Value), token);
        var text = result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? "";
        if (result.IsError != true)
            return text;
        throw result.Meta?.ContainsKey(McpToolRegistry.NotFoundMeta) == true ? new McpNotFoundException(text) : new McpToolException(text);
    }
}
