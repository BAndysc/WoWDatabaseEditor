using System.Runtime.InteropServices;
using TheEngine;
using TheEngine.Components;
using TheEngine.Data;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Interfaces;
using TheEngine.Rendering;
using TheEngine.Resources;
using TheEngine.Utils;
using TheMaths;
using Veldrid;
using WDE.Common.Utils;
using WDE.MpqReader.DBC;

namespace WDE.MapRenderer.Managers.Sky;

/// <summary>
/// Keeps the entities of the sky up to date with the place the camera is in and draws them. Everything is
/// behind the world, so the order of drawing matters: that is why it has its own stage.
/// </summary>
public sealed class SkyManager : IRenderStage
{
    // walking along a border shouldn't load the same model again and again
    private const float KeepUnusedFor = 10_000;
    private const float CoversSky = 0.99f;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct SkyMaterialData
    {
        public Vector4 top;
        public Vector4 middle;
        public Vector4 towardsHorizon;
        public Vector4 horizon;
        public Vector4 justAboveHorizon;
        public Vector4 sunColor;

        public Vector4 cloudsColor1;
        public float timeOfDay; // 0 - midnight, 0.5 - noon, 1 - midnight
        public float timeOfDayHalf; // 0 - noon, 0.5 - midnight, 1 - noon
        public float cloudsDensity;
        public int cloudsTexIndex; // bindless slot of the clouds noise texture
        public Vector4 options; // x: 0 = only a flat color, behind the models of the sky
    }

    private readonly Engine engine;
    private readonly IGameContext gameContext;
    private readonly IEntityManager entityManager;
    private readonly LightingManager lightingManager;
    private readonly TimeManager timeManager;
    private readonly LightSkyboxStore skyboxStore;
    private readonly MdxManager mdxManager;
    private readonly AnimationSystem animationSystem;
    private readonly Archetypes archetypes;

    private readonly IMesh sphere;
    private readonly Material<SkyMaterialData> material;
    // held for its whole lifetime, so its bindless slot stays valid
    private readonly ITexture noiseTexture;

    private readonly Entity skyEntity;
    // entities with a Skybox, in the order they are drawn
    private readonly List<Entity> skyboxes = new();
    private readonly HashSet<uint> loading = new();
    private readonly HashSet<uint> missing = new();
    private readonly SkyboxWeight[] wanted = new SkyboxWeight[BlendedLight.MaxSkyboxes];
    private bool disposed;

    public string Name => "Sky";
    public RenderPoint RenderPoints => RenderPoint.Opaque;

    public SkyManager(Engine engine, IGameContext gameContext, IEntityManager entityManager, LightingManager lightingManager,
        TimeManager timeManager, LightSkyboxStore skyboxStore, MdxManager mdxManager, AnimationSystem animationSystem,
        Archetypes archetypes, EntityInspector entityInspector)
    {
        this.engine = engine;
        this.gameContext = gameContext;
        this.entityManager = entityManager;
        this.lightingManager = lightingManager;
        this.timeManager = timeManager;
        this.skyboxStore = skyboxStore;
        this.mdxManager = mdxManager;
        this.animationSystem = animationSystem;
        this.archetypes = archetypes;

        sphere = engine.MeshManager.CreateMesh(ObjParser.LoadObj("meshes/skysphere.obj").MeshData);
        var pipeline = engine.PipelineManager.CreatePipeline(engine.ShaderManager.LoadShader("data/skybox.json"), PrimitiveTopology.TriangleList, new GraphicsPipelineDescription()
        {
            RasterizerState = RasterizerStateDescription.CullNone,
            DepthStencilState = DepthStencilStateDescription.DepthOnlyLessEqualRead,
            BlendState = BlendStateDescription.SingleDisabled
        }, false);
        material = engine.MaterialManager.CreateMaterial<SkyMaterialData>(pipeline);
        noiseTexture = engine.TextureManager.LoadTexture("textures/noise_512.png");

        skyEntity = entityManager.CreateEntity(archetypes.SkyArchetype, "Sky");
        entityInspector.RegisterInspectorDrawer(new SkyInspector(skyboxStore));
        entityInspector.RegisterInspectorDrawer(new SkyboxInspector());
        engine.RenderManager.RegisterRenderStage(this);
    }

