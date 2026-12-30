using TheEngine;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Structures;
using TheMaths;
using WDE.Common.DBC;
using WDE.Common.MPQ;
using WDE.Common.Utils;
using WDE.MapRenderer.Managers.Entities;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Effects;

/// <summary>
/// Plays spell visual kits on units (models attached to the kit's attachment points) and flies spell
/// missiles from a caster to a target. The spell visual tables load in the background on first use;
/// until then, and for client versions whose tables aren't supported, every call is a no-op.
/// Effect models are pooled per file.
/// </summary>
public sealed class SpellVisualManager : System.IDisposable
{
    private const float MaxDistance = 100;
    private const int MaxActive = 256;
    private const int MaxPooledPerModel = 8;
    private const float MinOneShotMs = 400;
    private const float MaxOneShotMs = 6000;
    private const float FadeMs = 2500;
    private const float MaxMissileMs = 8000;

    private enum EffectStage : byte
    {
        None,
        Appears,
        Stays,
        Goes
    }

    private sealed class ActiveEffect
    {
        public SpellEffectInstance Instance = null!;
        public int Group;
        public WorldObjectInstance? Owner;
        // where the effect is in the tree of the scene: below the one it is on (Host), or with the other effects
        public bool InTree;
        public WorldObjectInstance? Host;
        public int Attachment;
        /// <summary>Of a missile: where it hits its target</summary>
        public SpellVisualPoint TargetPoint;
        public Vector3 Offset;
        public float Yaw;
        public float Scale;
        public Matrix Placement;        // used when there is no owner (or it went away)
        public float RemainingMs;       // PositiveInfinity = until the group is stopped
        public bool DurationFromModel;  // one shot whose length comes from the model once it is loaded
        public bool StaysChecked;       // a model which stays was looked at: has it anything to do while it stays?
        public bool Fading;
        public float FadeRemainingMs;
        // A model which stays can have three animations: it appears (Stand), it is there (Hold), it goes (Decay)
        public EffectStage Stage;
        public float StageRemainingMs;
        public bool LoopsStand;         // the kit says that the standing goes round whatever else the model has
        // missile
        public bool IsMissile;
        public Vector3 From;
        public Vector3 To;
        public WorldObjectInstance? Target;
        public float TravelMs;
        public float ElapsedMs;
        public uint ImpactKit;
        public uint ImpactAreaKit;
        /// <summary>See <see cref="MissileFlight"/></summary>
        public float ArcHeight;
        public bool StaysInPlace;       // a mark on the ground, not turned to where it goes
    }

    private readonly IGameContext gameContext;
    private readonly Engine engine;
    private readonly IGameFiles gameFiles;
    private readonly List<ActiveEffect> active = new();
    private readonly Stack<ActiveEffect> freeRecords = new();
    private readonly Dictionary<RenderLayer, Dictionary<string, Stack<SpellEffectInstance>>> pool = new();
    private SpellVisualData? data;
    private readonly IDatabaseClientFileOpener opener;
    private bool loadRequested;
    private int nextGroup = 1;
    private RenderLayer renderLayer;

    public SpellVisualManager(IGameContext gameContext, Engine engine, IGameFiles gameFiles, IDatabaseClientFileOpener opener)
    {
        this.gameContext = gameContext;
        this.engine = engine;
        this.gameFiles = gameFiles;
        this.opener = opener;
    }

    /// <summary>The visual tables, null while they are still loading.</summary>
    public SpellVisualData? Data
    {
        get
        {
            if (!loadRequested)
            {
                loadRequested = true;
                LoadData().ListenErrors();
            }
            return data;
        }
    }

    public int ActiveCount => active.Count;

    /// <summary>Another one than before = everything was removed at once, see <see cref="Clear"/></summary>
    public int Generation { get; private set; }

    /// <summary>What a unit does as long as the kit is on it, -1 = the kit doesn't say</summary>
    public int GetLastingAnimation(SpellVisualKit kit)
    {
        if (kit.Animation >= 0 || kit.AnimKit == 0 || !gameContext.DbcManager.AnimKitStore.TryGetState(kit.AnimKit, out var state))
            return kit.Animation;
        return state.Body > 0 ? state.Body : state.UpperBody > 0 ? state.UpperBody : -1;
    }

