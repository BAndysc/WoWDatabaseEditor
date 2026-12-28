using System.Collections.Concurrent;
using WDE.Common;
using WDE.Common.DBC;
using WDE.Common.Tasks;
using WDE.Common.Utils;
using WDE.MapSpawns.ViewModels;
using WDE.QueryGenerators.Base;

namespace WDE.MapSpawns.Models.Phases;

/// <summary>A phase of the spawns on the map, how many of them have it and how many of these are nearby.</summary>
public readonly record struct PhaseUsage(uint Phase, int Spawns, int Nearby);

/// <summary>Where the players get a phase.</summary>
public sealed record PhaseAreas(IReadOnlyList<uint> Areas, int Conditions);

/// <summary>Phases of spawns: what they are, who sees them, changing them. Called on the game thread.</summary>
public interface ISpawnPhaseService
{
    /// <summary>False: this core has no phases.</summary>
    bool IsAvailable { get; }

    /// <summary>The phases are bits of a mask, not ids.</summary>
    bool IsMask { get; }

    bool HasPhaseAreas { get; }

    /// <summary>Spawns of phases which are not shown are drawn see-through, not hidden.</summary>
    bool GhostOthers { get; set; }

    /// <summary>Changes together with <see cref="GhostOthers"/>.</summary>
    int ViewRevision { get; }

    /// <summary>New and duplicated spawns get this phase.</summary>
    uint? WorkingPhase { get; set; }

    bool IsDefault(SpawnPhase phase);

    /// <summary>The phase in which everybody is.</summary>
    SpawnPhase Default { get; }

    SpawnPhase Of(uint phase);

    /// <summary>All phases of the spawn, also the ones of its group. Empty: the default phase.</summary>
    IReadOnlyList<uint> PhasesOf(SpawnPhase phase);

    /// <summary>"170 Name"</summary>
    string NameOf(uint phase);

    /// <summary>One undo step for all of them. False: the editing is not available.</summary>
    void SetPhase(IReadOnlyList<SpawnInstance> spawns, SpawnPhase phase, string description);

    /// <summary>Shows only the phases, none: only spawns of the default phase.</summary>
    void ShowOnly(IReadOnlyList<uint> phases);

    void Show(uint phase, bool shown);

    bool IsShown(uint phase);

    /// <summary>The spawns of the loaded map, the phases with the most spawns around the position first.</summary>
    IReadOnlyList<PhaseUsage> CountOnMap(Vector3 position, float nearbyDistance = 200);

    /// <summary>The brush of the Phases tool, Escape stops it.</summary>
    bool BrushArmed { get; set; }

    /// <summary>Null: not loaded yet.</summary>
    PhaseAreas? AreasOf(uint phase);

    /// <summary>The areas are read again, they could have been edited.</summary>
    void ForgetAreas();
}

public class SpawnPhaseService : ISpawnPhaseService
{
    private readonly IGamePhaseService gamePhases;
    private readonly IWorldSpawnEditService editService;
    private readonly ISpawnsContainer spawns;
    private readonly IPhaseStore phaseStore;
    private readonly IMainThread mainThread;
    private readonly ISpawnPhaseProvider? provider;
    private readonly IPhaseAreaProvider? areaProvider;

    // filled on the main thread, null while it is loading
    private readonly ConcurrentDictionary<uint, PhaseAreas?> areas = new();
    private readonly List<SpawnInstance> spawnsScratch = new();
    private bool ghostOthers;
    private uint? workingPhase;

    public SpawnPhaseService(IGamePhaseService gamePhases,
        IWorldSpawnEditService editService,
        ISpawnsContainer spawns,
        IPhaseStore phaseStore,
        IMainThread mainThread,
        IEnumerable<ISpawnPhaseProvider> providers,
        IEnumerable<IPhaseAreaProvider> areaProviders)
    {
        this.gamePhases = gamePhases;
        this.editService = editService;
        this.spawns = spawns;
        this.phaseStore = phaseStore;
        this.mainThread = mainThread;
        provider = providers.FirstOrDefault();
        areaProvider = areaProviders.FirstOrDefault();
    }

    public bool IsAvailable => provider != null;
    public bool IsMask => provider?.MaskColumn != null;
    public bool HasPhaseAreas => provider is { HasPhaseAreas: true } && areaProvider != null;
    public int ViewRevision { get; private set; }

    public bool GhostOthers
    {
        get => ghostOthers;
        set
        {
            if (ghostOthers == value)
                return;
            ghostOthers = value;
            ViewRevision++;
        }
    }

