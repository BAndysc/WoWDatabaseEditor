using System.Text.Json;
using System.Text.Json.Serialization;
using TheEngine.Interfaces;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.Rendering;
using WDE.MapSpawns.ViewModels;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Which spawns of the database are drawn next to what the sniff shows</summary>
[JsonConverter(typeof(DatabaseSpawnsShownConverter))]
public enum DatabaseSpawnsShown
{
    /// <summary>Only those which the sniff doesn't have: nobody is there twice</summary>
    Missing,
    All,
    None
}

public sealed class DatabaseSpawnsShownConverter() : JsonStringEnumConverter<DatabaseSpawnsShown>(JsonNamingPolicy.SnakeCaseLower);

/// <summary>The spawns of the database are drawn together with what the sniff shows. Without those which the sniff
/// has too: they would hide what happens to them, e.g. a tent which burns down.</summary>
public sealed class ReplayDatabaseSpawns : IDisposable
{
    private readonly ReplayScene scene;
    private readonly IRenderManager renderManager;
    private readonly ISpawnsContainer spawnsContainer;
    private readonly ReplacedSpawns replaced;
    private readonly List<SpawnInstance> spawns = new();
    private bool layerShown = true;
    // for which spawns the ones of the sniff were found, null = they were not
    private (int? Map, int Revision)? foundFor;

    public DatabaseSpawnsShown Shown;

    public ReplayDatabaseSpawns(ReplayScene scene, IRenderManager renderManager, ISpawnsContainer spawnsContainer, ReplacedSpawns replaced)
    {
        this.scene = scene;
        this.renderManager = renderManager;
        this.spawnsContainer = spawnsContainer;
        this.replaced = replaced;
    }

    public void Update()
    {
        ShowLayer(Shown != DatabaseSpawnsShown.None);
        if (Shown != DatabaseSpawnsShown.Missing)
        {
            if (foundFor != null)
                replaced.Set(this, null);
            foundFor = null;
            return;
        }
        if (spawnsContainer.IsLoading || foundFor == (spawnsContainer.LoadedMap, spawnsContainer.Revision))
            return;
        foundFor = (spawnsContainer.LoadedMap, spawnsContainer.Revision);
        replaced.Set(this, spawnsContainer.LoadedMap is { } map ? Find(map) : null);
    }

    private HashSet<SpawnRef> Find(int map)
    {
        var sniffed = new List<PlacedEntry>();
        var entries = new HashSet<(bool, uint)>();
        for (int i = 0; i < scene.Count; ++i)
        {
            var guid = scene.GetGuid(i);
            bool isCreature = guid.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle;
            if (!isCreature && guid.Type is not UniversalHighGuid.GameObject || guid.Entry == 0)
                continue;
            var obj = scene.GetObject(i);
            if (obj.Position.FirstTimestamp is not { } since || scene.Replay.HasMapInfo && scene.Replay.MapId.GetValueAt(since) != map)
                continue;
            sniffed.Add(new PlacedEntry(isCreature, guid.Entry, obj.Position.GetValueAt(since)));
            entries.Add((isCreature, guid.Entry));
        }
        spawns.Clear();
        spawnsContainer.Spawns.GetChildren(spawns);
        var known = new List<(SpawnRef, PlacedEntry)>();
        foreach (var spawn in spawns)
        {
            bool isCreature = spawn is CreatureSpawnInstance;
            if (entries.Contains((isCreature, spawn.Entry)))
                known.Add((new SpawnRef(isCreature, spawn.Guid), new PlacedEntry(isCreature, spawn.Entry, spawn.Position)));
        }
        spawns.Clear();
        return SniffedSpawns.Find(known, sniffed);
    }

    private void ShowLayer(bool show)
    {
        if (layerShown == show)
            return;
        layerShown = show;
        var layers = renderManager.RenderLayers;
        for (int i = 0; i < layers.Count; ++i)
        {
            if (layers[i].IsUsed && layers[i].Name.String == SpawnViewer.RenderLayerName)
                renderManager.ToggleRenderLayer(layers[i].Layer, show);
        }
    }

    /// <summary>They are back when the replay ends.</summary>
    public void Dispose()
    {
        ShowLayer(true);
        replaced.Set(this, null);
    }
}