    /// <summary>Is a unit there near enough for effects?</summary>
    public bool IsInReach(Vector3 position) => IsNearCamera(position);

    /// <summary>Speed of effect time against real time: 0 freezes missiles and one shots (paused replay).</summary>
    public float TimeScale { get; set; } = 1;

    /// <summary>Render layer new effects are put on (the replay's layer, so they hide with it).</summary>
    public RenderLayer RenderLayer
    {
        set => renderLayer = value;
    }

    private static readonly string[] ClassicTables = { "Spell", "SpellVisual", "SpellVisualKit", "SpellVisualKitModelAttach", "SpellVisualKitAreaModel", "SpellVisualEffectName", "SpellChainEffects" };

    private async Task LoadData()
    {
        if (!SpellVisualData.IsSupported(gameFiles.WoWVersion))
        {
            data = new SpellVisualData();
            return;
        }
        bool legion = gameFiles.WoWVersion >= GameFilesVersion.Legion_7_3_5;
        var files = new Dictionary<string, byte[]?>();
        foreach (var name in legion ? SpellVisualData.LegionTables : ClassicTables)
        {
            var bytes = await gameFiles.ReadFile($"DBFilesClient\\{name}.{(legion ? "db2" : "dbc")}");
            if (bytes == null)
            {
                files[name] = null;
                continue;
            }
            files[name] = bytes.AsArray().AsSpan(0, bytes.Length).ToArray();
            bytes.Dispose();
        }
        var version = gameFiles.WoWVersion;
        await engine.EnterThreadPool;
        SpellVisualData loaded;
        try
        {
            loaded = legion
                ? SpellVisualData.LoadLegion(name => files.GetValueOrDefault(name) is { } bytes ? opener.OpenWdcInPlace(name, bytes) : null)
                : SpellVisualData.Load(version, name => files.GetValueOrDefault(name));
        }
        catch (Exception e)
        {
            Console.WriteLine("Couldn't load spell visuals: " + e.Message);
            loaded = new SpellVisualData();
        }
        await engine.EnterGameLoop;
        data = loaded;
    }

    /// <summary>Shows the models of a kit on a unit. A looping kit stays until <see cref="StopGroup"/>;
    /// a one shot plays the models' animation once. Returns the group id (0 = nothing was started).</summary>
    /// <param name="kitId">what to show</param>
    /// <param name="unit">who has it</param>
    /// <param name="looping">see above</param>
    /// <param name="layer">to draw it in, null = <see cref="RenderLayer"/></param>
    public int PlayKit(uint kitId, WorldObjectInstance unit, bool looping, RenderLayer? layer = null)
    {
        var tables = Data;
        if (tables == null || !tables.TryGetKit(kitId, out var kit) || kit.Effects.Length == 0)
            return 0;
        if (unit.WorldObjectEntity == Entity.Empty || !IsNearCamera(unit.Position))
            return 0;

        int group = nextGroup++;
        bool any = false;
        for (int i = 0; i < kit.Effects.Length; ++i)
        {
            ref readonly var effect = ref kit.Effects[i];
            if (!tables.TryGetEffectName(effect.EffectName, out var name))
                continue;
            var record = Start(name, layer);
            if (record == null)
                break;
            record.Group = group;
            record.Owner = unit;
            record.Attachment = effect.Attachment;
            record.Offset = effect.Offset;
            record.Yaw = effect.Yaw;
            record.Scale *= effect.Scale;
            record.RemainingMs = looping ? float.PositiveInfinity : MaxOneShotMs;
            record.DurationFromModel = !looping;
            record.LoopsStand = kit.LoopsStand;
            record.Placement = unit.LocalToWorld;
            any = true;
        }
        return any ? group : 0;
    }

