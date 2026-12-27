using WDE.MpqReader.DBC;
using TheEngine;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Interfaces;
using TheEngine.Rendering;
using TheEngine.Resources;
using TheEngine.Utils;
using TheMaths;
using WDE.Common.Utils;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Effects;

/// <summary>Component of an entity with a model: its particle and ribbon emitters.</summary>
public sealed class M2EffectInstance : IManagedComponentRemoved
{
    internal readonly M2 Model;
    internal readonly M2AnimationComponentData Animation;
    internal readonly M2ParticleEmitterState[] Particles;
    internal readonly M2RibbonEmitterState[] Ribbons;
    // packed bindless index per emitter, -1 until its texture is loaded
    internal readonly int[] ParticleTextures;
    // of multi-textured emitters: -1 = none (or not loaded yet)
    internal readonly int[] ParticleTextures2;
    internal readonly int[] ParticleTextures3;
    internal readonly int[] RibbonTextures;
    internal readonly int[] RibbonBlend;
    // strong references: a bindless index alone doesn't keep the texture alive
    internal readonly ITexture?[] Textures;
    internal bool Detached;
    internal bool HasLiveEffects;
    internal uint GlobalTime;
    internal float GlobalTimeFraction;

    /// <summary>false = no new particles or ribbon edges, what is alive fades out.</summary>
    public bool Emitting = true;

    /// <summary>The owner ticks the animation of this model itself (a model without a mesh is never
    /// picked up by the animation system).</summary>
    public bool ManualAnimation;

    /// <summary>true while a particle or a ribbon edge is still alive.</summary>
    public bool IsAlive => HasLiveEffects;

    internal M2EffectInstance(M2 model, M2AnimationComponentData animation, Entity entity)
    {
        Model = model;
        Animation = animation;
        Particles = new M2ParticleEmitterState[model.particle_emitters.Length];
        ParticleTextures = new int[Particles.Length];
        ParticleTextures2 = new int[Particles.Length];
        ParticleTextures3 = new int[Particles.Length];
        for (int i = 0; i < Particles.Length; ++i)
        {
            Particles[i] = new M2ParticleEmitterState(model.particle_emitters[i], model.global_loops, (uint)(entity.GetHashCode() * 31 + i + 1));
            ParticleTextures[i] = -1;
            ParticleTextures2[i] = -1;
            ParticleTextures3[i] = -1;
        }
        Ribbons = new M2RibbonEmitterState[model.ribbon_emitters.Length];
        RibbonTextures = new int[Ribbons.Length];
        RibbonBlend = new int[Ribbons.Length];
        for (int i = 0; i < Ribbons.Length; ++i)
        {
            var ribbon = model.ribbon_emitters[i];
            Ribbons[i] = new M2RibbonEmitterState(ribbon, model.global_loops);
            RibbonTextures[i] = -1;
            RibbonBlend[i] = ribbon.MaterialIndices.Length > 0 && ribbon.MaterialIndices[0] < model.materials.Length
                ? (int)model.materials[ribbon.MaterialIndices[0]].blending_mode
                : (int)M2Blend.M2BlendAdd;
        }
        Textures = new ITexture?[model.textures.Length];
    }

    /// <summary>Nothing is emitted or loaded anymore.</summary>
    public void OnRemoved(Entity entity)
    {
        Detached = true;
        Clear();
    }

    /// <summary>Drops everything alive (seek, teleport, hide).</summary>
    public void Clear()
    {
        for (int i = 0; i < Particles.Length; ++i)
            Particles[i].Clear();
        for (int i = 0; i < Ribbons.Length; ++i)
            Ribbons[i].Clear();
        HasLiveEffects = false;
    }
}

/// <summary>
/// Simulates and draws the particle and ribbon emitters of all entities with <see cref="M2EffectInstance"/>. Everything is
/// expanded on the CPU into world space quads, grouped by blend mode and drawn with one vertex-pulled
/// draw per blend mode.
/// </summary>
public sealed class M2EffectsManager : IRenderStage
{
    // same radius the animation system animates in
    private const float SimulationDistance = 100;
    private const int BlendModes = 8;

