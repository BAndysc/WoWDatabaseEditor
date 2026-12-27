using TheEngine.Interfaces;
using WDE.MapSpawns.Rendering;

namespace WDE.SniffRenderer.Rendering;

/// <summary>The spawns of the database are drawn together with what the sniff shows, so most of the units are there
/// twice. They can be hidden for the time of the replay: to look at the sniff alone.</summary>
public sealed class ReplayDatabaseSpawns : IDisposable
{
    private readonly IRenderManager renderManager;
    private bool shown = true;

    public ReplayDatabaseSpawns(IRenderManager renderManager)
    {
        this.renderManager = renderManager;
    }

    public bool Shown
    {
        get => shown;
        set
        {
            if (shown == value)
                return;
            shown = value;
            var layers = renderManager.RenderLayers;
            for (int i = 0; i < layers.Count; ++i)
            {
                if (layers[i].IsUsed && layers[i].Name.String == SpawnViewer.RenderLayerName)
                    renderManager.ToggleRenderLayer(layers[i].Layer, value);
            }
        }
    }

    /// <summary>They are back when the replay ends.</summary>
    public void Dispose() => Shown = true;
}