    /// <summary>Shows the models of a kit in a place until <see cref="StopGroup"/>. Returns the group id (0 = nothing was started).</summary>
    public int PlayKitAt(uint kitId, in Matrix place, bool once = false)
    {
        var tables = Data;
        if (tables == null || !tables.TryGetKit(kitId, out var kit) || (once && !IsNearCamera(place.Translation)))
            return 0;

        int group = 0;
        foreach (ref readonly var effect in kit.Effects.AsSpan())
        {
            if (!tables.TryGetEffectName(effect.EffectName, out var name) || Start(name) is not { } record)
                continue;
            if (group == 0)
                group = nextGroup++;
            record.Group = group;
            record.LoopsStand = kit.LoopsStand;
            record.Scale *= effect.Scale;
            record.Placement = PlaceMatrix(effect.Offset, effect.Yaw, record.Scale) * place;
            if (once)
            {
                record.LoopsStand = false;
                record.RemainingMs = MaxOneShotMs;
                record.DurationFromModel = true;
            }
        }
        return group;
    }

    /// <summary>Plays the animation of a model once in a place.</summary>
    public void PlayModelAt(SpellVisualEffectName model, in Matrix place)
    {
        if (Start(model) is not { } record)
            return;
        record.RemainingMs = MaxOneShotMs;
        record.DurationFromModel = true;
        record.Placement = PlaceMatrix(default, 0, record.Scale) * place;
    }

    /// <summary>Lets the effects of a group fade out.</summary>
    public void StopGroup(int group)
    {
        if (group == 0)
            return;
        for (int i = 0; i < active.Count; ++i)
        {
            if (active[i].Group == group && !active[i].Fading && active[i].Stage != EffectStage.Goes)
                Stop(active[i]);
        }
    }

    /// <summary>Flies the visual's missile model from the caster to the target (or a position) and plays
    /// the impact kit there on arrival. Without a missile model the impact plays at once.</summary>
    /// <param name="travelTime">how long it flies (ms), 0 = as the speed says</param>
    /// <param name="pitch">the angle in which it starts when it flies in an arc, only with the time</param>
    public void LaunchMissile(SpellVisual visual, float speed, WorldObjectInstance caster, WorldObjectInstance? target, Vector3? destination,
        uint travelTime = 0, float pitch = 0)
    {
        var tables = Data;
        if (tables == null)
            return;
        if (caster.WorldObjectEntity == Entity.Empty)
            return;
        foreach (var more in visual.MoreMissiles)
            LaunchMissile(more, speed, caster, target, destination, travelTime, pitch);
        Launch(tables, visual, speed, AttachmentPoint(caster, visual.MissileFrom), target, destination, travelTime, pitch, false);
    }

    /// <summary>The same from a place, without anybody who casts it. With a time to travel the model is shown for
    /// that long even when it has nowhere to go, e.g. a mark on the ground.</summary>
    public void LaunchMissile(SpellVisual visual, float speed, Vector3 from, WorldObjectInstance? target, Vector3? destination, uint travelTime = 0)
    {
        var tables = Data;
        if (tables == null)
            return;
        foreach (var more in visual.MoreMissiles)
            LaunchMissile(more, speed, from, target, destination, travelTime);
        Launch(tables, visual, speed, from, target, destination, travelTime, 0, travelTime != 0);
    }

    private void Launch(SpellVisualData tables, SpellVisual visual, float speed, Vector3 from, WorldObjectInstance? target, Vector3? destination,
        uint travelTime, float pitch, bool canStay)
    {
        Vector3 to;
        if (target != null && target.WorldObjectEntity != Entity.Empty)
            to = AttachmentPoint(target, visual.MissileTo);
        else if (destination.HasValue)
        {
            to = destination.Value;
            target = null;
        }
        else
            return;

        float distance = Vector3.Distance(from, to);
        if (visual.MissileModel == 0 || (speed <= 0.01f && travelTime == 0) || (distance < 0.5f && !canStay) ||
            !tables.TryGetEffectName(visual.MissileModel, out var name) || !IsNearCamera(from))
        {
            if (target != null)
                PlayKit(visual.ImpactKit, target, false);
            else
                PlayKitAt(visual.ImpactAreaKit, Matrix.CreateTranslation(to), true);
            return;
        }

        var record = Start(name);
        if (record == null)
            return;
        record.IsMissile = true;
        record.TargetPoint = visual.MissileTo;
        record.From = from;
        record.To = to;
        record.Target = target;
        record.TravelMs = MathF.Min(travelTime != 0 ? travelTime : distance / speed * 1000, MaxMissileMs);
        record.ArcHeight = travelTime != 0 ? MissileFlight.ArcHeight(from, to, pitch) : 0;
        record.ElapsedMs = 0;
        record.ImpactKit = visual.ImpactKit;
        record.ImpactAreaKit = visual.ImpactAreaKit;
        record.RemainingMs = float.PositiveInfinity;
        record.StaysInPlace = canStay && target == null && MissileFlight.StaysInPlace(from, to);
        record.Placement = PlaceOfMissile(record);
    }

