using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using NUnit.Framework;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction;

namespace WDE.PacketViewer.Test.Mcp;

/// <summary>What the serializer refuses (e.g. a required property which is ignored) is only seen when a tool answers.</summary>
public class ToolJsonTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    // (only then the types are checked)
    [OneTimeSetUp]
    public void Lock() => Options.MakeReadOnly();

    private static IEnumerable<Type> Tools => typeof(SniffCandidate).Assembly.GetTypes().Where(t => t is { IsAbstract: false } && t.IsAssignableTo(typeof(IMcpTool)));

    [TestCaseSource(nameof(Tools))]
    public void TheInputAndTheOutputCanBeWritten(Type tool)
    {
        var toolBase = tool;
        while (!toolBase.IsGenericType || toolBase.GetGenericTypeDefinition() != typeof(McpTool<,>))
            toolBase = toolBase.BaseType!;
        var seen = new HashSet<Type>();
        foreach (var type in toolBase.GetGenericArguments())
            Check(type, seen);
    }

    private static void Check(Type type, HashSet<Type> seen)
    {
        if (!seen.Add(type))
            return;
        var info = Options.GetTypeInfo(type);
        if (info.ElementType is { } element)
            Check(element, seen);
        foreach (var property in info.Properties)
            Check(property.PropertyType, seen);
    }
}
