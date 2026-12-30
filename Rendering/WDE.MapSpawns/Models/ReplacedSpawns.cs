namespace WDE.MapSpawns.Models;

/// <summary>Spawns which are not drawn because somebody else shows the same creature or object, e.g. a replay which
/// has it from a sniff.</summary>
public sealed class ReplacedSpawns
{
    private readonly Dictionary<object, IReadOnlySet<SpawnRef>> byOwner = new();

    /// <summary>Changes with every change of what is replaced</summary>
    public int Revision { get; private set; }

    /// <param name="owner">who shows them, each replaces its own ones</param>
    /// <param name="spawns">all of them from now on, null = none</param>
    public void Set(object owner, IReadOnlySet<SpawnRef>? spawns)
    {
        if (spawns is { Count: > 0 })
            byOwner[owner] = spawns;
        else if (!byOwner.Remove(owner))
            return;
        Revision++;
    }

    public bool Contains(SpawnRef spawn)
    {
        foreach (var spawns in byOwner.Values)
        {
            if (spawns.Contains(spawn))
                return true;
        }
        return false;
    }
}