    private static Matrix PlaceOfMissile(ActiveEffect record)
    {
        float progress = record.ElapsedMs / record.TravelMs;
        return record.StaysInPlace
            ? Matrix.CreateScale(record.Scale) * Matrix.CreateTranslation(Vector3.Lerp(record.From, record.To, Math.Clamp(progress, 0, 1)))
            : MissileFlight.Placement(record.From, record.To, progress, record.ArcHeight, record.Scale);
    }

    /// <summary>Removes everything at once (seek, map change, replay closed).</summary>
    public void Clear()
    {
        ++Generation;
        for (int i = active.Count - 1; i >= 0; --i)
            Release(i);
    }

    public void Update(float deltaMs)
    {
        if (active.Count == 0)
            return;
        deltaMs *= TimeScale;
        for (int i = active.Count - 1; i >= 0; --i)
        {
            var record = active[i];
            var instance = record.Instance;
            if (!record.InTree && instance.WorldObjectEntity != Entity.Empty)
                PutInTree(record);
            if (instance.LoadFailed)
            {
                Release(i);
                continue;
            }
            if (!instance.IsLoaded)
                continue;

            if (record.Fading)
            {
                record.FadeRemainingMs -= deltaMs;
                if (record.FadeRemainingMs <= 0 || !instance.HasLiveParticles)
                {
                    Release(i);
                    continue;
                }
            }
            else if (record.IsMissile)
            {
                record.ElapsedMs += deltaMs;
                if (record.Target != null && record.Target.WorldObjectEntity != Entity.Empty)
                    record.To = AttachmentPoint(record.Target, record.TargetPoint);
                if (record.ElapsedMs >= record.TravelMs)
                {
                    if (record.Target != null && record.Target.WorldObjectEntity != Entity.Empty)
                        PlayKit(record.ImpactKit, record.Target, false);
                    else if (record.Target == null)
                        PlayKitAt(record.ImpactAreaKit, Matrix.CreateTranslation(record.To), true);
                    BeginFade(record);
                    continue;
                }
                record.Placement = PlaceOfMissile(record);
            }
            else
            {
                // A model which is to stay as long as an aura does, but has no animation of standing (only of
                // appearing): played on and on, what was meant to show once flashed above the unit for ever.
                if (!record.StaysChecked && float.IsPositiveInfinity(record.RemainingMs))
                {
                    record.StaysChecked = true;
                    if (instance.Model is { } stays && stays.sequences.Length > 0 && stays.GetAnimationIndexByAnimationId(0) == null)
                        record.DurationFromModel = true;
                    else if (record.LoopsStand)
                    {
                        // the kit wants the standing to go round, whatever else the model has
                    }
                    // The appearing is played once and then the staying goes round: played on and on, the
                    // appearing flashed above the unit for as long as the aura was there.
                    else if (SequenceLength(instance, M2AnimationType.Hold) > 0 && SequenceLength(instance, M2AnimationType.Stand) is var appears and > 0)
                    {
                        record.Stage = EffectStage.Appears;
                        record.StageRemainingMs = appears;
                    }
                    // a standing which is made to end stays as it ended
                    else if (instance.Model is { } model && model.GetAnimationIndexByAnimationId((int)M2AnimationType.Stand) is { } stand &&
                             model.sequences[stand].flags.HasFlagFast(M2SequenceFlags.NonLooping) && instance.Animation is { } standing)
                        standing.Flags |= AnimationDataFlags.FallbackHoldsLastFrame;
                }
                if (record.Stage != EffectStage.None)
                {
                    record.StageRemainingMs -= deltaMs;
                    if (record.StageRemainingMs <= 0 && record.Stage == EffectStage.Appears)
                    {
                        record.Stage = EffectStage.Stays;
                        if (instance.Animation is { } staying)
                            staying.SetNewAnimation = (int)M2AnimationType.Hold;
                    }
                    else if (record.StageRemainingMs <= 0 && record.Stage == EffectStage.Goes)
                    {
                        record.Stage = EffectStage.None;
                        BeginFade(record);
                        continue;
                    }
                }
                if (record.DurationFromModel)
                {
                    record.DurationFromModel = false;
                    var duration = instance.DurationMs;
                    record.RemainingMs = Math.Clamp(duration <= 0 ? MinOneShotMs * 2 : duration, MinOneShotMs, MaxOneShotMs);
                }
                record.RemainingMs -= deltaMs;
                if (record.RemainingMs <= 0)
                {
                    BeginFade(record);
                    continue;
                }
                if (record.Owner != null)
                {
                    // the owner despawned or was disposed: nothing to hang on any more
                    if (record.Owner.WorldObjectEntity == Entity.Empty)
                    {
                        Release(i);
                        continue;
                    }
                    record.Placement = AttachmentMatrix(record.Owner, record.Attachment, record.Offset, record.Yaw, record.Scale);
                }
            }
            instance.SetTransform(in record.Placement);
        }
    }