    private readonly Engine engine;
    private readonly IGameContext gameContext;
    // what is alive this frame, collected from the entities by Update
    private readonly List<M2EffectInstance> live = new();
    private readonly EffectQuadBuffer[] buckets = new EffectQuadBuffer[BlendModes];
    private readonly Material?[] materials = new Material?[BlendModes];
    private static readonly Vector4[][] BlendParams = CreateBlendParams();
    private IMesh? dummyMesh;
    private bool registered;

    public string Name => "M2 effects";
    public RenderPoint RenderPoints => RenderPoint.Transparent;

    /// <summary>Quads drawn in the last frame (debug statistics).</summary>
    public int LastQuadCount { get; private set; }
    public int InstanceCount { get; private set; }

    /// <summary>Master switch: off = nothing is simulated or drawn.</summary>
    public bool Enabled { get; set; } = true;

    public M2EffectsManager(Engine engine, IGameContext gameContext, EntityInspector entityInspector)
    {
        this.engine = engine;
        this.gameContext = gameContext;
        for (int i = 0; i < BlendModes; ++i)
            buckets[i] = new EffectQuadBuffer();
        entityInspector.RegisterInspectorDrawer(new M2EffectsInspector());
    }

    private static Vector4[][] CreateBlendParams()
    {
        var result = new Vector4[BlendModes][];
        for (int i = 0; i < BlendModes; ++i)
        {
            // x: how the shader folds alpha into colour for blend modes that don't use source alpha
            float mode = (M2Blend)i switch
            {
                M2Blend.M2BlendNoAlphaAdd => 1,
                M2Blend.M2BlendBlendAdd => 4,
                M2Blend.M2BlendMod => 2,
                M2Blend.M2BlendMod2X => 3,
                _ => 0
            };
            result[i] = new[] { new Vector4(mode, 0, 0, 0) };
        }
        return result;
    }

    /// <summary>Adds the emitters of its model to the entity; null when the model has none.
    /// Textures load in the background, an emitter draws once its texture is there.</summary>
    public M2EffectInstance? Attach(Entity entity, M2AnimationComponentData animation)
    {
        var model = animation.Model;
        if (model.particle_emitters.Length == 0 && model.ribbon_emitters.Length == 0)
            return null;

        var instance = new M2EffectInstance(model, animation, entity);
        gameContext.EntityManager.AddManagedComponent(entity, instance);
        if (!registered)
        {
            registered = true;
            engine.RenderManager.RegisterRenderStage(this);
        }
        LoadTextures(instance).ListenErrors();
        return instance;
    }

    /// <summary>Drops all live particles and trails (e.g. the replay jumped in time).</summary>
    public void ClearAll()
    {
        foreach (var instance in live)
            instance.Clear();
        live.Clear();
    }

    private const M2Texture.Flags Repeated = M2Texture.Flags.TextureWrapX | M2Texture.Flags.TextureWrapY;

