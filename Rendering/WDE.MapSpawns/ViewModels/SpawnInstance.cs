using TheEngine.ECS;
using WDE.Common.Utils;
using WDE.MapRenderer.Managers.Entities;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.Models.Phases;

namespace WDE.MapSpawns.ViewModels;

public abstract class SpawnInstance : IChildType, IManagedComponentData
{
    public abstract uint Guid { get; }
    public abstract uint Entry { get; }
    public abstract Vector3 Position { get; }
    public abstract (int, int) Chunk { get; }
    public abstract string Header { get; protected set; }
    public abstract WorldObjectInstance? WorldObject { get; }
    /// <summary>What else can appear on this spawn, with the one which is shown. Empty = always the same.</summary>
    public IReadOnlyList<SpawnCandidate> Candidates { get; set; } = [];
    public abstract bool IsVisibleInEvents(IGameEventService eventService);

    /// <summary>The phase in the database when the spawn was loaded.</summary>
    protected abstract (uint? mask, SmallReadOnlyList<int>? ids, int? group) StoredPhase { get; }
    private SpawnPhase? savedPhase;
    private PendingPhase? pendingPhase;

    /// <summary>With the unsaved change.</summary>
    public SpawnPhase Phase { get; private set; }

    public bool HasPendingPhase => pendingPhase != null;

    public void SetPendingPhase(PendingPhase? pending)
    {
        pendingPhase = pending;
        UpdatePhase();
    }

    /// <summary>The unsaved change is in the database now.</summary>
    public void PhaseSaved()
    {
        savedPhase = Phase;
        pendingPhase = null;
    }

    protected void UpdatePhase()
    {
        var stored = StoredPhase;
        var phase = savedPhase ?? new SpawnPhase(stored.mask ?? 0, stored.ids is { Count: > 0 } ids ? ids[0] : 0, stored.group ?? 0);
        Phase = pendingPhase is { } pending ? phase.With(pending) : phase;
    }

    public bool IsVisibleInPhase(IGamePhaseService gamePhaseService)
    {
        var stored = StoredPhase;
        bool changed = savedPhase != null || pendingPhase != null;
        if (stored.mask.HasValue || changed && Phase.Mask != 0)
            return gamePhaseService.PhaseMaskOverlaps(Phase.Mask);
        if (changed)
            return gamePhaseService.IsPhaseActive(new SmallReadOnlyList<int>(Phase.PhaseId), Phase.PhaseGroup);
        return gamePhaseService.IsPhaseActive(stored.ids, stored.group);
    }
    
    public bool IsSpawned => WorldObject != null;
    /// <summary>Set when the spawn is taken out of the world: a model load still in flight must drop its result.</summary>
    public bool RemovedFromWorld { get; set; }
    public bool CanBeExpanded => false;
    public abstract void Dispose();
    public uint NestLevel { get; set; }
    public bool IsVisible { get; set; }
    public IParentType? Parent { get; set; }
}