    public uint? WorkingPhase
    {
        get => workingPhase;
        set
        {
            workingPhase = value;
            editService.PhaseOfNewSpawns = value is { } phase ? Of(phase) : null;
        }
    }

    public SpawnPhase Default => Of(provider?.DefaultPhase ?? 0);

    public SpawnPhase Of(uint phase) => IsMask ? new SpawnPhase(phase, 0, 0) : new SpawnPhase(0, (int)phase, 0);

    public bool IsDefault(SpawnPhase phase) => IsMask
        ? phase.Mask == Default.Mask
        : phase.PhaseGroup == 0 && (phase.PhaseId == 0 || phase.PhaseId == GamePhaseService.DefaultPhase);

    public IReadOnlyList<uint> PhasesOf(SpawnPhase phase)
    {
        if (IsMask)
        {
            var bits = new List<uint>();
            for (int i = 0; i < 32; ++i)
            {
                if ((phase.Mask & (1u << i)) != 0)
                    bits.Add(1u << i);
            }
            return bits;
        }

        if (IsDefault(phase))
            return Array.Empty<uint>();
        // the server uses the group only when there is no phase id
        if (phase.PhaseId != 0)
            return new[] { (uint)phase.PhaseId };
        return phaseStore.GetPhaseXPhaseGroupById(phase.PhaseGroup)?.Phases.Select(p => (uint)p).ToArray() ?? Array.Empty<uint>();
    }

    public string NameOf(uint phase)
    {
        if (gamePhases.TryGetPhase(phase, out var vm))
            return vm.DisplayLabel;
        return $"Phase {phase}";
    }

    public void SetPhase(IReadOnlyList<SpawnInstance> spawnsToChange, SpawnPhase phase, string description)
    {
        if (spawnsToChange.Count == 0)
            return;
        editService.SetSpawnPhase(spawnsToChange.Select(s => new SpawnRef(s is CreatureSpawnInstance, s.Guid)).ToArray(), phase, description);
    }

    public void ShowOnly(IReadOnlyList<uint> phases)
    {
        mainThread.Dispatch(() =>
        {
            foreach (var active in gamePhases.ActivePhases.ToArray())
            {
                if (!phases.Contains(active.Entry))
                    active.Active = false;
            }
            foreach (var phase in phases)
                gamePhases.GetOrAddPhase(phase).Active = true;
        });
    }

    public void Show(uint phase, bool shown) => mainThread.Dispatch(() => gamePhases.GetOrAddPhase(phase).Active = shown);

    public bool IsShown(uint phase) => gamePhases.TryGetPhase(phase, out var vm) && vm.Active;

    public bool BrushArmed { get; set; }

    public IReadOnlyList<PhaseUsage> CountOnMap(Vector3 position, float nearbyDistance = 200)
    {
        var counts = new Dictionary<uint, (int all, int nearby)>();
        spawnsScratch.Clear();
        spawns.Spawns.GetChildren(spawnsScratch);
        foreach (var spawn in spawnsScratch)
        {
            if (IsDefault(spawn.Phase))
                continue;
            int near = Vector3.DistanceSquared(spawn.Position, position) < nearbyDistance * nearbyDistance ? 1 : 0;
            foreach (var phase in PhasesOf(spawn.Phase))
            {
                var (all, nearby) = counts.GetValueOrDefault(phase);
                counts[phase] = (all + 1, nearby + near);
            }
        }
        spawnsScratch.Clear();
        return counts.Select(c => new PhaseUsage(c.Key, c.Value.all, c.Value.nearby))
            .OrderByDescending(u => u.Nearby).ThenByDescending(u => u.Spawns).ThenBy(u => u.Phase).ToArray();
    }

    public PhaseAreas? AreasOf(uint phase)
    {
        if (!HasPhaseAreas)
            return null;
        if (areas.TryGetValue(phase, out var known))
            return known;
        areas[phase] = null;
        mainThread.Dispatch(() => LoadAreas(phase).ListenErrors());
        return null;
    }

    private async Task LoadAreas(uint phase)
    {
        var found = await areaProvider!.GetAreas(new[] { phase });
        var conditions = await areaProvider.GetConditions(phase);
        areas[phase] = new PhaseAreas(found.TryGetValue(phase, out var list) ? list : Array.Empty<uint>(), conditions.Count);
    }

    public void ForgetAreas() => areas.Clear();
}