    private async Task LoadTextures(M2EffectInstance instance)
    {
        var model = instance.Model;
        for (int i = 0; i < instance.Particles.Length; ++i)
        {
            int textureIndex = model.particle_emitters[i].TextureIndex;
            // the others first: the emitter draws once it has its first
            for (int more = 0; more < 2; ++more)
            {
                int moreIndex = more == 0 ? model.particle_emitters[i].SecondTextureIndex : model.particle_emitters[i].ThirdTextureIndex;
                if (moreIndex < 0 || moreIndex >= model.textures.Length)
                    continue;
                var moreTexture = await LoadTexture(instance, moreIndex);
                if (instance.Detached)
                    return;
                if (moreTexture != null)
                    (more == 0 ? instance.ParticleTextures2 : instance.ParticleTextures3)[i] = gameContext.TextureManager.GetBindlessIndex(moreTexture, Repeated); // it slides
            }
            var texture = await LoadTexture(instance, textureIndex);
            if (instance.Detached)
                return;
            if (texture != null && model.particle_emitters[i].HasPackedLayers)
                instance.ParticleTextures2[i] = instance.ParticleTextures3[i] = gameContext.TextureManager.GetBindlessIndex(texture, Repeated);
            if (texture != null)
                instance.ParticleTextures[i] = gameContext.TextureManager.GetBindlessIndex(texture, model.textures[textureIndex].flags);
        }
        for (int i = 0; i < instance.Ribbons.Length; ++i)
        {
            var indices = model.ribbon_emitters[i].TextureIndices;
            if (indices.Length == 0)
                continue;
            var texture = await LoadTexture(instance, indices[0]);
            if (instance.Detached)
                return;
            if (texture != null)
                instance.RibbonTextures[i] = gameContext.TextureManager.GetBindlessIndex(texture, model.textures[indices[0]].flags);
        }
    }

    private async ValueTask<ITexture?> LoadTexture(M2EffectInstance instance, int textureIndex)
    {
        var model = instance.Model;
        if (textureIndex < 0 || textureIndex >= model.textures.Length)
            return null;
        if (instance.Textures[textureIndex] is { } loaded)
            return loaded;
        ref readonly var definition = ref model.textures[textureIndex];
        // replaceable textures (skins etc.) are not known here
        if (definition.type != M2Texture.TextureType.None)
            return null;
        var file = model.GetTextureFile(textureIndex);
        if (file.FileType == FileId.Type.FileName && file.FileName.ToString().Length == 0)
            return null;
        var texture = await gameContext.TextureManager.GetTexture(file);
        if (texture == gameContext.TextureManager.EmptyTexture)
            return null;
        instance.Textures[textureIndex] = texture;
        return texture;
    }

    public void Update(float deltaMs)
    {
        if (!Enabled)
        {
            ClearAll();
            return;
        }

        var entityManager = gameContext.EntityManager;
        var renderManager = engine.RenderManager;
        var camera = engine.CameraManager.MainCamera;
        var cameraPosition = camera.Transform.Position;
        var viewMatrix = camera.ViewMatrix;
        float deltaSeconds = deltaMs / 1000.0f;
        live.Clear();
        InstanceCount = 0;

        var chunks = entityManager.ArchetypeIterator(gameContext.Archetypes.EffectsArchetype);
        while (chunks.MoveNext())
        {
            var chunk = chunks.Current;
            var instances = chunk.ManagedDataAccess<M2EffectInstance>();
            var renderBits = chunk.DataAccess<RenderEnabledBit>();
            var matrices = chunk.DataAccess<LocalToWorld>();
            for (int i = 0; i < chunk.Length; ++i)
            {
                var instance = instances[i];
                if (instance.Detached)
                    continue;
                InstanceCount++;
                ref var renderBit = ref renderBits[i];
                bool active = !renderBit.IsForceDisabled() &&
                              (renderBit.Layer == 0 || renderManager.IsRenderLayerEnabled(renderBit.Layer)) &&
                              Vector3.DistanceSquared(matrices[i].Position, cameraPosition) <= SimulationDistance * SimulationDistance;
                Update(instance, active, in matrices[i], in viewMatrix, deltaMs, deltaSeconds);
                if (instance.HasLiveEffects)
                    live.Add(instance);
            }
        }
    }

