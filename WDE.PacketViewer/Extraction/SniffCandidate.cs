using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Movement;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction;

/// <summary>One change of the world database a sniff suggests. The user (or an agent) decides which ones to apply.</summary>
public sealed class SniffCandidate
{
    /// <summary>The same for the same finding in every run, so a candidate can be reviewed first and applied later.</summary>
    public required string Id { get; init; }
    public required string Kind { get; init; }
    public required string Title { get; init; }
    /// <summary>The beginning of the title: what it is about. Only needed when it isn't a creature or an object.</summary>
    public string? Subject { get; init; }
    public required ExtractionConfidence Confidence { get; set; }
    public uint? Entry { get; init; }
    /// <summary>The quest which it is of, null = none</summary>
    public uint? Quest { get; init; }
    /// <summary>It is about a spawn of an object, not of a creature.</summary>
    public bool IsGameObject { get; init; }
    public uint? DatabaseGuid { get; init; }
    /// <summary>More of them tell nobody more.</summary>
    public const int MaxGuids = 20, MaxPackets = 5;
    public List<string> SniffGuids { get; init; } = new();
    public List<int> Packets { get; init; } = new();
    /// <summary>The end of the note about a script which is there already.</summary>
    public const string MergeHint = "the draft would replace the whole script, sniff_creature_draft merges them";

    /// <summary>Why, and what to check.</summary>
    public List<string> Notes { get; init; } = new();
    /// <summary>What it changes, in words. Empty = the title tells it.</summary>
    public IReadOnlyList<string> Summary { get; init; } = [];
    /// <summary>What was seen, in numbers.</summary>
    public object? Details { get; init; }
    /// <summary>Makes the SQL for the current core. Null = nothing to write, only a finding. The argument is true when the
    /// query is going to be executed: only then ids of the user's range are taken.</summary>
    public Func<bool, Task<IQuery?>>? CreateQuery { get; init; }
    /// <summary>Scripts to review and to finish, for the script tools of the core.</summary>
    public IReadOnlyList<SniffScriptDraft> Drafts { get; set; } = Array.Empty<SniffScriptDraft>();
    /// <summary>The drafts have the events of the scripts which are there: they replace them.</summary>
    public bool HasWholeScripts { get; init; }
    /// <summary>The query doesn't write the drafts: they need the rows which it adds.</summary>
    public bool NeedsQueryFirst { get; init; }
    /// <summary>The spells of the drafts which hit creatures: what chooses only players would never cast them.</summary>
    public IReadOnlySet<uint> SpellsOnCreatures { get; init; } = ImmutableHashSet<uint>.Empty;
    /// <summary>For a creature without a script: one script which is suggested does all of it.</summary>
    public bool IsSingleDeed { get; init; }
    /// <summary>Only how it looks from afar or stands there: no quest needs it, so it is listed with the creature and not in the stories of quests.</summary>
    public bool IsOnlyOfLooks { get; init; }
    /// <summary>A scene: its drafts (a script per actor) are made when they are asked for.</summary>
    public SniffSceneRange? Scene { get; init; }
    /// <summary>What the 3D view can show and edit before it is saved.</summary>
    public SniffPreview? Preview { get; init; }
}

/// <summary>A finding which has a place in the world.</summary>
public abstract record SniffPreview(int Map)
{
    /// <summary>OfEntry: the path is for the entry, not for the spawn.</summary>
    public sealed record Path(int Map, uint Entry, uint Guid, bool OfEntry, string Comment, IReadOnlyList<UniversalWaypoint> Points,
        MovementType Movement = MovementType.Waypoint, bool IsOneSpline = false) : SniffPreview(Map);
    public sealed record Spawn(int Map, uint Entry, bool IsCreature, Vector3 Position, float Orientation, Quaternion? Rotation, uint? Phase = null) : SniffPreview(Map)
    {
        /// <param name="item">what was seen</param>
        /// <param name="position">of its home</param>
        /// <param name="phases">only a single one is shown</param>
        public static Spawn Of(SniffedObject item, Vector3 position, IReadOnlyList<uint> phases)
        {
            Quaternion? rotation = item.IsGameObject && item.First.Rotation is { } r ? new Quaternion(r[0], r[1], r[2], r[3]) : null;
            return new Spawn(item.Map, item.Entry, !item.IsGameObject, position, item.Facing, rotation, phases.Count == 1 ? phases[0] : null);
        }
    }
}

/// <summary>Opens findings in the editors of the 3D view, where the user can change them before saving.</summary>
[NonUniqueProvider]
public interface ISniffPreviewService
{
    /// <summary>All of them on the same map.</summary>
    Task Show(IReadOnlyList<SniffPreview> previews);
}

/// <param name="Sniff">position in the compared sniffs</param>
/// <param name="FromPacket">the first packet</param>
/// <param name="ToPacket">the last packet</param>
/// <param name="Actors">guids, the main actor is the first</param>
public sealed record SniffSceneRange(int Sniff, int FromPacket, int ToPacket, IReadOnlyList<string> Actors)
{
    /// <summary>When the player did what starts it, null = not known</summary>
    public long? StartedAtMs { get; init; }
    /// <summary>It is played each time when this spell of the player hits the creature, null = something else starts it</summary>
    public uint? StartedBySpell { get; init; }
    /// <summary>It is played each time when a creature of this entry dies next to it, null = something else starts it</summary>
    public uint? StartedByDeathOf { get; init; }
}

public sealed class SniffScriptDraft
{
    /// <summary>The MCP tool which takes it.</summary>
    public required string Tool { get; init; }
    public required object Arguments { get; init; }

    /// <summary>New rows of a table.</summary>
    public static SniffScriptDraft Insert<TRow>(string table, IReadOnlyList<TRow> rows) => new() { Tool = ScriptTools.TableChange, Arguments = new TableInsertDraft<TRow>(table, rows) };

    /// <summary>The decimals of an orientation: more of them are only noise.</summary>
    private const int FacingDecimals = 4;

    /// <summary>The facing and the stay in the row of a point.</summary>
    public static SniffScriptDraft ChangePoint(PathPointColumns columns, IReadOnlyList<long> key, PathPointChange change)
    {
        var values = new Dictionary<string, double>();
        if (change.Facing is { } facing)
            values[columns.Facing] = System.Math.Round((double)facing, FacingDecimals);
        if (change.WaitMs is { } wait)
            values[columns.Wait] = wait;
        return Update(columns.Table, key, values);
    }

    /// <summary>One number in a row.</summary>
    public static SniffScriptDraft Update<TValue>(string table, IReadOnlyList<long> key, string column, TValue value) where TValue : struct =>
        Update(table, key, new Dictionary<string, TValue> { [column] = value });

    /// <summary>Several numbers in a row.</summary>
    public static SniffScriptDraft Update<TValue>(string table, IReadOnlyList<long> key, IReadOnlyDictionary<string, TValue> values) where TValue : struct =>
        new() { Tool = ScriptTools.TableChange, Arguments = new TableUpdateDraft<TValue>(table, key, values) };
}

/// <summary>Finds candidates of one kind. Extractors do not know the cores: SQL comes from the query generators.</summary>
[NonUniqueProvider]
public interface ISniffCandidateExtractor
{
    string Kind { get; }
    string Description { get; }
    Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token);
}
