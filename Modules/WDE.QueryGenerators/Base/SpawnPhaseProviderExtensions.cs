using WDE.Common.Database;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

public static class SpawnPhaseProviderExtensions
{
    /// <summary>Moves a spawn to another phase.</summary>
    /// <param name="provider">of a core whose spawns have the id of a phase</param>
    /// <param name="isGameObject">or a creature</param>
    /// <param name="guid">of the spawn</param>
    /// <param name="phase">its only one from now on</param>
    /// <param name="comment">for the reader</param>
    /// <returns>null = the core has masks</returns>
    public static IQuery? SetPhase(this ISpawnPhaseProvider provider, bool isGameObject, uint guid, uint phase, string? comment) => provider is not { PhaseIdColumn: { } id, PhaseGroupColumn: { } group }
        ? null
        // (the core takes either the phase or the group)
        : Queries.Table(DatabaseTable.WorldTable(isGameObject ? "gameobject" : "creature")).Where(row => row.Column<uint>("guid") == guid).Set(id, phase).Set(group, 0).Update(comment);
}