    private static void Update(M2EffectInstance instance, bool active, in LocalToWorld localToWorld, in Matrix viewMatrix, float deltaMs, float deltaSeconds)
    {
        if (!active)
        {
            if (instance.HasLiveEffects)
                instance.Clear();
            return;
        }

        var animation = instance.Animation;
        if (instance.ManualAnimation)
            AnimationSystem.ManualAnimationStep(deltaMs, animation, in localToWorld, in viewMatrix, bonesOnly: true);

        instance.GlobalTimeFraction += deltaMs;
        uint whole = (uint)instance.GlobalTimeFraction;
        instance.GlobalTimeFraction -= whole;
        instance.GlobalTime += whole;
        var state = new EffectAnimationState(
            // nothing is played: as it stands, which is not always the first animation of the model (the first
            // one can be an explosion, whose sparks would then fly for ever)
            animation._currentAnimation == -1 ? instance.Model.GetAnimationIndexByAnimationId((int)M2AnimationType.Stand) ?? 0 : animation._animInternalIndex,
            (uint)MathF.Max(animation._time, 0),
            instance.GlobalTime);

        var bones = animation._boneCache;
        var objectMatrix = localToWorld.Matrix;
        bool anyLive = false;
        for (int e = 0; e < instance.Particles.Length; ++e)
        {
            var particles = instance.Particles[e];
            int bone = particles.Emitter.Bone;
            var matrix = bones != null && bone >= 0 && bone < bones.Length ? bones[bone] * objectMatrix : objectMatrix;
            particles.Update(deltaSeconds, in matrix, in state, instance.Emitting && instance.ParticleTextures[e] >= 0);
            anyLive |= particles.Count > 0;
        }
        for (int r = 0; r < instance.Ribbons.Length; ++r)
        {
            var ribbon = instance.Ribbons[r];
            int bone = ribbon.Emitter.Bone;
            var matrix = bones != null && bone >= 0 && bone < bones.Length ? bones[bone] * objectMatrix : objectMatrix;
            ribbon.Update(deltaSeconds, in matrix, in state, instance.Emitting && instance.RibbonTextures[r] >= 0);
            anyLive |= ribbon.Count > 1;
        }
        instance.HasLiveEffects = anyLive;
    }

    private struct Beam
    {
        public Vector3 From, To;
        public SpellChainEffect Look;
        public int Texture;
        public float Alpha;
        public double Seconds;
    }

    private Beam[] beams = new Beam[16];
    private int beamCount;

    /// <summary>A band between two points in this frame which faces the camera: a chain, a beam. To be called before
    /// the frame is prepared.</summary>
    /// <param name="texture">bindless index of a texture which repeats</param>
    /// <param name="seconds">the time it is shown at, its waves and its texture move with it</param>
    public void DrawBeam(Vector3 from, Vector3 to, in SpellChainEffect look, int texture, float alpha, double seconds)
    {
        if (!registered)
        {
            registered = true;
            engine.RenderManager.RegisterRenderStage(this);
        }
        if (beamCount == beams.Length)
            Array.Resize(ref beams, beams.Length * 2);
        beams[beamCount++] = new Beam { From = from, To = to, Look = look, Texture = texture, Alpha = alpha, Seconds = seconds };
    }

    private void BuildBeams(Vector3 cameraPosition)
    {
        Span<Vector3> buffer = stackalloc Vector3[ChainShape.MaxSegments + 1];
        for (int i = 0; i < beamCount; ++i)
        {
            ref readonly var beam = ref beams[i];
            float length = Vector3.Distance(beam.From, beam.To);
            if (length < 0.001f)
                continue;
            int segments = ChainShape.CountSegments(in beam.Look, length);
            var points = buffer[..(segments + 1)];
            ChainShape.Build(in beam.Look, beam.From, beam.To, beam.Seconds, points);

            int blend = (int)beam.Look.Blend & 7;
            float alphaTest = AlphaTestOf(blend);
            var color = beam.Look.Color with { W = beam.Look.Color.W * beam.Alpha };
            float repeats = ChainShape.TextureRepeats(in beam.Look, length);
            float offset = ChainShape.TextureOffset(in beam.Look, beam.Seconds);
            var side = BeamSide(points, 0, in beam.Look, cameraPosition);
            for (int s = 0; s < segments; ++s)
            {
                var nextSide = BeamSide(points, s + 1, in beam.Look, cameraPosition);
                if (!buckets[blend].TryAdd(out var quad))
                    return;
                float u = s * repeats / segments - offset;
                float nextU = (s + 1) * repeats / segments - offset;
                quad[0] = new EffectVertex { Position = points[s] - side, U = u, V = 1, Color = color, Texture = beam.Texture, AlphaTest = alphaTest };
                quad[1] = new EffectVertex { Position = points[s + 1] - nextSide, U = nextU, V = 1, Color = color, Texture = beam.Texture, AlphaTest = alphaTest };
                quad[2] = new EffectVertex { Position = points[s + 1] + nextSide, U = nextU, V = 0, Color = color, Texture = beam.Texture, AlphaTest = alphaTest };
                quad[3] = new EffectVertex { Position = points[s] + side, U = u, V = 0, Color = color, Texture = beam.Texture, AlphaTest = alphaTest };
                side = nextSide;
            }
        }
    }

