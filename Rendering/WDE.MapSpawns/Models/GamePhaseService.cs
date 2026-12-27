using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Reactive.Linq;
using Prism.Events;
using WDE.Common;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.Common.Utils;
using WDE.MapSpawns.ViewModels;
using WDE.Module.Attributes;
using WDE.MVVM;
using WDE.MVVM.Observable;
using WDE.QueryGenerators.Base;

namespace WDE.MapSpawns.Models;

[UniqueProvider]
public interface IGamePhaseService
{
    ObservableCollection<GamePhaseViewModel> Phases { get; }
    ObservableCollection<GamePhaseViewModel> ActivePhases { get; }
    IObservable<IReadOnlyList<GamePhaseViewModel>> ActivePhasesObservable { get; }
    bool IsPhaseActive(SmallReadOnlyList<int>? phaseId, int? phaseGroup);
    bool PhaseMaskOverlaps(uint phaseMask);
    /// <summary>All phases by id, safe on every thread.</summary>
    IReadOnlyList<GamePhaseViewModel> GetAllPhases();
    /// <summary>Safe on every thread.</summary>
    bool TryGetPhase(uint phase, [NotNullWhen(true)] out GamePhaseViewModel? viewModel);
    /// <summary>Spawns can have phases which the client does not know. Main thread only.</summary>
    GamePhaseViewModel GetOrAddPhase(uint phase);
}

[AutoRegister]
[SingleInstance]
public class GamePhaseService : IGamePhaseService
{
    private readonly IPhaseStore phaseStore;
    private readonly ConcurrentDictionary<uint, GamePhaseViewModel> phasesById = new();
    private uint activePhaseMask;
    public ObservableCollection<GamePhaseViewModel> Phases { get; } = new();
    public ObservableCollection<GamePhaseViewModel> ActivePhases { get; } = new();
    public IObservable<IReadOnlyList<GamePhaseViewModel>> ActivePhasesObservable { get; }

    // IsPhaseActive is called every frame from the game thread while Active toggles/DBC loads
    // mutate ActivePhases on the UI thread - the game thread must only read this immutable snapshot
    private volatile GamePhaseViewModel[] activePhasesSnapshot = [];

    // TrinityCore's DEFAULT_PHASE: a spawn without PhaseId/PhaseGroup is in this phase on the server
    public const uint DefaultPhase = 169;

    public bool IsPhaseActive(SmallReadOnlyList<int>? phaseIds, int? phaseGroup)
    {
        var activePhases = activePhasesSnapshot;

        if (!phaseIds.HasValue && !phaseGroup.HasValue)
            return true;

        // 0 = none for both columns. Cores with PhaseId + PhaseGroup columns load PhaseGroup = 0 for every spawn
        // with a PhaseId, and the group check used to answer first ("no group -> only when no phase is active"):
        // a PhaseId 226 spawn was hidden exactly when phase 226 was active
        bool hasGroup = phaseGroup is > 0;
        bool hasIds = false;
        if (phaseIds.HasValue)
        {
            foreach (var id in phaseIds.Value)
            {
                // some databases (e.g. TCPP) store the default phase explicitly: same as no phase
                if (id == 0 || id == DefaultPhase)
                    continue;
                hasIds = true;
                if (activePhases.Any(x => x.Entry == id))
                    return true;
            }
        }

        if (hasGroup)
        {
            var phaseGroupEntry = phaseStore.GetPhaseXPhaseGroupById(phaseGroup!.Value);
            if (phaseGroupEntry != null)
            {
                // (a group with the default phase is seen without any phase too)
                foreach (var phaseId in phaseGroupEntry.Phases)
                    if (activePhases.Any(x => x.Entry == phaseId) || phaseId == DefaultPhase && activePhases.Length == 0)
                        return true;
            }
        }

        if (hasIds || hasGroup)
            return false;

        // no phase: the server's default phase
        return activePhases.Length == 0 || activePhases.Any(x => x.Entry == DefaultPhase);
    }

    public bool PhaseMaskOverlaps(uint phaseMask)
    {
        return (phaseMask & activePhaseMask) != 0;
    }

    public GamePhaseService(IDbcStore dbcStore,
        IPhaseStore phaseStore,
        IEventAggregator eventAggregator,
        ICurrentCoreVersion currentCoreVersion,
        IEnumerable<ISpawnPhaseProvider> phaseProviders)
    {
        this.phaseStore = phaseStore;
        ActivePhasesObservable = FunctionalExtensions.Select(ActivePhases.ToCountChangedObservable(), _ => ActivePhases);

        if (currentCoreVersion.Current.PhasingType == PhasingType.PhaseIds)
        {
            DbcLoaded(dbcStore);
            eventAggregator.GetEvent<DbcLoadedEvent>().Subscribe(DbcLoaded);
            if (phaseProviders.FirstOrDefault() is { } provider)
                LoadNames(provider).ListenWarnings();
        }
        else if (currentCoreVersion.Current.PhasingType != PhasingType.NoPhasing)
        {
            foreach (var phaseMask in Enum.GetValues<InGamePhase>())
                AddPhase(new GamePhaseViewModel((uint)phaseMask, ""));
            Phases[0].Active = true;
        }
    }

    private void DbcLoaded(IDbcStore dbcStore)
    {
        foreach (var phase in dbcStore.PhaseStore)
        {
            if (!phasesById.ContainsKey((uint)phase.Key))
                AddPhase(new GamePhaseViewModel((uint)phase.Key, phase.Value));
        }
        ApplyNames();
    }

    private IReadOnlyDictionary<uint, string>? names;

    private async Task LoadNames(ISpawnPhaseProvider provider)
    {
        names = await provider.GetNames();
        ApplyNames();
    }

    private void ApplyNames()
    {
        if (names == null)
            return;
        foreach (var (id, name) in names)
        {
            // some clients have no list of phases, or an older one
            var phase = GetOrAddPhase(id);
            if (!string.IsNullOrWhiteSpace(name))
                phase.Name = name;
        }
    }

    public IReadOnlyList<GamePhaseViewModel> GetAllPhases() => phasesById.Values.OrderBy(p => p.Entry).ToArray();

    public bool TryGetPhase(uint phase, [NotNullWhen(true)] out GamePhaseViewModel? viewModel) => phasesById.TryGetValue(phase, out viewModel);

    public GamePhaseViewModel GetOrAddPhase(uint phase)
    {
        if (phasesById.TryGetValue(phase, out var known))
            return known;
        var viewModel = new GamePhaseViewModel(phase, names?.GetValueOrDefault(phase) ?? "");
        AddPhase(viewModel);
        return viewModel;
    }

    // binds exactly the added phase - binding all Phases here again would duplicate
    // the Active handlers on every DbcLoaded
    private void AddPhase(GamePhaseViewModel e)
    {
        phasesById[e.Entry] = e;
        Phases.Add(e);
        e.ToObservable(x => x.Active)
            .Skip(1)
            .SubscribeAction(@is =>
            {
                if (@is)
                {
                    activePhaseMask |= e.Entry;
                    ActivePhases.Add(e);
                }
                else
                {
                    activePhaseMask &= ~e.Entry;
                    ActivePhases.Remove(e);
                }
                activePhasesSnapshot = ActivePhases.ToArray();
            });
    }
}