    public void Update(float delta)
    {
        var light = lightingManager.CurrentLight;
        ref var sky = ref entityManager.GetComponent<Sky>(skyEntity);
        if (light.HasLight && !sky.ManualColors)
            sky.SetColors(light);

        int wantedCount = 0;
        if (sky.ManualSkyboxes)
        {
            if (sky.ManualSkybox > 0)
                wanted[wantedCount++] = new SkyboxWeight((uint)sky.ManualSkybox, 1);
        }
        else
        {
            foreach (var skybox in light.Skyboxes)
                wanted[wantedCount++] = skybox;
        }

        for (int i = 0; i < skyboxes.Count; ++i)
            entityManager.GetManagedComponent<Skybox>(skyboxes[i]).Weight = 0;

        int position = 0;
        for (int i = 0; i < wantedCount; ++i)
        {
            int index = FindSkybox(wanted[i].Id);
            if (index < 0)
            {
                Load(wanted[i].Id);
                continue;
            }
            var entity = skyboxes[index];
            entityManager.GetManagedComponent<Skybox>(entity).Weight = wanted[i].Weight;
            position = Math.Min(position, skyboxes.Count - 1);
            if (index != position)
            {
                skyboxes.RemoveAt(index);
                skyboxes.Insert(position, entity);
            }
            position++;
        }

        bool covered = false;
        float timeOfDay = TimeOfDay;
        var place = Matrix.CreateTranslation(engine.CameraManager.MainCamera.Transform.Position);
        for (int i = skyboxes.Count - 1; i >= 0; --i)
        {
            var entity = skyboxes[i];
            var skybox = entityManager.GetManagedComponent<Skybox>(entity);
            skybox.UnusedTime = skybox.Opacity > 0 ? 0 : skybox.UnusedTime + delta;
            if (skybox.UnusedTime > KeepUnusedFor && !skybox.ManualWeight.HasValue)
            {
                Destroy(entity, skybox);
                skyboxes.RemoveAt(i);
                continue;
            }

            entityManager.GetComponent<LocalToWorld>(entity).Matrix = place;
            var animation = entityManager.GetManagedComponent<M2AnimationComponentData>(entity);
            animation.Opacity = skybox.Opacity;
            animation.Progress = skybox.FullDayAnimation ? timeOfDay : null;
            covered |= IsVisible(entity, skybox) && skybox.Opacity > CoversSky && !skybox.CombineWithSky;
        }
        sky.IsCovered = covered;
    }

    private float TimeOfDay => (timeManager.Time.TotalMinutes + timeManager.MinuteFraction) / 1440.0f;

    private bool IsVisible(Entity entity, Skybox skybox) =>
        skybox.Opacity > 0 && !entityManager.GetComponent<RenderEnabledBit>(entity).IsForceDisabled();

    private int FindSkybox(uint id)
    {
        for (int i = 0; i < skyboxes.Count; ++i)
        {
            if (entityManager.GetManagedComponent<Skybox>(skyboxes[i]).Definition.Id == id)
                return i;
        }
        return -1;
    }

    private void Load(uint id)
    {
        if (missing.Contains(id) || !loading.Add(id))
            return;
        LoadAsync(id).ListenErrors();
    }

    private async Task LoadAsync(uint id)
    {
        bool loaded = false;
        try
        {
            if (!skyboxStore.TryGetValue(id, out var definition))
                return;
            var mesh = await mdxManager.LoadM2Mesh(definition.Model);
            var file = await mdxManager.LoadM2File(definition.Model);
            if (disposed || mesh == null || file == null)
                return;
            Create(definition, mesh, file.Value.Item2);
            loaded = true;
        }
        finally
        {
            loading.Remove(id);
            if (!loaded)
                missing.Add(id);
        }
    }