    // an effect which has an animation of going plays it first
    private void Stop(ActiveEffect record)
    {
        // only what stayed with an aura: an effect of one time ends by itself
        if (float.IsPositiveInfinity(record.RemainingMs) && record.Instance.IsLoaded &&
            SequenceLength(record.Instance, M2AnimationType.Decay) is var length and > 0 && record.Instance.Animation is { } animation)
        {
            record.Stage = EffectStage.Goes;
            // one which goes before it was ever looked at is not taken for one which has just come
            record.StaysChecked = true;
            record.StageRemainingMs = length;
            animation.SetNewAnimation = (int)M2AnimationType.Decay;
            animation.Flags |= AnimationDataFlags.FallbackHoldsLastFrame;
        }
        else
            BeginFade(record);
    }

    private static float SequenceLength(SpellEffectInstance instance, M2AnimationType type)
    {
        return instance.Model is { } model && model.GetAnimationIndexByAnimationId((int)type) is { } index ? model.sequences[index].duration : 0;
    }

    private void BeginFade(ActiveEffect record)
    {
        record.Fading = true;
        record.FadeRemainingMs = FadeMs;
        record.Instance.Emitting = false;
        // a mesh can't fade: it goes at once and takes its particles with it
        if (record.Instance.HasMesh)
            record.FadeRemainingMs = 0;
    }

    // The effects in the tree of the scene: one which is on somebody is below them, the others (and the ones which
    // wait to be used again) are together below one entity.
    private Entity effectsRoot = Entity.Empty;

    private Entity EffectsRoot()
    {
        if (effectsRoot == Entity.Empty)
            effectsRoot = gameContext.EntityManager.CreateEntity(gameContext.EntityManager.NewArchetype(), "Spell effects");
        return effectsRoot;
    }

    private void PutInTree(ActiveEffect record)
    {
        var entity = record.Instance.WorldObjectEntity;
        if (record.Owner != null && record.Owner.TakeIn(entity))
            record.Host = record.Owner;
        else
        {
            // (its owner is not loaded yet: it is moved below it when it is)
            if (record.Owner != null && record.Owner.WorldObjectEntity == Entity.Empty)
                return;
            gameContext.EntityManager.SetParent(entity, EffectsRoot());
        }
        record.InTree = true;
    }

    private Dictionary<string, Stack<SpellEffectInstance>> PoolOf(RenderLayer layer)
    {
        if (!pool.TryGetValue(layer, out var ofLayer))
            pool[layer] = ofLayer = new(StringComparer.OrdinalIgnoreCase);
        return ofLayer;
    }

