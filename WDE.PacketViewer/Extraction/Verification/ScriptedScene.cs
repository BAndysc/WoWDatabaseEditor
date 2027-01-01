using System;
using System.Collections.Generic;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Where a step of a scene is written: the row of a dbscript, or the event of a SmartScript with its action, from 0.</summary>
public readonly record struct ScriptRow(string Script, int Row, int? Action = null);

public enum LostReason
{
    None,
    /// <summary>The script needs a creature which is gone by then.</summary>
    SourceIsGone,
    /// <summary>The script ends before.</summary>
    Terminated,
    /// <summary>It is under a condition which does not exist: the server skips it.</summary>
    NoCondition,
    /// <summary>It is for a player, and neither the source nor the target is one: the server skips it.</summary>
    NoPlayer,
    /// <summary>The database has no spawn with the guid of the buddy.</summary>
    NoSuchSpawn,
    /// <summary>Its timed list goes on only in a fight.</summary>
    OnlyInFight,
    /// <summary>The credit is for who fought the creature, and nobody did.</summary>
    NoFighter,
    /// <summary>The creature runs a timed list already, the second one is refused.</summary>
    ListIsRefused
}

public enum TurnTo
{
    Home,
    Player
}

/// <summary>A creature which a script summons, itself or with a spell.</summary>
/// <param name="Entry">of the creature</param>
/// <param name="Time">from the start of the script</param>
/// <param name="StaysMs">null = until something else despawns it</param>
public readonly record struct ScriptedSummon(uint Entry, TimeRange Time, int? StaysMs)
{
    public long LeavesAt => StaysMs is { } stays ? (long)Time.Max + stays : long.MaxValue;
}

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
    /// <summary>What it holds from now on, null = the script does not tell the items.</summary>
    public EquipmentItems? Equipment { get; init; }
    /// <summary>One of them is said.</summary>
    public IReadOnlyList<string> Texts { get; init; } = [];
    /// <summary>The server plays one of them with the line, empty = none. null = the script does not tell it.</summary>
    public IReadOnlyList<uint>? LineEmotes { get; init; }
    /// <summary>How the line is said, null = the script does not tell it.</summary>
    public CreatureTextType? LineType { get; init; }
    public ScenePosition? Position { get; init; }
    /// <summary>Of a move without a place: to where it looks, or up.</summary>
    public RelativeMove? Relative { get; init; }
    /// <summary>Of a move without a place: to where the player stands.</summary>
    public bool ToPlayer { get; init; }
    /// <summary>Of a move or a turn: to the closest thing of an entry. null = it is none.</summary>
    public SpellTargetEntry? Goal { get; init; }
    /// <summary>Of a move: back to the place of the creature.</summary>
    public bool ToHome { get; init; }
    /// <summary>A walk on a path without a stop, from where it was: the sniff can have it in several moves.</summary>
    public IReadOnlyList<ScenePosition>? Route { get; init; }
    /// <summary>When the walk on the path ends.</summary>
    public TimeRange Arrival { get; init; }
    /// <summary>null = the script does not tell it, e.g. it looks at somebody.</summary>
    public float? Orientation { get; init; }
    /// <summary>The creature on which it casts, to which it speaks or turns. null = the script does not tell it, or it is itself.</summary>
    public uint? TargetEntry { get; init; }
    /// <summary>The creature whose AI does it: it does nothing more when it is dead. null = something else does it.</summary>
    public uint? Runner { get; init; }
    /// <summary>The server skips it while a player controls the <see cref="Runner"/>.</summary>
    public bool StopsUnderControl { get; init; }
    /// <summary>The spell is cast on the caster, or it speaks to itself. null = the script does not tell it.</summary>
    public bool? OnSelf { get; init; }
    /// <summary>The spell is cast on the one who starts the script: a player, or a creature which is not known.</summary>
    public bool OnStarter { get; init; }
    /// <summary>What a turn is to: back to where it looked at its spawn, or to a player.</summary>
    public TurnTo? TurnsTo { get; init; }
    /// <summary>null = as it moved before.</summary>
    public bool? Runs { get; init; }
    /// <summary>It is done only sometimes: under a condition or with a chance.</summary>
    public bool IsOptional { get; init; }
    /// <summary>The timer which does it runs again and again: the step is only the first time.</summary>
    public bool IsRepeated { get; init; }
    /// <summary>Why the server skips it, None = it doesn't.</summary>
    public LostReason Lost { get; init; }
    /// <summary>In yards per second, null = the script does not tell it.</summary>
    public float? Speed { get; init; }
    /// <summary>null = the script does not tell it.</summary>
    public JumpSpeed? Jump { get; init; }
    /// <summary>Not the creature with the script does it, but another one of its entry. null = it has another entry.</summary>
    public bool? IsByAnother { get; init; }
    /// <summary>All creatures of the entry around do it, not one of them.</summary>
    public bool IsOfAll { get; init; }
}

