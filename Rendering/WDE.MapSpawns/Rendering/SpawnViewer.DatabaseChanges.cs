using WDE.Common.Utils;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.ViewModels;

namespace WDE.MapSpawns.Rendering;

// what somebody else wrote to the database (a suggestion, a table editor, a session) is shown at once
public partial class SpawnViewer
{
    /// <summary>One apply changes many tables: they are read together, after the last one.</summary>
    private const float QuietSecondsBeforeRefresh = 0.25f;
    /// <summary>A changed template can have hundreds of spawns.</summary>
    private const int ReplacedAtOnce = 16;

    private readonly WorldDataChanges worldData;
    private readonly HashSet<(int, int)> loadedChunks = new();
    private int shownSpawnsRevision;
    private int seenSpawnsRevision;
    private int shownQuestRelationsRevision;
    private float quietSeconds;
    private bool refreshing;

    private void UpdateFromDatabase(float delta)
    {
        if (worldData.QuestRelations is var questRelations && questRelations != shownQuestRelationsRevision)
        {
            shownQuestRelationsRevision = questRelations;
            gameContext.StatusIconsManager.ReloadQuestRelations();
        }

        int revision = worldData.Spawns;
        if (revision != seenSpawnsRevision)
        {
            seenSpawnsRevision = revision;
            quietSeconds = 0;
        }
        else
            quietSeconds += delta;

        if (revision == shownSpawnsRevision || refreshing || quietSeconds < QuietSecondsBeforeRefresh)
            return;
        // a map which is still being read can have the old rows; a spawn in the hand must not be swapped
        if (spawnsContainer.IsLoading || spawnsContainer.LoadedMap is not { } map || worldInteraction.IsCaptured || placement.IsPlacing)
            return;

        shownSpawnsRevision = revision;
        RefreshFromDatabase(map).ListenErrors();
    }

    private async Task RefreshFromDatabase(int map)
    {
        refreshing = true;
        try
        {
            var shown = new List<SpawnInstance>();
            spawnsContainer.Spawns.GetChildren(shown);
            var differences = await spawnsContainer.FindChanges(map, shown);
            if (spawnsContainer.LoadedMap != map)
                return;

            bool newOrDeleted = false;
            var swaps = new List<Task>(ReplacedAtOnce);
            foreach (var difference in differences)
            {
                newOrDeleted |= difference.Shown == null || difference.Fresh == null;
                swaps.Add(Swap(map, difference));
                if (swaps.Count < ReplacedAtOnce)
                    continue;
                await Task.WhenAll(swaps);
                swaps.Clear();
            }
            await Task.WhenAll(swaps);

            if (differences.Count == 0 || spawnsContainer.LoadedMap != map)
                return;
            // the new instances know nothing of what is not saved yet
            SyncPendingMoves();
            SyncPendingPhases();
            if (newOrDeleted)
                spawnsTreeWindow.Reload();
        }
        finally
        {
            refreshing = false;
        }
    }

    /// <summary>The old one stays until the model of the new one is there, or it would blink.</summary>
    private async Task Swap(int map, SpawnDifference difference)
    {
        var (shown, fresh) = difference;
        var key = SpawnDifferences.RefOf((shown ?? fresh)!);
        // not saved yet: the edit service owns it
        if (spawnsContainer.LoadedMap != map || shown is { RemovedFromWorld: true }
            || pendingSpawnInstances.ContainsKey(key) || pendingSpawnLoads.Contains(key))
            return;
        // made here in the meantime, i.e. saved from the 3D view
        if (shown == null && FindSpawn(key.IsCreature, key.Guid) != null)
            return;

        if (fresh != null)
        {
            spawnsContainer.AddExternalSpawn(fresh, (fresh as CreatureSpawnInstance)?.CreatureTemplate, (fresh as GameObjectSpawnInstance)?.GameObjectTemplate);
            try
            {
                if (loadedChunks.Contains(fresh.Chunk))
                    await LoadSpawnAsync(fresh, CancellationToken.None);
            }
            catch (Exception e)
            {
                Console.WriteLine($"Couldn't load the changed spawn {fresh.Guid} (entry {fresh.Entry})");
                Console.WriteLine(e);
            }
            // the map or the tile went away while the model was loading
            if (spawnsContainer.LoadedMap != map)
                fresh.RemovedFromWorld = true;
            if (fresh.IsSpawned && (fresh.RemovedFromWorld || !loadedChunks.Contains(fresh.Chunk)))
                fresh.Dispose();
        }

        if (shown == null || shown.RemovedFromWorld)
            return;
        if (fresh is { RemovedFromWorld: false } && ReferenceEquals(spawnSelectionService.SelectedSpawn.Value, shown))
            spawnSelectionService.SelectedSpawn.Value = fresh;
        RemoveSpawnFromWorld(shown);
    }
}
