using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Processing.Processors.Paths;

namespace WDE.PacketViewer.Mcp.SniffEvents;

public sealed class SniffPathsInput
{
    [Description("Index of the packet viewer document (packet_documents)")]
    public int DocumentIndex { get; init; }
    [Description("Guid of the creature (sniff_objects) its last hex digits (e.g. 3D397F) when they identify one object, or the short form of the compact lines (27741#3D397F)")]
    public required string Guid { get; init; }
    [Description("Optional: also export the paths as SQL in this format (exporter id, see the error for the list), e.g. for the core's waypoint table")]
    public string? ExportFormat { get; init; }
    [Description("First path number used by the SQL export (default 1)")]
    public int BasePathNumber { get; init; } = 1;
    [Description("Narrows a short guid to the object of this entry")]
    public uint? Entry { get; init; }
    [Description("With exportFormat: also execute the exported SQL - recorded in the active editor session as the editors' items (the waypoint path tables), like the 3D waypoint editor's save. Preview first (false).")]
    public bool Execute { get; init; }
}

public sealed class SniffPathDto
{
    public int FirstPacket { get; init; }
    public uint DurationMs { get; init; }
    public bool FirstAfterSpawn { get; init; }
    public bool DespawnsAfterPath { get; init; }
    [Description("Where it stood before the first point")]
    public required float[] From { get; init; }
    [Description("Points in order; wait = ms the creature stood still before moving on from the previous point")]
    public required List<SniffPathPoint> Points { get; init; }
}

public sealed class SniffPathPoint
{
    public required float[] Position { get; init; }
    public uint? WaitMs { get; init; }
    public float? Orientation { get; init; }
    [Description("Yards per second on the way to this point and the next ones, only at the first point of each move packet")]
    public float? Speed { get; init; }
}

public sealed class SniffPathsOutput
{
    [Description("How much its moves look like wandering, from 0 to 1. Only clearly more than a half means random movement: fixed paths with many bends have some of it, too")]
    public float RandomMovementRatio { get; init; }
    public required List<SniffPathDto> Paths { get; init; }
    public string? Sql { get; init; }
    public bool Executed { get; init; }
    public List<string>? SessionWarnings { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SniffPathsTool : McpTool<SniffPathsInput, SniffPathsOutput>
{
    private readonly IDocumentManager documentManager;
    private readonly SniffEventIndexService index;
    private readonly IEnumerable<ISniffWaypointsExporter> exporters;
    private readonly Lazy<IMySqlExecutor> executor;
    private readonly Lazy<IMcpWriteRecorder> writeRecorder;

    public SniffPathsTool(IDocumentManager documentManager, SniffEventIndexService index, IEnumerable<ISniffWaypointsExporter> exporters,
        Lazy<IMySqlExecutor> executor, Lazy<IMcpWriteRecorder> writeRecorder)
    {
        this.documentManager = documentManager;
        this.index = index;
        this.exporters = exporters;
        this.executor = executor;
        this.writeRecorder = writeRecorder;
    }

    public override string Name => "sniff_paths";
    public override string Description => "Returns the movement paths of one creature in an open sniff (points, waits, durations, " +
        "whether it moved randomly) and optionally exports them as SQL for a waypoint table (the same exporters as the 'Creature waypoints dump') - with " +
        "execute=true the export is written to the database and recorded in the editor session.";

    protected override async Task<SniffPathsOutput> Execute(SniffPathsInput input, CancellationToken token)
    {
        var collector = await SniffQueryHelpers.Load(documentManager, index, input.DocumentIndex, token);
        var wantedGuid = SniffQueryHelpers.ResolveGuid(collector, input.Guid, input.Entry);
        var guid = collector.Waypoints.State.Keys.FirstOrDefault(g => string.Equals(Utils.GuidExtensions.ToHexString(ref g), wantedGuid, StringComparison.OrdinalIgnoreCase));
        if (!collector.Waypoints.State.TryGetValue(guid, out var state))
            throw new McpToolException($"No movement of {input.Guid} in this sniff");

        var paths = state.Paths.Select(p => new SniffPathDto
        {
            FirstPacket = p.FirstPacketNumber,
            DurationMs = p.TotalMoveTime,
            FirstAfterSpawn = p.IsFirstPathAfterSpawn,
            DespawnsAfterPath = p.DestroysAfterPath,
            From = p.Segments is [var first, ..] ? [first.InitialNpcPosition.X, first.InitialNpcPosition.Y, first.InitialNpcPosition.Z] : [],
            Points = p.Segments.SelectMany(s => s.Waypoints.Select((w, i) => new SniffPathPoint
            {
                Position = new[] { w.X, w.Y, w.Z },
                WaitMs = i == 0 && s.Wait.HasValue ? (uint)s.Wait.Value.TotalMilliseconds : null,
                Orientation = i == s.Waypoints.Count - 1 ? s.FinalOrientation : null,
                Speed = i == 0 && s.MoveTime > 0 ? MathF.Round(s.FinalLength() / s.MoveTime * 1000, 2) : null
            })).ToList()
        }).ToList();

        string? sql = null;
        if (input.ExportFormat != null)
        {
            var exporter = exporters.FirstOrDefault(e => string.Equals(e.Id, input.ExportFormat, StringComparison.OrdinalIgnoreCase));
            if (exporter == null)
                throw new McpToolException($"Unknown export format '{input.ExportFormat}'. Formats: {string.Join(", ", exporters.Select(e => $"{e.Id} ({e.Name})"))}");
            var sb = new StringBuilder();
            await exporter.Export(sb, input.BasePathNumber, guid, state, collector.RandomMovement.RandomMovementPacketRatio(guid));
            sql = sb.ToString();
        }

        IReadOnlyList<string>? sessionWarnings = null;
        if (input.Execute)
        {
            if (sql == null)
                throw new McpToolException("execute needs exportFormat (the waypoint table format to write)");
            var query = WDE.SqlQueryGenerator.Queries.Raw(DataDatabaseType.World, sql);
            try
            {
                sessionWarnings = await writeRecorder.Value.ExecuteAndRecord($"sniff path of {wantedGuid} ({input.ExportFormat})", query,
                    () => executor.Value.ExecuteSql(query));
            }
            catch (IMySqlExecutor.DatabaseExecutorException e)
            {
                throw new McpToolException("Executing the path SQL failed: " + (e.InnerException?.Message ?? e.Message));
            }
        }

        return new SniffPathsOutput
        {
            RandomMovementRatio = collector.RandomMovement.RandomMovementPacketRatio(guid),
            Paths = paths,
            Sql = sql,
            Executed = input.Execute,
            SessionWarnings = sessionWarnings is { Count: > 0 } ? sessionWarnings.ToList() : null
        };
    }
}
