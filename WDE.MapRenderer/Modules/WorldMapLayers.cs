using Hexa.NET.ImGui;
using TheMaths;
using WDE.MapRenderer.StaticData;

namespace WDE.MapRenderer.Modules;

/// <summary>Something that is drawn over the tiles of the world map window (key M), e.g. the objects of a sniff.</summary>
public interface IWorldMapLayer
{
    /// <summary>Called every frame in which the window is open.</summary>
    void Draw(in WorldMapCanvas canvas);

    /// <summary>The map was clicked where the mouse was in the last draw. True = it was meant for something of this layer,
    /// the camera is not teleported.</summary>
    bool Click() => false;
}

/// <summary>What other modules draw over the world map.</summary>
public sealed class WorldMapLayers
{
    private readonly List<IWorldMapLayer> layers = new();

    public void Add(IWorldMapLayer layer) => layers.Add(layer);

    public void Remove(IWorldMapLayer layer) => layers.Remove(layer);

    public void Draw(in WorldMapCanvas canvas)
    {
        foreach (var layer in layers)
            layer.Draw(in canvas);
    }

    public bool Click()
    {
        // the last one is drawn on top
        for (int i = layers.Count - 1; i >= 0; --i)
            if (layers[i].Click())
                return true;
        return false;
    }
}

public readonly struct WorldMapCanvas
{
    private readonly Vector2 origin;
    private readonly Vector2 size;

    public readonly ImDrawListPtr DrawList;
    /// <summary>The part which is seen, on the screen</summary>
    public readonly Vector2 VisibleMin, VisibleMax;
    /// <summary>In pixels</summary>
    public readonly float TileSize;
    /// <summary>On the screen, null when it is not over the map</summary>
    public readonly Vector2? Mouse;

    public WorldMapCanvas(ImDrawListPtr drawList, Vector2 origin, Vector2 visibleMin, Vector2 visibleMax, float tileSize, Vector2? mouse)
    {
        DrawList = drawList;
        this.origin = origin;
        size = new Vector2(Constants.Blocks * tileSize);
        VisibleMin = visibleMin;
        VisibleMax = visibleMax;
        TileSize = tileSize;
        Mouse = mouse;
    }

    /// <summary>Where a place of the world is on the screen</summary>
    public Vector2 ToScreen(Vector2 place) => origin + WorldMapGameModule.WowToCanvas(place, size);

    public bool IsVisible(Vector2 onScreen, float margin) =>
        onScreen.X >= VisibleMin.X - margin && onScreen.Y >= VisibleMin.Y - margin &&
        onScreen.X <= VisibleMax.X + margin && onScreen.Y <= VisibleMax.Y + margin;
}