public readonly record struct ScenePosition(float X, float Y, float Z)
{
    public static ScenePosition? Of(float[]? position) => position is { Length: >= 3 } p ? new ScenePosition(p[0], p[1], p[2]) : null;

    public float DistanceTo(ScenePosition other) => System.Numerics.Vector3.Distance(new(X, Y, Z), new(other.X, other.Y, other.Z));

    /// <summary>The place at this part of the way to the other, 1 = the other.</summary>
    public ScenePosition Towards(ScenePosition other, float part) => new(float.Lerp(X, other.X, part), float.Lerp(Y, other.Y, part), float.Lerp(Z, other.Z, part));

    /// <summary>The distance to the closest place of the line.</summary>
    public float DistanceTo(ScenePosition from, ScenePosition to)
    {
        System.Numerics.Vector3 a = new(from.X, from.Y, from.Z), b = new(to.X, to.Y, to.Z), p = new(X, Y, Z);
        var length = System.Numerics.Vector3.DistanceSquared(a, b);
        var part = length == 0 ? 0 : System.Math.Clamp(System.Numerics.Vector3.Dot(p - a, b - a) / length, 0, 1);
        return System.Numerics.Vector3.Distance(p, System.Numerics.Vector3.Lerp(a, b, part));
    }

    public override string ToString() => $"{X:0.##} {Y:0.##} {Z:0.##}";
}

/// <summary>A script looks for another creature: farther away it doesn't find it, and skips what that one had to do.</summary>
public readonly record struct ScriptedSearch(ScriptRow Place, uint From, uint For, int Yards, TimeRange Time);

/// <summary>A part of a script which can't do anything, no matter what the sniff shows.</summary>
public readonly record struct ScriptedFailure(ScriptRow Place, TimeRange Time, string What, string Why);

/// <summary>A script with everything it starts, as one line of time.</summary>
public sealed class ScriptedScene
{
    public required string Name { get; init; }
    public required ScriptOrigin Origin { get; init; }
    /// <summary>null = it is not known, or nothing which a sniff shows.</summary>
    public ScriptedTrigger? Trigger { get; set; }
    /// <summary>The event which starts it, when that is no <see cref="Trigger"/>. null = nothing which can be compared.</summary>
    public ScriptedStart? Start { get; set; }
    /// <summary>The script which starts it, when a sniff doesn't show its event, e.g. a timer. null = not known</summary>
    public string? StartedByScript { get; set; }
    /// <summary>Why nothing ever starts it, null = something can.</summary>
    public string? NeverStarts { get; set; }
    /// <summary>Its start has a chance or a condition: without the scene it can be right, too.</summary>
    public bool StartsSometimes { get; set; }
    public List<ScriptedStep> Steps { get; } = new();
    public List<ScriptedSearch> Searches { get; } = new();
    public List<ScriptedSummon> Summons { get; } = new();
    public List<ScriptedFailure> Failures { get; } = new();
    /// <summary>All ways between the points of paths.</summary>
    public List<EstimatedTravel> Travels { get; } = new();
    /// <summary>What could not be followed or compared.</summary>
    public HashSet<string> Notes { get; } = new();
    /// <summary>It starts something which does not exist, so it can be without any step.</summary>
    public bool IsBroken { get; private set; }

    public void AddMissing(string part)
    {
        IsBroken = true;
        Notes.Add($"The {part} does not exist");
    }

    /// <summary>The name of the scene which the events of a creature play.</summary>
    public static string NameOfCreature(long entryOrGuid) => $"{SmartScriptType.Creature} {entryOrGuid}";
    /// <summary>When every event is a scene of its own.</summary>
    public static string NameOfEvent(long entryOrGuid, int index) => $"{NameOfCreature(entryOrGuid)} event {index}";

    /// <summary>The events of a creature have a timer each. All other scripts are lists: a random wait moves everything after it.</summary>
    public static bool IsList(string script) => !script.StartsWith($"{SmartScriptType.Creature} ", StringComparison.Ordinal);

    /// <summary>What a creature does on its own can happen in the middle of a scene: the lines and the spells of a fight, what it
    /// repeats. The steps have no times.</summary>
    public static ScriptedScene OfCreature(uint entry, ScriptedCreature script)
    {
        var scene = new ScriptedScene { Name = NameOfCreature(entry), Origin = script.Origin };
        void Add(ScriptPlace place, SceneStepKind kind, IReadOnlyList<uint> ids, IReadOnlyList<string> texts) => scene.Steps.Add(new ScriptedStep
        {
            Place = new ScriptRow(place.Part == ScriptPart.Event ? scene.Name : $"Spell list of {entry}", place.Index), Kind = kind, Entry = entry, Time = default, Ids = ids, Texts = texts
        });
        foreach (var line in script.Lines)
            Add(line.Place, SceneStepKind.Talk, [], line.Texts);
        foreach (var cast in script.Casts)
            Add(cast.Place, SceneStepKind.Cast, [cast.Spell], []);
        foreach (var (place, action, _) in script.Ambient)
            switch (action.Kind)
            {
                case AmbientKind.Lines:
                    Add(place, SceneStepKind.Talk, [], [.. action.Line!.Texts]);
                    break;
                case AmbientKind.Emotes:
                    Add(place, SceneStepKind.Emote, action.Emotes, []);
                    break;
                default:
                    Add(place, SceneStepKind.Cast, [action.Spell], []);
                    break;
            }
        return scene;
    }
}
