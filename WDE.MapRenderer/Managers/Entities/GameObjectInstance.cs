using System.Collections;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Interfaces;
using TheEngine.Structures;
using TheMaths;
using WDE.Common.Database;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Entities;

public class GameObjectInstance : WorldObjectInstance
{
    private readonly IGameObjectTemplate? gameObjectTemplate;
    private readonly uint gameObjectDisplayId;
    private readonly float? scaleOverride;
    private M2AnimationComponentData? masterAnimation;
    private float modelScale = 1;
    private bool disposed;

    public GameObjectInstance(IGameContext gameContext,
        IGameObjectTemplate gameObjectTemplate,
        uint? gameObjectDisplayId,
        RenderLayer renderLayer) : base(gameContext, renderLayer)
    {
        this.gameObjectTemplate = gameObjectTemplate;
        this.gameObjectDisplayId = gameObjectDisplayId ?? gameObjectTemplate.DisplayId;
    }

    /// <summary>A gameobject known only by its display id (e.g. sniffed, with no template in the database).</summary>
    public GameObjectInstance(IGameContext gameContext,
        IGameObjectTemplate? gameObjectTemplate,
        uint gameObjectDisplayId,
        float? scale,
        RenderLayer renderLayer) : base(gameContext, renderLayer)
    {
        this.gameObjectTemplate = gameObjectTemplate;
        this.gameObjectDisplayId = gameObjectDisplayId;
        scaleOverride = scale;
    }

    public uint DisplayId => gameObjectDisplayId;

    /// <summary>Object scale (the template size unless overridden); the model's own scale is applied on top.</summary>
    public float Scale
    {
        set
        {
            if (objectEntity == Entity.Empty)
                return;
            gameContext.EntityManager.GetComponent<LocalToWorld>(objectEntity).Scale = modelScale * value * Vector3.One;
            objectEntity.SetDirtyPosition(gameContext.EntityManager);
        }
    }

    /// <summary>GO state as sent by the server: 0 = active (open/used), 1 = ready (closed), 2 = alternative.
    /// Models without the matching animation keep their stand animation.</summary>
    public void SetState(int state, bool playTransition)
    {
        if (masterAnimation == null)
            return;
        var model = masterAnimation.Model;
        var loop = state switch
        {
            0 => M2AnimationType.Opened,
            2 => M2AnimationType.Destroyed,
            _ => M2AnimationType.Closed
        };
        var transition = state switch
        {
            0 => M2AnimationType.Open,
            2 => M2AnimationType.Destroy,
            _ => M2AnimationType.Close
        };
        bool hasLoop = model.GetAnimationIndexByAnimationId((int)loop) != null;
        // an "open" door without an Opened loop holds the last frame of Open; everything else falls back to Stand
        if (!hasLoop && state != 1 && model.GetAnimationIndexByAnimationId((int)transition) != null)
        {
            masterAnimation.SetNewAnimation = (int)transition;
            masterAnimation.Flags = AnimationDataFlags.FallbackHoldsLastFrame;
            masterAnimation.SetNewOneShotAnimation = 0;
            return;
        }
        masterAnimation.SetNewAnimation = hasLoop ? (int)loop : (int)M2AnimationType.Stand;
        masterAnimation.Flags = AnimationDataFlags.None;
        masterAnimation.SetNewOneShotAnimation = playTransition && hasLoop &&
            model.GetAnimationIndexByAnimationId((int)transition) != null ? (int)transition : 0;
    }

    public Quaternion Rotation
    {
        get => gameContext.EntityManager.GetComponent<LocalToWorld>(objectEntity).Rotation;
        set
        {
            gameContext.EntityManager.GetComponent<LocalToWorld>(objectEntity).Rotation = value;
            WorldObjectEntity.SetDirtyPosition(gameContext.EntityManager);
        }
    }

    public Material BaseMaterial { get; private set; } = null!;