    /// <summary>From the middle of a beam to its edge at one of its points, across the look of the camera</summary>
    private static Vector3 BeamSide(ReadOnlySpan<Vector3> points, int point, in SpellChainEffect look, Vector3 cameraPosition)
    {
        var along = points[Math.Min(point + 1, points.Length - 1)] - points[Math.Max(point - 1, 0)];
        var side = Vector3.Cross(along, cameraPosition - points[point]);
        float length = side.Length();
        if (length < 1e-5f)
            return Vector3.Zero;
        return side * (float.Lerp(look.Width, look.EndWidth, point / (float)(points.Length - 1)) * 0.5f / length);
    }

    public void PrepareFrame(ICamera camera)
    {
        for (int i = 0; i < BlendModes; ++i)
            buckets[i].Clear();
        LastQuadCount = 0;
        if (!Enabled)
            beamCount = 0;
        if (beamCount > 0)
        {
            BuildBeams(camera.Transform.Position);
            for (int i = 0; i < BlendModes; ++i)
                LastQuadCount += buckets[i].QuadCount;
        }
        if (live.Count == 0 || !Enabled)
            return;
        LastQuadCount = 0;

        var inverseView = camera.InverseViewMatrix;
        var view = new EffectView(
            Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitX, inverseView)),
            Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, inverseView)),
            camera.Transform.Position);

        foreach (var instance in live)
        {
            for (int e = 0; e < instance.Particles.Length; ++e)
            {
                var particles = instance.Particles[e];
                if (particles.Count == 0 || instance.ParticleTextures[e] < 0)
                    continue;
                int blend = particles.Emitter.BlendingType & 7;
                int firstQuad = buckets[blend].QuadCount;
                particles.BuildQuads(buckets[blend], in view, instance.ParticleTextures[e], AlphaTestOf(blend));
                if (instance.ParticleTextures2[e] >= 0 || instance.ParticleTextures3[e] >= 0)
                    buckets[blend].SetMoreTextures(firstQuad, instance.ParticleTextures2[e], instance.ParticleTextures3[e], LayersOf(particles.Emitter));
            }
            for (int r = 0; r < instance.Ribbons.Length; ++r)
            {
                if (instance.Ribbons[r].Count < 2 || instance.RibbonTextures[r] < 0)
                    continue;
                int blend = instance.RibbonBlend[r] & 7;
                instance.Ribbons[r].BuildQuads(buckets[blend], instance.RibbonTextures[r], AlphaTestOf(blend));
            }
        }
        for (int i = 0; i < BlendModes; ++i)
            LastQuadCount += buckets[i].QuadCount;
    }

    private static EffectLayers LayersOf(M2ParticleEmitter emitter) => emitter.HasPackedLayers ? EffectLayers.Channels :
        (emitter.Flags & M2ParticleFlags.ThirdTextureHasColor) != 0 ? EffectLayers.ThreeColors : EffectLayers.TwoColors;

    private static float AlphaTestOf(int blend) => (M2Blend)blend switch
    {
        M2Blend.M2BlendOpaque => 0.004f,
        M2Blend.M2BlendAlphaKey => 0.5f,
        _ => 0.004f
    };

    public void Render(RenderPoint point, EngineCommandList commandList, ICamera camera)
    {
        if (LastQuadCount == 0)
            return;
        dummyMesh ??= engine.MeshManager.CreateMesh(new Vector3[2], Array.Empty<ushort>());
        for (int blend = 0; blend < BlendModes; ++blend)
        {
            var bucket = buckets[blend];
            if (bucket.QuadCount == 0)
                continue;
            var material = materials[blend] ??= CreateMaterial((M2Blend)blend);
            var quads = commandList.UploadTransientBuffer(bucket.Vertices);
            commandList.SetBuffer("EffectQuads", quads);
            commandList.SetBuffer("EffectParams", commandList.UploadTransientBuffer((ReadOnlySpan<Vector4>)BlendParams[blend]));
            commandList.SetMaterial(material, ShaderPassType.Forward);
            commandList.Draw(dummyMesh, bucket.QuadCount * 6);
        }
    }

    private Material CreateMaterial(M2Blend blend)
    {
        var blending = new Veldrid.BlendAttachmentDescription { BlendEnabled = true, ColorFunction = Veldrid.BlendFunction.Add, AlphaFunction = Veldrid.BlendFunction.Add };
        switch (blend)
        {
            case M2Blend.M2BlendNoAlphaAdd:
                blending.SourceColorFactor = Veldrid.BlendFactor.One;
                blending.DestinationColorFactor = Veldrid.BlendFactor.One;
                break;
            case M2Blend.M2BlendAdd:
                blending.SourceColorFactor = Veldrid.BlendFactor.SourceAlpha;
                blending.DestinationColorFactor = Veldrid.BlendFactor.One;
                break;
            case M2Blend.M2BlendMod:
                blending.SourceColorFactor = Veldrid.BlendFactor.DestinationColor;
                blending.DestinationColorFactor = Veldrid.BlendFactor.Zero;
                break;
            case M2Blend.M2BlendMod2X:
                blending.SourceColorFactor = Veldrid.BlendFactor.DestinationColor;
                blending.DestinationColorFactor = Veldrid.BlendFactor.SourceColor;
                break;
            case M2Blend.M2BlendBlendAdd:
                blending.SourceColorFactor = Veldrid.BlendFactor.One;
                blending.DestinationColorFactor = Veldrid.BlendFactor.InverseSourceAlpha;
                break;
            default:
                blending.SourceColorFactor = Veldrid.BlendFactor.SourceAlpha;
                blending.DestinationColorFactor = Veldrid.BlendFactor.InverseSourceAlpha;
                break;
        }
        // effects never change the alpha of the view texture (it is composited with alpha blending)
        blending.SourceAlphaFactor = Veldrid.BlendFactor.Zero;
        blending.DestinationAlphaFactor = Veldrid.BlendFactor.One;

        var shader = engine.ShaderManager.LoadShader("data/m2_effect.json");
        var pipeline = engine.PipelineManager.CreatePipeline(shader, Veldrid.PrimitiveTopology.TriangleList,
            new Veldrid.GraphicsPipelineDescription
            {
                BlendState = new Veldrid.BlendStateDescription { AttachmentStates = new[] { blending } },
                RasterizerState = Veldrid.RasterizerStateDescription.CullNone,
                // depth tested, never written: effects don't hide each other or the world
                DepthStencilState = new Veldrid.DepthStencilStateDescription(true, false, Veldrid.ComparisonKind.LessEqual)
            }, false);
        return engine.MaterialManager.CreateMaterial(pipeline);
    }

    public void EndFrame()
    {
        // only now: a frame is prepared for every camera which draws it
        beamCount = 0;
    }

    public void Dispose()
    {
        if (registered)
        {
            engine.RenderManager.UnregisterRenderStage(this);
            registered = false;
        }
        live.Clear();
        if (dummyMesh != null)
        {
            engine.MeshManager.DisposeMesh(dummyMesh);
            dummyMesh = null;
        }
    }
}
