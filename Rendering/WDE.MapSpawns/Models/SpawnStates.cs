using WDE.Common.Database;
using WDE.MapRenderer.Managers.Entities;
using WDE.QueryGenerators.Base;

namespace WDE.MapSpawns.Models;

/// <summary>The states in which the gameobjects of the database are spawned.</summary>
public sealed class SpawnStates
{
    private readonly IGameObjectStateProvider? provider;
    private readonly Dictionary<uint, int> states;

    private SpawnStates(IGameObjectStateProvider? provider, IReadOnlyList<GameObjectSpawnState> states)
    {
        this.provider = provider;
        this.states = states.ToDictionary(s => s.Guid, s => s.State);
    }

    /// <param name="provider">null = the core has none, all are closed</param>
    /// <param name="guid">only of this spawn, null = of all</param>
    public static async Task<SpawnStates> Load(IGameObjectStateProvider? provider, uint? guid = null) =>
        new(provider, provider == null ? [] : await provider.GetStates(guid));

    public int Of(IGameObject spawn, IGameObjectTemplate template) =>
        states.TryGetValue(spawn.Guid, out var state) ? state : provider?.GetDefaultState(template) ?? GameObjectStates.Ready;
}
