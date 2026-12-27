using TheEngine;
using System.Text;
using Hexa.NET.ImGui;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Interfaces;
using TheEngine.Utils;
using WDE.Module.Attributes;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Entities;

public class MdxRenderer : IManagedComponentData
{
    public readonly M2 Model;
    // maps a geoset id to an index within the Owner's MeshRenderer array component
    public List<(int geoset, int rendererIndex)> Geosets = new();
    public Entity Owner;
    public readonly FileId ModelFileId;
    public readonly uint DisplayId;

    public MdxRenderer(MdxManager.MdxInstance mdx)
    {
        Model = mdx.model;
        ModelFileId = mdx.fileId;
        DisplayId = mdx.displayId;
    }
}

[AutoRegister]
public class MdxRendererInspector : IInspectorDrawer<MdxRenderer>
{
    private readonly IEntityManager entityManager;
    private readonly IUIManager uiManager;
    private readonly EntityInspector entityInspector;

    public MdxRendererInspector(IEntityManager entityManager,
        IUIManager uiManager,
        EntityInspector entityInspector)
    {
        this.entityManager = entityManager;
        this.uiManager = uiManager;
        this.entityInspector = entityInspector;
    }

    public byte[] ModelBufferString = new byte[256];

    public unsafe void Draw(MdxRenderer component)
    {
        Encoding.ASCII.GetBytes(component.ModelFileId.ToString(), ModelBufferString);
        fixed (byte* ptr = &ModelBufferString[0])
        {
            ImGui.InputText("Model: \0"u8, ptr, (uint)ModelBufferString.Length);
        }
        ImGuiEx.Text($"Display ID: {component.DisplayId}");
        if (component.Owner != Entity.Empty && component.Geosets.Count > 0)
        {
            var renderers = entityManager.GetArrayComponents<MeshRenderer>(component.Owner);
            var groupedGeosets = component.Geosets.GroupBy(x => x.geoset).OrderBy(x => x.Key).ToList();
            foreach (var group in groupedGeosets)
            {
                var geoset = group.Key;
                var isRendered = !renderers[group.First().rendererIndex].Hidden;
                if (ImGui.Checkbox($"Geoset {geoset}", ref isRendered))
                {
                    foreach (var (_, rendererIndex) in group)
                    {
                        renderers[rendererIndex].Hidden = !isRendered;
                    }
                }
            }
        }

        if (ImGui.CollapsingHeader("M2"u8))
        {
            entityInspector.DrawInspector(component.Model);
        }
    }
}