    private void Create(LightSkybox definition, MdxManager.MdxInstance mesh, MpqReader.Structures.M2Skin skin)
    {
        var model = mesh.model;
        var (boneBase, colorBase, textureTransformBase) = animationSystem.AllocateAnimationSlots(model);
        var animation = new M2AnimationComponentData(model)
        {
            SetNewAnimation = model.sequences.Length > 0 ? (int)model.sequences[0].id : 0,
            BoneBase = boneBase,
            ColorBase = colorBase,
            TexTransformBase = textureTransformBase,
            _boneCache = AnimationSystem.IdentityMatrix(model.bones.Length).ToArray(),
            _colorCache = AnimationSystem.IdentityColors(model).ToArray(),
            _texTransformCache = AnimationSystem.IdentityMatrix(model.texture_transforms.Length + 1).ToArray(),
            Opacity = 0
        };
        var skybox = new Skybox(definition, mesh, mdxManager.CreateSkyboxBatches(mesh, in skin, boneBase, colorBase, textureTransformBase));

        var entity = entityManager.CreateEntity(archetypes.SkyboxArchetype, "Skybox " + definition.Id + ": " + GetShortName(definition.Name));
        entityManager.SetParent(entity, skyEntity);
        entityManager.GetComponent<LocalToWorld>(entity).Matrix = Matrix.Identity;
        entityManager.GetComponent<RenderEnabledBit>(entity).ForceDisableCulling(); // always around the camera
        entityManager.SetManagedComponent(entity, animation);
        entityManager.SetManagedComponent(entity, skybox);
        skyboxes.Add(entity);
    }

    private static string GetShortName(string path) => path.Substring(path.LastIndexOf('\\') + 1);

    private void Destroy(Entity entity, Skybox skybox)
    {
        foreach (var batch in skybox.Batches)
            engine.MaterialManager.DisposeMaterial(batch.Material);
        animationSystem.FreeAnimationSlots(entityManager.GetManagedComponent<M2AnimationComponentData>(entity));
        entityManager.DestroyEntity(entity);
    }

    public void PrepareFrame(ICamera camera)
    {
        ref var sky = ref entityManager.GetComponent<Sky>(skyEntity);
        float timeOfDay = TimeOfDay;
        var data = new SkyMaterialData
        {
            top = sky.Top,
            middle = sky.Middle,
            horizon = sky.Horizon,
            towardsHorizon = sky.TowardsHorizon,
            justAboveHorizon = sky.JustAboveHorizon,
            sunColor = sky.Sun,
            cloudsColor1 = sky.Clouds,
            timeOfDay = timeOfDay,
            timeOfDayHalf = (timeOfDay + 0.5f) % 1,
            cloudsDensity = sky.CloudsDensity,
            cloudsTexIndex = engine.TextureManager.GetBindlessIndex(noiseTexture),
            options = new Vector4(sky.IsCovered ? 0 : 1, 0, 0, 0)
        };
        material.SetMaterialData(ref data);
    }

    public void Render(RenderPoint point, EngineCommandList commandList, ICamera camera)
    {
        if (!lightingManager.CurrentLight.HasLight && !entityManager.GetComponent<Sky>(skyEntity).ManualColors)
            return;

        if (!entityManager.GetComponent<RenderEnabledBit>(skyEntity).IsForceDisabled())
        {
            var scale = Matrix.CreateScale(camera.FarClip);
            var inverseScale = Matrix.CreateScale(1 / camera.FarClip);
            commandList.PrepareInstancingData(material, in scale, in inverseScale);
            commandList.SetMaterial(material, ShaderPassType.Forward);
            commandList.DrawIndexed(sphere, 0);
        }

        var place = Matrix.CreateTranslation(camera.Transform.Position);
        var inversePlace = Matrix.CreateTranslation(-camera.Transform.Position);
        for (int i = 0; i < skyboxes.Count; ++i)
        {
            var skybox = entityManager.GetManagedComponent<Skybox>(skyboxes[i]);
            if (!IsVisible(skyboxes[i], skybox))
                continue;
            foreach (ref readonly var batch in skybox.Batches.AsSpan())
            {
                commandList.PrepareInstancingData(batch.Material, in place, in inversePlace, 0, batch.InstanceData);
                commandList.SetMaterial(batch.Material, ShaderPassType.Forward);
                commandList.DrawIndexed(skybox.Model.mesh, batch.SubMesh);
            }
        }
    }

    public void EndFrame()
    {
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        engine.RenderManager.UnregisterRenderStage(this);
        foreach (var entity in skyboxes)
            Destroy(entity, entityManager.GetManagedComponent<Skybox>(entity));
        skyboxes.Clear();
        entityManager.DestroyEntity(skyEntity);
        engine.MeshManager.DisposeMesh(sphere);
        engine.TextureManager.DisposeTexture(noiseTexture);
    }
}
