using System.ComponentModel;
using WDE.Common.CoreVersion;
using WDE.Common.Services.Mcp;
using WDE.MapSpawns.Models;
using WDE.Module.Attributes;

namespace WDE.MapSpawns.Mcp;

public sealed class GameViewPhasesInput
{
    [Description("Optional search in the known phases (id or name, case insensitive) - the matches are listed in 'matches'.")]
    public string? Filter { get; set; }
    [Description("Replace the active phases with exactly these ids ([] = no phase active, i.e. only spawns without a phase are shown).")]
    public List<uint>? Set { get; set; }
    [Description("Phase ids to activate (in addition to the active ones).")]
    public List<uint>? Activate { get; set; }
    [Description("Phase ids to deactivate.")]
    public List<uint>? Deactivate { get; set; }
    [Description("Maximum number of matches to list (default 50).")]
    public int Limit { get; set; } = 50;
}

public sealed class GamePhaseDto
{
    public required uint Id { get; init; }
    public required string Name { get; init; }
    public required bool Active { get; init; }
}

public sealed class GameViewPhasesOutput
{
    [Description("PhaseIds (spawns have PhaseId/PhaseGroup columns, ids from Phase.db2) or PhaseMask (spawns have a phaseMask bit mask column)")]
    public required string PhasingType { get; init; }
    public required List<GamePhaseDto> Active { get; init; }
    public List<GamePhaseDto>? Matches { get; init; }
    public int TotalMatches { get; init; }
}

/// <summary>
/// The phases the 3D view shows spawns of - the same set the view's phase picker edits. A spawn is drawn when one of
/// its phases is active (a spawn without a phase only when no phase is active), so after creating a phased spawn its
/// phase must be active to see it.
/// </summary>
[AutoRegister]
[SingleInstance]
public class GameViewPhasesTool : McpTool<GameViewPhasesInput, GameViewPhasesOutput>
{
    private readonly Lazy<IGamePhaseService> phaseService;
    private readonly Lazy<ICurrentCoreVersion> coreVersion;

    public GameViewPhasesTool(Lazy<IGamePhaseService> phaseService, Lazy<ICurrentCoreVersion> coreVersion)
    {
        this.phaseService = phaseService;
        this.coreVersion = coreVersion;
    }

    public override string Name => "game_view_phases";
    public override string Description => "Lists and changes the phases the 3D view shows spawns of (like the view's phase picker): spawns with a PhaseId/PhaseGroup (or phaseMask) are drawn only while one of their phases is active; spawns without a phase only when no phase is active. Search phases by id/name with 'filter', change them with set/activate/deactivate. Phase ids come from Phase.db2 (names are its internal names).";
    public override bool Mutating => true;

    protected override Task<GameViewPhasesOutput> Execute(GameViewPhasesInput input, CancellationToken token)
    {
        var service = phaseService.Value;
        var byId = service.Phases.GroupBy(p => p.Entry).ToDictionary(g => g.Key, g => g.First());

        var requested = (input.Set ?? new List<uint>()).Concat(input.Activate ?? new List<uint>()).Concat(input.Deactivate ?? new List<uint>());
        var unknown = requested.Where(id => !byId.ContainsKey(id)).Distinct().ToList();
        if (coreVersion.Value.Current.PhasingType == PhasingType.PhaseIds)
        {
            foreach (var id in unknown)
                byId[id] = service.GetOrAddPhase(id);
        }
        else if (unknown.Count > 0)
            throw new McpToolException($"Unknown phase id(s): {string.Join(", ", unknown)}" +
                                       (service.Phases.Count == 0 ? " (no phases are loaded - is the DBC/DB2 data loaded?)" : " - search them with 'filter'"));

        if (input.Set != null)
        {
            var wanted = input.Set.ToHashSet();
            foreach (var phase in service.Phases)
                phase.Active = wanted.Contains(phase.Entry);
        }
        foreach (var id in input.Activate ?? new List<uint>())
            byId[id].Active = true;
        foreach (var id in input.Deactivate ?? new List<uint>())
            byId[id].Active = false;

        List<GamePhaseDto>? matches = null;
        int total = 0;
        if (!string.IsNullOrWhiteSpace(input.Filter))
        {
            var filter = input.Filter.Trim();
            var all = service.Phases.Where(p => p.Entry.ToString() == filter ||
                                                p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
            total = all.Count;
            matches = all.Take(Math.Max(1, input.Limit)).Select(ToDto).ToList();
        }

        return Task.FromResult(new GameViewPhasesOutput
        {
            PhasingType = coreVersion.Value.Current.PhasingType.ToString(),
            Active = service.ActivePhases.Select(ToDto).ToList(),
            Matches = matches,
            TotalMatches = total
        });
    }

    private static GamePhaseDto ToDto(WDE.MapSpawns.ViewModels.GamePhaseViewModel phase) => new()
    {
        Id = phase.Entry,
        Name = phase.Name,
        Active = phase.Active
    };
}