    private ActiveEffect? Start(SpellVisualEffectName name, RenderLayer? ofLayer = null)
    {
        if (active.Count >= MaxActive)
            return null;
        var layer = ofLayer ?? renderLayer;
        SpellEffectInstance instance;
        if (PoolOf(layer).TryGetValue(SpellEffectInstance.KindOf(name.File, name.Texture), out var stack) && stack.Count > 0)
        {
            instance = stack.Pop();
            instance.Restart();
            instance.Visible = true;
        }
        else
        {
            instance = new SpellEffectInstance(gameContext, name.File, layer, name.Texture);
            instance.Load().AsTask().ListenErrors();
        }
        var record = freeRecords.Count > 0 ? freeRecords.Pop() : new ActiveEffect();
        record.Instance = instance;
        record.InTree = false;
        record.Host = null;
        record.StaysChecked = false;
        record.LoopsStand = false;
        record.Stage = EffectStage.None;
        record.Group = 0;
        record.Owner = null;
        record.Target = null;
        record.Attachment = -1;
        record.Offset = default;
        record.Yaw = 0;
        record.Scale = name.Scale > 0 ? name.Scale : 1;
        record.Placement = Matrix.Identity;
        record.RemainingMs = float.PositiveInfinity;
        record.DurationFromModel = false;
        record.Fading = false;
        record.IsMissile = false;
        record.ImpactKit = 0;
        active.Add(record);
        return record;
    }

    private void Release(int index)
    {
        var record = active[index];
        active[index] = active[^1];
        active.RemoveAt(active.Count - 1);

        var instance = record.Instance;
        // back with the other effects: who it was on doesn't take it along when it goes
        if (record.Host != null && instance.WorldObjectEntity != Entity.Empty)
            record.Host.LetGo(instance.WorldObjectEntity, EffectsRoot());
        record.Host = null;
        record.InTree = false;
        record.Instance = null!;
        record.Owner = null;
        record.Target = null;
        freeRecords.Push(record);

        if (!instance.IsLoaded || instance.LoadFailed)
        {
            instance.Dispose();
            return;
        }
        string key = instance.Kind;
        var ofLayer = PoolOf(instance.Layer);
        if (!ofLayer.TryGetValue(key, out var stack))
            ofLayer[key] = stack = new Stack<SpellEffectInstance>();
        if (stack.Count >= MaxPooledPerModel)
            instance.Dispose();
        else
        {
            instance.Visible = false;
            stack.Push(instance);
        }
    }

    private bool IsNearCamera(Vector3 position)
    {
        var camera = engine.CameraManager.MainCamera.Transform.Position;
        return Vector3.DistanceSquared(camera, position) <= MaxDistance * MaxDistance;
    }

    private static bool TryFindAttachment(M2 model, int attachmentId, out M2Attachment attachment)
    {
        if (attachmentId >= 0)
        {
            for (int i = 0; i < model.attachments.Length; ++i)
            {
                if ((int)model.attachments[i].id == attachmentId)
                {
                    attachment = model.attachments[i];
                    return true;
                }
            }
        }
        attachment = default;
        return false;
    }

    // chest (34) is missing on many old models: the blood/breath points are in the same area
    private static bool TryFindAttachmentWithFallback(M2 model, int attachmentId, out M2Attachment attachment)
    {
        if (TryFindAttachment(model, attachmentId, out attachment))
            return true;
        return attachmentId == (int)M2AttachmentType.Chest &&
               (TryFindAttachment(model, (int)M2AttachmentType.ChestBloodFront, out attachment) ||
                TryFindAttachment(model, (int)M2AttachmentType.Breath, out attachment));
    }

    // where a point of the model is now, relative to the unit
    private static bool TryGetAttachmentMatrix(M2AnimationComponentData animation, int attachmentId, out Matrix place)
    {
        if (attachmentId == (int)M2AttachmentType.VirtualSpellDirected)
        {
            bool hasRight = TryGetAttachmentMatrix(animation, (int)M2AttachmentType.SpellRightHand, out place);
            if (TryGetAttachmentMatrix(animation, (int)M2AttachmentType.SpellLeftHand, out var left))
            {
                place = hasRight ? place with { Translation = (place.Translation + left.Translation) * 0.5f } : left;
                return true;
            }
            // a creature without hands
            return hasRight || TryGetAttachmentMatrix(animation, (int)M2AttachmentType.Chest, out place);
        }
        if (TryFindAttachmentWithFallback(animation.Model, attachmentId, out var attachment) &&
            animation._boneCache is { } bones && attachment.bone >= 0 && attachment.bone < bones.Length)
        {
            place = Matrix.CreateTranslation(attachment.position) * bones[attachment.bone];
            return true;
        }
        place = Matrix.Identity;
        return false;
    }

