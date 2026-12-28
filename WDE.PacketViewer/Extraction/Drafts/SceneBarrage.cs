using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>An actor casts one spell again and again, each time at another place: a timer or an aura chooses the places. As steps
/// they would be hundreds, and always the same places.</summary>
/// <param name="First">the cast which stays in the scene</param>
/// <param name="Rest">the other ones</param>
internal sealed record SceneBarrage(SceneStep First, IReadOnlyList<SceneStep> Rest)
{
    /// <summary>Fewer places can be written one by one.</summary>
    private const int FewestPlaces = 10;

    private SceneStep Last => Rest[^1];

    public string Describe(IDbcSpellService spells) => $"{First.Entry} casts {spells.Named(First.Id)} {Rest.Count + 1} times at changing places, from {First.Time} to {Last.Time} ms " +
        $"(packets {First.Packet} - {Last.Packet}): the draft has only the first cast. Let a timer do the others, every {((Last.Time - First.Time) / Rest.Count).Seconds()}, or find the aura which casts it";

    /// <param name="steps">of a scene, in the order of time</param>
    public static List<SceneBarrage> Find(IReadOnlyList<SceneStep> steps) =>
    [
        .. from step in steps
        where step is { Kind: SceneStepKind.Cast, Position: not null }
        group step by (step.Actor, step.Id) into casts
        where casts.Select(c => (c.Position![0], c.Position[1])).Distinct().Count() >= FewestPlaces
        select new SceneBarrage(casts.First(), [.. casts.Skip(1)])
    ];
}
