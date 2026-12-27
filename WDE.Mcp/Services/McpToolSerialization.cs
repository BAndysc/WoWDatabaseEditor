using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace WDE.Mcp.Services;

/// <summary>
/// Serializer options used for tool input model binding and tool output serialization.
/// Camel-cased, case-insensitive, enums as strings — matches what MCP clients send.
/// Unknown argument properties are rejected before binding, see <see cref="McpArgumentValidator"/>.
/// </summary>
public static class McpToolSerialization
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new EnumNameConverter() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Enums as strings. A converter of the options wins over the one an enum asks for with an attribute,
    /// so those enums are left out here.</summary>
    private sealed class EnumNameConverter : JsonConverterFactory
    {
        private readonly JsonStringEnumConverter names = new();

        public override bool CanConvert(Type type) => type.IsEnum && !type.IsDefined(typeof(JsonConverterAttribute), false);

        public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) => names.CreateConverter(type, options);
    }
}
