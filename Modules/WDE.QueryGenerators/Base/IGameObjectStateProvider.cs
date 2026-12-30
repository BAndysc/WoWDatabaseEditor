using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;

namespace WDE.QueryGenerators.Base;

/// <param name="Guid">of the spawn</param>
/// <param name="State">in which the server spawns it: 0 = open or in use, 1 = closed, 2 = destroyed</param>
public readonly record struct GameObjectSpawnState(uint Guid, int State);

/// <summary>In which state the server spawns the gameobjects.</summary>
[NonUniqueProvider]
public interface IGameObjectStateProvider
{
    /// <summary>The spawns which are not in the <see cref="GetDefaultState">state of their template</see>.</summary>
    /// <param name="guid">only of this spawn, null = of all</param>
    Task<IReadOnlyList<GameObjectSpawnState>> GetStates(uint? guid = null);

    /// <summary>The state of a spawn which has none of its own.</summary>
    int GetDefaultState(IGameObjectTemplate template);
}
