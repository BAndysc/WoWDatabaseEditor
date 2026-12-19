using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using WDE.Common.Services.Mcp;

namespace WDE.Mcp.Services;

/// <summary>
/// Rejects unknown properties at every level of a tool's arguments (System.Text.Json drops them silently: a guessed
/// "value1" in a condition was ignored and the call "succeeded" writing zeros). The exception: a name a tool of the
/// same family returns (smart_script_get for smart_script_update). The *_get -> modify -> *_update round trip passes
/// the get output back with its output-only fields ("line", "readable", "targetLabel"...); those are ignored.
/// </summary>
internal sealed class McpArgumentValidator
{
    // tool family ("smart_script" of smart_script_update) -> property names its tools return
    private readonly Dictionary<string, HashSet<string>> familyOutputNames = new();
    private static readonly HashSet<string> NoNames = new();

    public McpArgumentValidator(IEnumerable<IMcpTool> tools)
    {
        foreach (var tool in tools)
        {
            for (var type = tool.GetType(); type != null; type = type.BaseType)
            {
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(McpTool<,>))
                {
                    var family = Family(tool.Name);
                    if (!familyOutputNames.TryGetValue(family, out var names))
                        familyOutputNames[family] = names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    CollectNames(type.GetGenericArguments()[1], names, new HashSet<Type>());
                    break;
                }
            }
        }
    }

    private static string Family(string toolName)
    {
        var index = toolName.LastIndexOf('_');
        return index > 0 ? toolName[..index] : toolName;
    }

    /// <summary>Validates one argument of the tool (throws JsonException naming the unknown property).</summary>
    public void Validate(string toolName, JsonNode? node, Type type, string path)
    {
        Validate(node, type, path, familyOutputNames.TryGetValue(Family(toolName), out var names) ? names : NoNames);
    }

    private static void Validate(JsonNode? node, Type type, string path, HashSet<string> outputNames)
    {
        if (node == null)
            return;
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (IsOpaque(type))
            return;

        if (node is JsonArray array)
        {
            var elementType = ElementType(type);
            if (elementType == null)
                return;
            for (int i = 0; i < array.Count; ++i)
                Validate(array[i], elementType, $"{path}[{i}]", outputNames);
            return;
        }

        if (node is not JsonObject obj)
            return;

        if (DictionaryValueType(type) is { } valueType)
        {
            foreach (var (key, value) in obj)
                Validate(value, valueType, Join(path, key), outputNames);
            return;
        }

        if (!type.IsClass || type.IsAbstract)
            return;
        var properties = Properties(type);
        if (properties == null) // [JsonExtensionData]: takes anything
            return;

        foreach (var (key, value) in obj)
        {
            if (properties.TryGetValue(key, out var property))
                Validate(value, property.PropertyType, Join(path, key), outputNames);
            else if (!outputNames.Contains(key))
                throw new JsonException($"unknown property '{key}'" + (path.Length > 0 ? $" in '{path}'" : "") +
                                        $". Properties there: {string.Join(", ", properties.Keys)}");
        }
    }

    private static string Join(string path, string key) => path.Length == 0 ? key : $"{path}.{key}";

    private static bool IsOpaque(Type type) =>
        type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(object) ||
        type == typeof(JsonElement) || typeof(JsonNode).IsAssignableFrom(type) || type.IsInterface && ElementType(type) == null && DictionaryValueType(type) == null;

    private static Type? ElementType(Type type)
    {
        if (type.IsArray)
            return type.GetElementType();
        if (type == typeof(string) || DictionaryValueType(type) != null)
            return null;
        var enumerable = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
            ? type
            : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        return enumerable?.GetGenericArguments()[0];
    }

    private static Type? DictionaryValueType(Type type)
    {
        foreach (var candidate in type.GetInterfaces().Append(type))
        {
            if (!candidate.IsGenericType)
                continue;
            var definition = candidate.GetGenericTypeDefinition();
            if ((definition == typeof(IDictionary<,>) || definition == typeof(IReadOnlyDictionary<,>)) &&
                candidate.GetGenericArguments()[0] == typeof(string))
                return candidate.GetGenericArguments()[1];
        }
        return null;
    }

    // json name -> property; null when the type takes any property
    private static Dictionary<string, PropertyInfo>? Properties(Type type)
    {
        var result = new Dictionary<string, PropertyInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetCustomAttribute<JsonExtensionDataAttribute>() != null)
                return null;
            if (property.GetCustomAttribute<JsonIgnoreAttribute>() is { Condition: JsonIgnoreCondition.Always })
                continue;
            if (property.GetIndexParameters().Length > 0)
                continue;
            var name = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
                       ?? JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            result[name] = property;
        }
        return result;
    }

    private static void CollectNames(Type type, HashSet<string> outputNames, HashSet<Type> visited)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (IsOpaque(type) || !visited.Add(type))
            return;
        if (ElementType(type) is { } element)
        {
            CollectNames(element, outputNames, visited);
            return;
        }
        if (DictionaryValueType(type) is { } value)
        {
            CollectNames(value, outputNames, visited);
            return;
        }
        if (!type.IsClass && !(type.IsValueType && !type.IsPrimitive))
            return;
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0)
                continue;
            outputNames.Add(property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
                            ?? JsonNamingPolicy.CamelCase.ConvertName(property.Name));
            CollectNames(property.PropertyType, outputNames, visited);
        }
    }
}
