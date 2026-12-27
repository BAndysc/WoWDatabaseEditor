using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WDE.PacketViewer.Extraction.Drafts.Models;

/// <summary>The parameters of an event, an action or a target by their slots. The slots which are not there are 0.
/// It reads numbers and the objects of the script tools {index, value}, and writes numbers.</summary>
[JsonConverter(typeof(ScriptParametersConverter))]
[CollectionBuilder(typeof(ScriptParameters), nameof(Create))]
public readonly struct ScriptParameters : IEnumerable<long>, IEquatable<ScriptParameters>
{
    private readonly long[]? values;

    private ScriptParameters(long[] values) => this.values = values;

    public static ScriptParameters Create(ReadOnlySpan<long> values) => new(values.ToArray());

    public int Count => values?.Length ?? 0;

    public long this[int slot] => values != null && slot < values.Length ? values[slot] : 0;

    public ReadOnlySpan<long> AsSpan() => values;

    /// <summary>The same ones with another value in the slot.</summary>
    public ScriptParameters With(int slot, long value)
    {
        var copy = new long[Math.Max(Count, slot + 1)];
        AsSpan().CopyTo(copy);
        copy[slot] = value;
        return new ScriptParameters(copy);
    }

    /// <summary>Without the empty slots at the end: they say nothing.</summary>
    private ReadOnlySpan<long> Used => AsSpan().TrimEnd(0L);

    public static bool operator ==(ScriptParameters a, ScriptParameters b) => a.Equals(b);
    public static bool operator !=(ScriptParameters a, ScriptParameters b) => !a.Equals(b);
    public bool Equals(ScriptParameters other) => Used.SequenceEqual(other.Used);
    public override bool Equals(object? obj) => obj is ScriptParameters other && Equals(other);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var value in Used)
            hash.Add(value);
        return hash.ToHashCode();
    }

    public IEnumerator<long> GetEnumerator() => (values ?? Enumerable.Empty<long>()).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public class ScriptParametersConverter : JsonConverter<ScriptParameters>
{
    private const string Index = "index", Value = "value";

    public override ScriptParameters Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("The parameters are a list");
        var values = new List<long>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            // without an index it is the next one
            int slot = values.Count;
            long value = 0;
            if (reader.TokenType == JsonTokenType.StartObject)
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    bool isIndex = reader.ValueTextEquals(Index), isValue = reader.ValueTextEquals(Value);
                    reader.Read();
                    if (isIndex)
                        slot = reader.GetInt32();
                    else if (isValue)
                        value = ReadNumber(ref reader);
                    else
                        reader.Skip();
                }
            else
                value = ReadNumber(ref reader);
            if (slot is < 0 or > MaxSlot)
                throw new JsonException($"There is no parameter {slot}");
            while (values.Count <= slot)
                values.Add(0);
            values[slot] = value;
        }
        return ScriptParameters.Create(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(values));
    }

    /// <summary>No script system has that many.</summary>
    private const int MaxSlot = 31;

    private static long ReadNumber(ref Utf8JsonReader reader) => reader.TokenType == JsonTokenType.String ? long.Parse(reader.GetString()!)
        : reader.TryGetInt64(out var value) ? value : (long)reader.GetDouble();

    public override void Write(Utf8JsonWriter writer, ScriptParameters parameters, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        for (int slot = 0; slot < parameters.Count; ++slot)
            WriteOne(writer, slot, parameters[slot]);
        writer.WriteEndArray();
    }

    protected virtual void WriteOne(Utf8JsonWriter writer, int slot, long value) => writer.WriteNumberValue(value);

    /// <summary>For the tools which take only objects.</summary>
    public sealed class Indexed : ScriptParametersConverter
    {
        protected override void WriteOne(Utf8JsonWriter writer, int slot, long value)
        {
            writer.WriteStartObject();
            writer.WriteNumber(Index, slot);
            writer.WriteNumber(Value, value);
            writer.WriteEndObject();
        }
    }
}
