using Prism.Events;
using WDE.Common.Database;
using WDE.Common.Events;

namespace WDE.MapSpawns.Models;

/// <summary>What of the 3D view is made of a database table.</summary>
public enum WorldData
{
    None,
    /// <summary>The spawns, their templates and how they look.</summary>
    Spawns,
    Paths,
    QuestRelations
}

/// <summary>Counts the changes of the tables which the 3D view shows, whoever made them. The events come on the UI
/// thread, the revisions are read on the game loop.</summary>
public sealed class WorldDataChanges : System.IDisposable
{
    private readonly SubscriptionToken subscription;
    private int spawns;
    private int paths;
    private int questRelations;

    public int Spawns => Volatile.Read(ref spawns);
    public int Paths => Volatile.Read(ref paths);
    public int QuestRelations => Volatile.Read(ref questRelations);

    public WorldDataChanges(IEventAggregator eventAggregator)
    {
        subscription = eventAggregator.GetEvent<DatabaseTableChanged>().Subscribe(OnTableChanged, ThreadOption.PublisherThread, true);
    }

    private void OnTableChanged(DatabaseTable table)
    {
        switch (Classify(table))
        {
            case WorldData.Spawns:
                Interlocked.Increment(ref spawns);
                break;
            case WorldData.Paths:
                Interlocked.Increment(ref paths);
                break;
            case WorldData.QuestRelations:
                Interlocked.Increment(ref questRelations);
                break;
        }
    }

    /// <summary>By the families of names which all cores share. A table too many costs one comparison in the background.</summary>
    public static WorldData Classify(DatabaseTable table)
    {
        if (table.Database != DataDatabaseType.World)
            return WorldData.None;
        var name = table.Table;
        if (Contains(name, "waypoint") || StartsWith(name, "creature_movement"))
            return WorldData.Paths;

        bool ofObjects = StartsWith(name, "creature") || StartsWith(name, "gameobject");
        if (ofObjects && (Contains(name, "_quest") || Contains(name, "_involvedrelation")))
            return WorldData.QuestRelations;
        if (Contains(name, "_loot_") || StartsWith(name, "creature_ai_") || StartsWith(name, "creature_text"))
            return WorldData.None;
        return ofObjects || StartsWith(name, "game_event_") || StartsWith(name, "vehicle_") ? WorldData.Spawns : WorldData.None;
    }

    private static bool StartsWith(string name, string prefix) => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    private static bool Contains(string name, string part) => name.Contains(part, StringComparison.OrdinalIgnoreCase);

    public void Dispose() => subscription.Dispose();
}
