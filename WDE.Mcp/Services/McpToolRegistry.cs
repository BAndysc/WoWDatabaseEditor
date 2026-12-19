using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Protocol;
using WDE.Common.Services.Mcp;
using WDE.Common.Tasks;
using WDE.Module.Attributes;

namespace WDE.Mcp.Services;

[UniqueProvider]
public interface IMcpToolRegistry
{
    IReadOnlyList<Tool> ListTools();
    Task<CallToolResult> CallTool(string name, IDictionary<string, JsonElement>? arguments, CancellationToken token);
    int ToolCount { get; }
}

[AutoRegister]
[SingleInstance]
public class McpToolRegistry : IMcpToolRegistry
{
    private readonly IMainThread mainThread;
    private readonly Lazy<Dictionary<string, (IMcpTool tool, Tool descriptor)>> tools;
    private readonly Lazy<McpArgumentValidator> argumentValidator;

    public McpToolRegistry(IEnumerable<IMcpTool> allTools, IMainThread mainThread)
    {
        this.mainThread = mainThread;
        tools = new Lazy<Dictionary<string, (IMcpTool, Tool)>>(() => BuildCatalog(allTools));
        argumentValidator = new Lazy<McpArgumentValidator>(() => new McpArgumentValidator(tools.Value.Values.Select(t => t.tool)));
    }

    private static Dictionary<string, (IMcpTool, Tool)> BuildCatalog(IEnumerable<IMcpTool> allTools)
    {
        var catalog = new Dictionary<string, (IMcpTool, Tool)>();
        foreach (var tool in allTools)
        {
            try
            {
                if (!tool.IsAvailable)
                    continue;
                if (catalog.ContainsKey(tool.Name))
                {
                    Console.WriteLine($"[MCP] Duplicate tool name '{tool.Name}' ({tool.GetType()}), skipping");
                    continue;
                }

                var schema = AIJsonUtilities.CreateJsonSchema(tool.InputType, serializerOptions: McpToolSerialization.Options);
                var descriptor = new Tool
                {
                    Name = tool.Name,
                    Description = tool.Description,
                    InputSchema = schema,
                    Annotations = new ToolAnnotations
                    {
                        ReadOnlyHint = !tool.Mutating
                    }
                };
                catalog[tool.Name] = (tool, descriptor);
            }
            catch (Exception e)
            {
                Console.WriteLine($"[MCP] Failed to register tool {tool.GetType()}: {e}");
            }
        }
        return catalog;
    }

    public int ToolCount => tools.Value.Count;

    public IReadOnlyList<Tool> ListTools() => tools.Value.Values.Select(x => x.descriptor).ToList();

