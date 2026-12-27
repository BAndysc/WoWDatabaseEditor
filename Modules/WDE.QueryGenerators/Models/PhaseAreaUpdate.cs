using System;
using System.Collections.Generic;

namespace WDE.QueryGenerators.Models;

[Flags]
public enum PhaseQuestStates
{
    Taken = 1,
    Complete = 2,
    Rewarded = 4
}

/// <summary>Either the quest is in one of the states, or - when <see cref="Objective"/> is set - the objective is done.</summary>
public readonly record struct PhaseCondition(uint Quest, PhaseQuestStates States, uint Objective, int ObjectiveAmount, bool Negated, string? Comment);

/// <summary>A phase which is active in the area when all conditions are met.</summary>
public class PhaseAreaUpdate
{
    public uint Phase { get; init; }
    public uint Area { get; init; }
    public string? Comment { get; init; }
    public IReadOnlyList<PhaseCondition> Conditions { get; init; } = Array.Empty<PhaseCondition>();
}
