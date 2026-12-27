using System;
using System.Collections.Generic;

namespace WDE.QueryGenerators.Models;

public enum PlayerQuestState
{
    NotTaken,
    InProgress,
    Complete,
    Failed,
    Rewarded
}

/// <summary>A phase which the players in the area (and in the areas inside it) get when the conditions are met.</summary>
public sealed class PhaseRule
{
    public uint Phase { get; init; }
    public uint Area { get; init; }
    public PhaseConditions Conditions { get; init; } = PhaseConditions.None;
}

/// <summary>Met when all checks of any of the groups are.</summary>
public sealed class PhaseConditions
{
    public static readonly PhaseConditions None = new();

    /// <summary>Empty: always met.</summary>
    public IReadOnlyList<IReadOnlyList<PhaseCheck>> Groups { get; init; } = Array.Empty<IReadOnlyList<PhaseCheck>>();
}

/// <summary>One of: a quest in one of the states, conditions shared by many rules, or anything else about the player or the world.</summary>
public sealed class PhaseCheck
{
    public bool Negated { get; init; }

    public uint Quest { get; init; }
    /// <summary>1 &lt;&lt; <see cref="PlayerQuestState"/></summary>
    public int QuestStates { get; init; }

    public PhaseConditions? Shared { get; init; }

    /// <summary>What it asks, {0} is the value. Checks with the same key ask the same.</summary>
    public string Text { get; init; } = "";
    public string Key { get; init; } = "";
    /// <summary>The parameter which names the value.</summary>
    public string? Parameter { get; init; }
    public long Value { get; init; }
    /// <summary>Only one of the checks with the same value here can be true, e.g. the faction of the player.</summary>
    public string? OneOf { get; init; }
}
