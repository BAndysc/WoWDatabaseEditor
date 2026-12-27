using System.Collections.Generic;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Where a step of a scene is written: the row of a dbscript, or the event of a SmartScript with its action, from 0.</summary>
public readonly record struct ScriptRow(string Script, int Row, int? Action = null);

/// <summary>One step of a script, in the terms of a scene of a sniff.</summary>
public sealed record ScriptedStep
{
    public required ScriptRow Place { get; init; }
    public required SceneStepKind Kind { get; init; }
    public required uint Entry { get; init; }
    /// <summary>Milliseconds from the start of the script.</summary>
    public required TimeRange Time { get; init; }
    /// <summary>One of them is used: spells, emotes...</summary>
    public IReadOnlyList<uint> Ids { get; init; } = [];
    /// <summary>One of them is said.</summary>
    public IReadOnlyList<string> Texts { get; init; } = [];
    public ScenePosition? Position { get; init; }
    /// <summary>null = the script does not tell it, e.g. it looks at somebody.</summary>
    public float? Orientation { get; init; }
    /// <summary>null = as it moved before.</summary>
    public bool? Runs { get; init; }
    /// <summary>It is done only sometimes: under a condition or with a chance.</summary>
    public bool IsOptional { get; init; }
}

public readonly record struct ScenePosition(float X, float Y, float Z)
{
    public static ScenePosition? Of(float[]? position) => position is { Length: >= 3 } p ? new ScenePosition(p[0], p[1], p[2]) : null;

    public float DistanceTo(ScenePosition other) => System.Numerics.Vector3.Distance(new(X, Y, Z), new(other.X, other.Y, other.Z));

    public override string ToString() => $"{X:0.##} {Y:0.##} {Z:0.##}";
}

/// <summary>A script with everything it starts, as one line of time.</summary>
public sealed class ScriptedScene
{
    public required string Name { get; init; }
    public required ScriptOrigin Origin { get; init; }
    public List<ScriptedStep> Steps { get; } = new();
    /// <summary>What could not be followed or compared.</summary>
    public HashSet<string> Notes { get; } = new();
}
