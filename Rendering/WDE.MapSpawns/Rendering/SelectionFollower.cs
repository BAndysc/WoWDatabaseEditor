using WDE.MapSpawns.Models;
using WDE.MapSpawns.ViewModels;

namespace WDE.MapSpawns.Rendering;

/// <summary>For a tool which edits what a spawn belongs to: the spawn it should look at is the one which is selected
/// when the tool is chosen, later one which gets selected elsewhere (e.g. in the tree).</summary>
internal sealed class SelectionFollower(ISpawnSelectionService selection)
{
    private SpawnInstance? last;

    /// <summary>Another tool is used.</summary>
    public void Stop()
    {
        last = null;
    }

    /// <summary>The newly selected spawn, once. null = nothing new</summary>
    public SpawnInstance? Next()
    {
        var selected = selection.SelectedSpawn.Value;
        if (selected == last)
            return null;
        last = selected;
        return selected;
    }
}
