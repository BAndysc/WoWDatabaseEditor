using System.Collections.Generic;
using WDE.Common.Database;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

public static class SpawnPhaseProviderExtensions
{
    /// <summary>Moves spawns to another phase.</summary>
    /// <param name="provider">of a core whose spawns have the id of a phase</param>
    /// <param name="isGameObject">or a creature</param>
    /// <param name="guids">of the spawns</param>
    /// <param name="phase">its only one from now on</param>
    /// <param name="comment">for the reader</param>
    /// <returns>null = the core has masks</returns>
    public static IQuery? SetPhase(this ISpawnPhaseProvider provider, bool isGameObject, IReadOnlyCollection<uint> guids, uint phase, string? comment) => provider is not { PhaseIdColumn: { } id, PhaseGroupColumn: { } group }
        ? null
        // (the core takes either the phase or the group)
        : Queries.Table(DatabaseTable.WorldTable(isGameObject ? "gameobject" : "creature")).WhereIn("guid", guids).Set(id, phase).Set(group, 0).Update(comment);
}