    public async ValueTask Load()
    {
        var entityManager = gameContext.EntityManager;
        var archetypes = gameContext.Archetypes;

        var model = await gameContext.MdxManager.LoadGameObjectModel(gameObjectDisplayId);
        
        var m2Instance = model?.Item1;
        var wmoInstance = model?.Item2;

        if ((m2Instance == null || m2Instance.materials.Length <= 0) && (wmoInstance == null || wmoInstance.meshes.Count == 0))
        {
            // lets find some better "placeholder" model
            m2Instance = await gameContext.MdxManager.LoadM2Mesh("world\\arttest\\boxtest\\xyz.m2")!;
        }

        if (disposed)
            return; // disposed while the model was loading

        objectEntity = entityManager.CreateEntity(m2Instance == null ? archetypes.WorldObjectArchetype : archetypes.AnimatedWorldObjectArchetype, gameObjectTemplate?.Name);
        modelScale = m2Instance?.scale ?? 1;
        var objectScale = scaleOverride ?? (gameObjectTemplate is { Size: > 0 } t ? t.Size : 1);
        objectEntity.SetTRS(entityManager, Vector3.Zero, Quaternion.Identity, modelScale * objectScale * Vector3.One);
        objectEntity.SetDirtyPosition(entityManager);
        objectEntity.SetRenderLayer(entityManager, renderLayer);

        if (m2Instance != null)
        {
            mdxInstances.Add(m2Instance);
            var animSystem = gameContext.AnimationSystem;
            var m2Model = m2Instance.model;
            var (boneBase, colorBase, texBase) = animSystem.AllocateAnimationSlots(m2Model);

            masterAnimation = new M2AnimationComponentData(m2Model)
            {
                SetNewAnimation = 0,
                BoneBase = boneBase,
                ColorBase = colorBase,
                TexTransformBase = texBase,
                _boneCache = AnimationSystem.IdentityMatrix(m2Model.bones.Length).ToArray(),
                _colorCache = AnimationSystem.IdentityColors(m2Model).ToArray(),
                _texTransformCache = AnimationSystem.IdentityMatrix(m2Model.texture_transforms.Length + 1).ToArray(),
            };
            entityManager.SetManagedComponent(objectEntity, masterAnimation);
            OwnAnimation(masterAnimation);
            AttachEffects(objectEntity, masterAnimation);
            entityManager.SetManagedComponent(objectEntity, new MdxRenderer(m2Instance) { Owner = objectEntity });

            foreach (var material in m2Instance.materials)
            {
                var ownMaterial = OwnMaterial(material.material); // per-instance copy (dither etc. must not leak onto shared model materials)
                BaseMaterial ??= ownMaterial;
                objectEntity.SetRenderer(entityManager, m2Instance.mesh, material.submesh, ownMaterial,
                    new Int4(
                        material.batch.colorIndex < 0 ? -1 : colorBase + material.batch.colorIndex,
                        material.batch.textureTransformIndex < 0 ? -1 : texBase + material.batch.textureTransformIndex,
                        material.batch.textureTransformIndex2 < 0 ? -1 : texBase + material.batch.textureTransformIndex2,
                        boneBase));
            }
        }
        else if (wmoInstance != null)
        {
            wmoInstances.Add(wmoInstance);
            foreach (var batch in wmoInstance.meshes)
            {
                for (var index = 0; index < batch.Item2.Length; index++)
                {
                    var ownMaterial = OwnMaterial(batch.Item2[index]);
                    BaseMaterial ??= ownMaterial;

                    objectEntity.SetRenderer(entityManager, batch.Item1, index, ownMaterial);
                }
            }
        }

        textEntity = gameContext.UiManager.DrawPersistentWorldText("calibri", new Vector2(0.5f, 0.5f), gameObjectTemplate?.Name ?? "", 0.25f, Matrix.Identity, 50);
        entityManager.SetParent(textEntity, objectEntity);
        entityManager.AddComponent(textEntity, new CopyParentTransform(){Parent = objectEntity});
        entityManager.AddComponent(textEntity, new DirtyPosition(true));
        textEntity.SetRenderLayer(entityManager, renderLayer);
    }

    public override void Dispose()
    {
        if (disposed)
            throw new Exception("Double dispose!");
        disposed = true;
        masterAnimation = null;
        if (objectEntity == Entity.Empty)
            return; // not yet loaded; Load() bails out when it resumes

        var entityManager = gameContext.EntityManager;
        DetachEffects();
        FreeOwnedAnimations();

        // textEntity (and any other attachment) is parented to objectEntity, so destroying it cascades
        entityManager.DestroyEntity(objectEntity);
        objectEntity = Entity.Empty;

        DisposeOwnedMaterials();
    }

    public float Orientation
    {
        get
        {
            var rot = gameContext.EntityManager.GetComponent<LocalToWorld>(objectEntity).Rotation;
            return rot.Angle() * rot.Axis().Z;
        }
    }
}