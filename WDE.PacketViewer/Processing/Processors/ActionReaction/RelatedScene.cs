using System.Collections.Generic;

namespace WDE.PacketViewer.Processing.Processors.ActionReaction;

/// <summary>What belongs to the scene of a packet.</summary>
public sealed class RelatedScene
{
    public required int FromPacket { get; init; }
    public required int ToPacket { get; init; }
    /// <summary>The creatures and objects which take part, as the events name them.</summary>
    public required IReadOnlyCollection<string> Actors { get; init; }
    /// <summary>What the player does in it and what happens to nobody (phases, quest updates): the player is no actor,
    /// all its packets of that time would be shown.</summary>
    public required IReadOnlyCollection<int> Packets { get; init; }
    /// <summary>The action of the player right before it, null = none.</summary>
    public int? TriggerPacket { get; init; }
}

public enum RelatedSceneFailure
{
    None,
    /// <summary>The packet is not about a creature or an object and it is no known action of the player.</summary>
    NothingToStartFrom,
    /// <summary>The player did something, and no creature reacted.</summary>
    NothingFollows,
    /// <summary>The creature does nothing else around that time, and nobody reacts.</summary>
    NothingAround
}
