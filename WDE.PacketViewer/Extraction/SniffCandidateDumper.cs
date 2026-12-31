using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.DBC;
using WDE.Common.Types;
using WDE.Module.Attributes;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing;
using WDE.PacketViewer.Processing.ProcessorProviders;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Processing.Processors.Utils;

namespace WDE.PacketViewer.Extraction;

/// <summary>The candidates of one kind as an SQL document, the uncertain ones commented out.</summary>
[AutoRegister]
public class SniffCandidateDumper : SniffEventCollector, IPacketTextDumper
{
    private readonly SniffExtractionService service;

    public string Kind { get; set; } = "";

    public SniffCandidateDumper(SniffExtractionService service, IWaypointProcessor waypointProcessor, IChatEmoteSoundProcessor chatProcessor,
        IRandomMovementDetector randomMovementDetector, IDespawnDetector despawnDetector, ISpellCastProcessor spellCastProcessor,
        IAuraSlotTracker auraSlotTracker, IUpdateObjectFollower updateObjectFollower, IPlayerGuidFollower playerGuidFollower, IUnitPositionFollower positionFollower,
        IMapAreaStore maps)
        : base(waypointProcessor, chatProcessor, randomMovementDetector, despawnDetector, spellCastProcessor, auraSlotTracker, updateObjectFollower, playerGuidFollower,
            positionFollower, maps)
    {
        this.service = service;
    }

    public async Task<string> Generate()
    {
        var candidates = await service.Extract(new SniffEventCollector[] { this }, new[] { Kind }, null, false, CancellationToken.None);
        var sb = new StringBuilder();
        foreach (var candidate in candidates.OrderByDescending(c => c.Confidence).ThenBy(c => c.Entry))
        {
            sb.AppendLine($"-- {OneLine(candidate.Title)} [{candidate.Confidence}]");
            foreach (var note in candidate.Notes)
                sb.AppendLine($"--   {OneLine(note)}");
            if (candidate.CreateQuery != null && await candidate.CreateQuery(false) is { } query)
            {
                if (candidate.Confidence == Movement.ExtractionConfidence.Low)
                    foreach (var line in query.QueryString.Split('\n'))
                        sb.AppendLine("-- " + line.TrimEnd());
                else
                    sb.AppendLine(query.QueryString);
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static string OneLine(string text) => text.Replace('\r', ' ').Replace('\n', ' ');
}

public abstract class SniffCandidateDumperProvider : ITextPacketDumperProvider
{
    private readonly Func<SniffCandidateDumper> creator;

    protected SniffCandidateDumperProvider(Func<SniffCandidateDumper> creator)
    {
        this.creator = creator;
    }

    protected abstract string Kind { get; }
    public abstract string Name { get; }
    public abstract string Description { get; }
    public string Extension => "sql";
    public abstract ImageUri? Image { get; }

    public Task<IPacketTextDumper> CreateDumper(IParsingSettings settings)
    {
        var dumper = creator();
        dumper.Kind = Kind;
        return Task.FromResult<IPacketTextDumper>(dumper);
    }
}

[AutoRegister]
public class PatrolPathsDumperProvider : SniffCandidateDumperProvider
{
    public PatrolPathsDumperProvider(Func<SniffCandidateDumper> creator) : base(creator) { }
    protected override string Kind => Extractors.PatrolExtractor.KindName;
    public override string Name => "Patrol paths (missing)";
    public override string Description => "Finds the paths of patrolling creatures (loops, back and forth) and attaches them to spawns which have none";
    public override ImageUri? Image { get; } = new ImageUri("Icons/document_waypoints_big.png");
}

[AutoRegister]
public class CreatureAddonDumperProvider : SniffCandidateDumperProvider
{
    public CreatureAddonDumperProvider(Func<SniffCandidateDumper> creator) : base(creator) { }
    protected override string Kind => "addon";
    public override string Name => "Creature addon (diff)";
    public override string Description => "Emote states, stand states, mounts and permanent auras missing in creature_addon and creature_template_addon";
    public override ImageUri? Image { get; } = new ImageUri("Icons/document_creature_template_big.png");
}

[AutoRegister]
public class VisibilityDistanceDumperProvider : SniffCandidateDumperProvider
{
    public VisibilityDistanceDumperProvider(Func<SniffCandidateDumper> creator) : base(creator) { }
    protected override string Kind => "visibility";
    public override string Name => "Visibility distance (diff)";
    public override string Description => "Creatures which were seen from further away than their visibility distance in the database lets them be seen";
    public override ImageUri? Image { get; } = new ImageUri("Icons/document_creature_template_big.png");
}
