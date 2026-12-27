namespace WDE.MapSpawns.Models.Phases;

/// <summary>The phase of a spawn: a bit mask or an id and a group, depending on the core. 0 = none.</summary>
public readonly record struct SpawnPhase(uint Mask, int PhaseId, int PhaseGroup)
{
    public SpawnPhase With(PendingPhase pending) =>
        new(pending.Mask ?? Mask, pending.PhaseId ?? PhaseId, pending.PhaseGroup ?? PhaseGroup);
}

/// <summary>An unsaved change of a phase, null: this column is not changed.</summary>
public readonly record struct PendingPhase(uint? Mask, int? PhaseId, int? PhaseGroup)
{
    public bool IsEmpty => Mask == null && PhaseId == null && PhaseGroup == null;
}