    private static Matrix PlaceMatrix(Vector3 offset, float yaw, float scale)
    {
        var local = Matrix.CreateScale(scale);
        if (yaw != 0)
            local *= Matrix.CreateRotationZ(yaw);
        if (offset != default)
            local *= Matrix.CreateTranslation(offset);
        return local;
    }

    private Matrix AttachmentMatrix(WorldObjectInstance unit, int attachmentId, Vector3 offset, float yaw, float scale)
    {
        var objectMatrix = unit.LocalToWorld;
        var local = PlaceMatrix(offset, yaw, scale);

        if (unit is CreatureInstance creature && creature.masterAnimation is { } animation &&
            TryGetAttachmentMatrix(animation, attachmentId, out var place))
            return local * place * objectMatrix;
        return local * objectMatrix;
    }

    // textures of chains by the row of SpellChainEffects: the texture (held here, or it is collected and its place
    // given to another) and its index, -1 while it loads or when there is none
    private readonly Dictionary<uint, (TheEngine.Interfaces.ITexture? Texture, int Index)> chainTextures = new();

    /// <summary>Draws a chain (a row of SpellChainEffects) between two units in this frame, between the given
    /// points of their models (-1 = the chest).</summary>
    public void DrawChain(uint chainId, WorldObjectInstance from, WorldObjectInstance to, SpellVisualPoint fromPoint, SpellVisualPoint toPoint, float alpha, double seconds)
    {
        if (Data is not { } tables || !tables.TryGetChain(chainId, out var chain))
            return;
        if (from.WorldObjectEntity == Entity.Empty || to.WorldObjectEntity == Entity.Empty)
            return;
        if (!chainTextures.TryGetValue(chainId, out var texture))
        {
            chainTextures[chainId] = (null, -1);
            LoadChainTexture(chainId, chain.Texture).ListenErrors();
            return;
        }
        if (texture.Index < 0)
            return;
        gameContext.EffectsManager.DrawBeam(AttachmentPoint(from, fromPoint), AttachmentPoint(to, toPoint), in chain, texture.Index, alpha, seconds);
    }

    private async Task LoadChainTexture(uint chainId, FileId file)
    {
        var texture = await gameContext.TextureManager.GetTexture(file, true);
        if (texture == gameContext.TextureManager.EmptyTexture)
            return;
        chainTextures[chainId] = (texture, gameContext.TextureManager.GetBindlessIndex(texture,
            M2Texture.Flags.TextureWrapX | M2Texture.Flags.TextureWrapY));
    }

    private Vector3 AttachmentPoint(WorldObjectInstance unit, SpellVisualPoint point)
    {
        if (unit is CreatureInstance creature && creature.masterAnimation is { } animation)
        {
            if (TryGetAttachmentMatrix(animation, point.Attachment < 0 ? (int)M2AttachmentType.Chest : point.Attachment, out var place))
                return Vector3.Transform(Vector3.Transform(point.Offset, place), unit.LocalToWorld);
            // no such point on the model: the middle of its body
            var box = animation.Model.bounding_box;
            return Vector3.Transform(new Vector3(0, 0, (box.min.Z + box.max.Z) * 0.5f) + point.Offset, unit.LocalToWorld);
        }
        return unit.Position;
    }

    public void Dispose()
    {
        Clear();
        foreach (var stack in pool.Values.SelectMany(static ofLayer => ofLayer.Values))
            while (stack.Count > 0)
                stack.Pop().Dispose();
        pool.Clear();
        // (after the effects themselves: what is below it would be destroyed with it)
        if (effectsRoot != Entity.Empty && gameContext.EntityManager.Exist(effectsRoot))
            gameContext.EntityManager.DestroyEntity(effectsRoot);
        effectsRoot = Entity.Empty;
    }
}
