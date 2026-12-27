using Hexa.NET.ImGui;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Utils;
using WDE.Common.Utils;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Entities;

/// <summary>What a unit is mounted on. The mount stands where the unit is, the unit sits on it.</summary>
public struct Rider : IComponentData
{
    /// <summary>empty = not mounted</summary>
    public Entity Mount;
    internal uint WantedDisplayId;
}

public sealed class MountSystem
{
    private readonly IGameContext gameContext;
    private readonly IEntityManager entityManager;

    public MountSystem(IGameContext gameContext, IEntityManager entityManager, EntityInspector entityInspector)
    {
        this.gameContext = gameContext;
        this.entityManager = entityManager;
        entityInspector.RegisterInspectorDrawer(new RiderInspector(this));
    }

    /// <summary>null = not mounted</summary>
    public MdxManager.MdxInstance? GetMount(Entity unit)
    {
        var mount = entityManager.GetComponent<Rider>(unit).Mount;
        return mount == Entity.Empty ? null : (MdxManager.MdxInstance)entityManager.GetManagedComponent<ModelResources>(mount).Model;
    }

    /// <param name="displayId">creature display id, 0 = get off</param>
    /// <param name="unit">the rider</param>
    public async ValueTask SetMount(Entity unit, uint displayId)
    {
        entityManager.GetComponent<Rider>(unit).WantedDisplayId = displayId;
        var model = displayId == 0 ? null : await gameContext.MdxManager.LoadCreatureModel(displayId);
        if (model is { materials.Length: 0 })
            model = null; // nobody rides something which can't be seen
        if (entityManager.Exist(unit) && entityManager.GetComponent<Rider>(unit).WantedDisplayId == displayId)
            SetMount(unit, model);
    }

    public void SetMount(Entity unit, MdxManager.MdxInstance? model)
    {
        if (GetMount(unit) == model)
            return;

        var animation = entityManager.GetManagedComponent<M2AnimationComponentData>(unit);
        entityManager.DestroyEntity(entityManager.GetComponent<Rider>(unit).Mount);
        entityManager.GetComponent<Rider>(unit).Mount = Entity.Empty;

        gameContext.UnitTexts.SetMount(unit, model?.model);
        if (model == null)
        {
            ShareVisibility(unit, Entity.Empty);
            animation.AttachedTo = null;
            animation.AttachmentType = null;
            return;
        }

        var (mount, mountAnimation) = gameContext.ModelEntities.CreateAttached(unit, "Mount", model, null, null);
        entityManager.GetComponent<Rider>(unit).Mount = mount;
        ShareVisibility(mount, unit);
        ShareVisibility(unit, mount);

        animation.AttachedTo = mountAnimation;
        animation.AttachmentType = M2AttachmentType.MountMain;
        gameContext.AnimationSystem.Play(animation, M2AnimationType.Mount);
    }

    // the rider is not culled as long as the mount can be seen and the other way around
    private void ShareVisibility(Entity entity, Entity other)
    {
        if (entityManager.HasComponent<ShareRenderEnabledBit>(entity))
            entityManager.GetComponent<ShareRenderEnabledBit>(entity).OtherEntity = other;
        else
            entityManager.AddComponent(entity, new ShareRenderEnabledBit { OtherEntity = other });
    }
}

public sealed class RiderInspector : IRefInspectorDrawer<Rider>
{
    private readonly MountSystem system;
    private int displayId;

    public RiderInspector(MountSystem system)
    {
        this.system = system;
    }

    public void Draw(Entity entity, ref Rider rider)
    {
        ImGui.TextUnformatted(system.GetMount(entity) is { } mount ? $"Mount display id: {mount.displayId}" : "Not mounted");
        ImGui.InputInt("Display id"u8, ref displayId);
        ImGui.SameLine();
        if (ImGui.Button("Set"u8))
            system.SetMount(entity, (uint)Math.Max(0, displayId)).AsTask().ListenErrors();
    }
}