    public async Task<CallToolResult> CallTool(string name, IDictionary<string, JsonElement>? arguments, CancellationToken token)
    {
        if (!tools.Value.TryGetValue(name, out var entry))
            return Error($"Unknown tool: {name}");

        object input;
        try
        {
            input = BindInput(entry.tool, arguments);
        }
        catch (JsonException e)
        {
            return Error($"Invalid arguments: {DescribeBindingError(e)}");
        }

        try
        {
            var result = entry.tool.ThreadMode == McpToolThreadMode.Background
                ? await entry.tool.Execute(input, token)
                : await mainThread.Schedule(() => entry.tool.Execute(input, token));

            var text = result switch
            {
                null => "(no result)",
                string s => s,
                _ => JsonSerializer.Serialize(result, result.GetType(), McpToolSerialization.Options)
            };
            return new CallToolResult
            {
                Content = new List<ContentBlock> { new TextContentBlock { Text = text } }
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (McpToolException e)
        {
            return Error(e.Message);
        }
        catch (Exception e)
        {
            Console.WriteLine($"[MCP] Tool '{name}' failed: {e}");
            // "One or more errors occurred. (the real message)" from a Task.Wait/Result: report the real one
            var inner = e is AggregateException aggregate ? aggregate.Flatten().InnerExceptions.FirstOrDefault() ?? e : e;
            if (inner is McpToolException toolException)
                return Error(toolException.Message);
            return Error($"Tool failed: {inner.Message}");
        }
    }

    private object BindInput(IMcpTool tool, IDictionary<string, JsonElement>? arguments)
    {
        var inputType = tool.InputType;
        var jsonObject = new JsonObject();
        if (arguments != null)
        {
            // an unknown argument (a guessed "limit") was silently dropped - the caller then trusted it was applied
            var known = inputType.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                .Where(p => p.CanWrite)
                .Select(p => McpToolSerialization.Options.PropertyNamingPolicy?.ConvertName(p.Name) ?? p.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var key in arguments.Keys)
            {
                if (!known.Contains(key))
                    throw new JsonException(known.Count == 0
                        ? $"unknown argument '{key}': this tool takes no arguments"
                        : $"unknown argument '{key}'. Arguments of this tool: {string.Join(", ", known.OrderBy(k => k))}");
            }
            foreach (var (key, value) in arguments)
                jsonObject[key] = JsonNode.Parse(value.GetRawText());
        }

        // nested levels (the top level is checked above, strictly)
        foreach (var (key, value) in jsonObject)
        {
            var property = inputType.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                .FirstOrDefault(p => string.Equals(McpToolSerialization.Options.PropertyNamingPolicy?.ConvertName(p.Name) ?? p.Name, key, StringComparison.OrdinalIgnoreCase));
            if (property != null)
                argumentValidator.Value.Validate(tool.Name, value, property.PropertyType, key);
        }

        return JsonSerializer.Deserialize(jsonObject, inputType, McpToolSerialization.Options)
               ?? throw new JsonException("Arguments deserialized to null");
    }

    // "The JSON value could not be converted to System.UInt32. Path: $.conditionId | LineNumber: ..." and "JSON
    // deserialization for type 'WDE...Input' was missing required properties including: 'x'" -> plain words
    private static string DescribeBindingError(JsonException e)
    {
        var message = e.Message;
        var missing = System.Text.RegularExpressions.Regex.Match(message, "missing required properties including: (.+?)\\.?$");
        if (missing.Success)
            return $"missing required argument(s): {missing.Groups[1].Value}";
        if (e.Path is { Length: > 2 } path && message.Contains("could not be converted to"))
        {
            var typeName = System.Text.RegularExpressions.Regex.Match(message, "converted to ([\\w.`\\[\\]]+)").Groups[1].Value.TrimEnd('.');
            var expected = typeName switch
            {
                "System.UInt32" or "System.UInt64" or "System.UInt16" or "System.Byte" => "a non-negative integer",
                "System.Int32" or "System.Int64" or "System.Int16" or "System.SByte" => "an integer",
                "System.Single" or "System.Double" or "System.Decimal" => "a number",
                "System.Boolean" => "true or false",
                "System.String" => "a string",
                _ when typeName.Contains("Nullable`1[[System.UInt") => "a non-negative integer",
                _ when typeName.Contains("Nullable`1[[System.Int") => "an integer",
                _ when typeName.Contains("Nullable`1[[System.Boolean") => "true or false",
                _ when typeName.StartsWith("System.Collections.") || typeName.EndsWith("[]") => "an array",
                _ when !typeName.StartsWith("System.") => DescribeObject(typeName),
                _ => null
            };
            var argument = path.StartsWith("$.") ? path[2..] : path;
            if (expected != null)
                return $"argument '{argument}' must be {expected}";
            return $"argument '{argument}' has a wrong value or type";
        }
        return message;
    }

    // "has a wrong value or type" for a number where the schema wants {index, name, value}: name the fields
    private static string DescribeObject(string typeName)
    {
        var type = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType(typeName, false))
            .FirstOrDefault(t => t != null);
        var fields = type?.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => p.CanWrite)
            .Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name))
            .ToList();
        return fields is { Count: > 0 } ? $"an object {{{string.Join(", ", fields)}}} (see the tool's input schema)" : "an object (see the tool's input schema)";
    }

    private static CallToolResult Error(string message)
    {
        return new CallToolResult
        {
            IsError = true,
            Content = new List<ContentBlock> { new TextContentBlock { Text = message } }
        };
    }
}
