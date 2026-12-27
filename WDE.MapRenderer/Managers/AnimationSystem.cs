using System.Diagnostics;
using System.Runtime.CompilerServices;
using Hexa.NET.ImGui;
using TheEngine;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Interfaces;
using TheEngine.Managers;
using TheEngine.Utils;
using TheMaths;
using WDE.Common.Database;
using WDE.MapRenderer.Managers.Entities;
using WDE.Module.Attributes;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers;

public partial class AnimationSystem
{
    private Stopwatch sw = new();
    public static int MAX_BONES = 8192; // Creature\SlimeGiant\GiantSlime.M2 has 312 bones, but CREATURE\DRUIDTREEFORM\DRUIDTREEFORM.M2 is 723. Not sure what is max now. Let's use some really high value for now.
    private readonly Archetypes archetypes;
    private readonly ICameraManager cameraManager;
    private readonly EmoteStore emoteStore;
    private readonly AnimationDataStore animationDataStore;

    /// <summary>What a color slot of a model takes in the color buffer: the tint and the weights of the textures</summary>
    public const int VectorsPerColorSlot = 2;

    // identity prefix sizes in the global buffers (static entities use offset 0)
    internal static readonly int IdentityBoneCount = MAX_BONES;
    private const int IdentityColorCount = 2048;
    private const int IdentityTexTransformCount = 256;

    // the parts of the global buffers after the identity prefixes
    private readonly SlotRanges _bones = new();
    private readonly SlotRanges _colors = new();
    private readonly SlotRanges _texTransforms = new();
    /// <summary>How long the buffer of bones has to be: the end of the last range which was ever given out. Ranges
    /// which come back are used again, so with a steady scene it stays where it is.</summary>
    public int BoneSlotsEnd => IdentityBoneCount + _bones.End;

    private readonly object _slotsLock = new();

    private readonly IGlobalBuffer<Matrix> _globalBoneBuffer;
    private readonly IGlobalBuffer<Vector4> _globalColorBuffer;
    private readonly IGlobalBuffer<Matrix> _globalTexTransformBuffer;

    private static Matrix[] staticIdentityBones = new Matrix[MAX_BONES];
    private static Vector4[] staticIdentityColors = new Vector4[IdentityColorCount];
    static AnimationSystem()
    {
        for (int i = 0; i < MAX_BONES; ++i)
        {
            staticIdentityBones[i] = Matrix.Identity;
        }
        Array.Fill(staticIdentityColors, Vector4.One);
    }

    private static int GetColorCount(M2 model) => model.ColorSlotCount * VectorsPerColorSlot;

    public static Memory<Vector4> IdentityColors(M2 model) => staticIdentityColors.AsMemory(0, GetColorCount(model));

    public static Memory<Matrix> IdentityMatrix(int count) => staticIdentityBones.AsMemory(0, count);

    /// <summary>
    /// Allocates a contiguous range in each global buffer for one M2 entity.
    /// Thread-safe; call at entity creation time, give it back with <see cref="FreeAnimationSlots"/>.
    /// Static entities (no call here) use BoneBase=0 (identity prefix).
    /// </summary>
    public (int boneBase, int colorBase, int texBase) AllocateAnimationSlots(M2 model)
    {
        lock (_slotsLock)
        {
            // always 1 extra identity slot at the end of the tex-transform range
            return (Take(_bones, model.bones.Length, IdentityBoneCount),
                Take(_colors, GetColorCount(model), IdentityColorCount),
                Take(_texTransforms, model.texture_transforms.Length + 1, IdentityTexTransformCount));
        }

        static int Take(SlotRanges slots, int count, int prefix) => count == 0 ? 0 : prefix + slots.Allocate(count);
    }

    /// <summary>Gives the ranges of a destroyed entity back. Frames in flight have their own copy of the buffers.</summary>
    public void FreeAnimationSlots(M2AnimationComponentData animation)
    {
        lock (_slotsLock)
        {
            if (animation.BoneBase >= IdentityBoneCount)
                _bones.Free(animation.BoneBase - IdentityBoneCount, animation.Model.bones.Length);
            if (animation.ColorBase >= IdentityColorCount)
                _colors.Free(animation.ColorBase - IdentityColorCount, GetColorCount(animation.Model));
            if (animation.TexTransformBase >= IdentityTexTransformCount)
                _texTransforms.Free(animation.TexTransformBase - IdentityTexTransformCount, animation.Model.texture_transforms.Length + 1);
        }
        animation.BoneBase = animation.ColorBase = animation.TexTransformBase = 0;
    }

    public AnimationSystem(Archetypes archetypes,
        ICameraManager cameraManager,
        EmoteStore emoteStore,
        AnimationDataStore animationDataStore,
        IUIManager uiManager,
        EntityInspector entityInspector,
        M2AnimationComponentInspector m2Inspector,
        Engine engine)
    {
        this.archetypes = archetypes;
        this.cameraManager = cameraManager;
        this.emoteStore = emoteStore;
        this.animationDataStore = animationDataStore;
        entityInspector.RegisterInspectorDrawer(m2Inspector);
        // set-3 bindings must match m2.vert: 0 = boneMatrices, 1 = vertexColors, 2 = textureTransforms.
        _globalBoneBuffer = engine.CreateGlobalBuffer<Matrix>(0, IdentityBoneCount + 1024);
        _globalColorBuffer = engine.CreateGlobalBuffer<Vector4>(1, IdentityColorCount + 256);
        _globalTexTransformBuffer = engine.CreateGlobalBuffer<Matrix>(2, IdentityTexTransformCount + 256);
    }

    public static T Get<T>(int IDX, ref readonly M2Track<T> track, T @default, float t, Func<T, T, float, T> lerp)
    {
        if (track.Length == 0)
            return @default;
        if (track.Length <= IDX)
            IDX = 0;
        ref readonly var values = ref track.Values(IDX);
        if (values.Length == 0)
            return @default;
        if (values.Length == 1)
            return values[0];

        ref readonly var timestamps = ref track.Timestamps(IDX);

        int firstIndexGreaterThan = FirstIndexGreaterThan(in timestamps, (uint)t);
        if (firstIndexGreaterThan == 0)
        {
            return values[firstIndexGreaterThan];
        }

        var prev = values[firstIndexGreaterThan - 1];
        var nextValue = values[firstIndexGreaterThan];
        var start = timestamps[firstIndexGreaterThan - 1];
        var end = timestamps[firstIndexGreaterThan];
        var pct = (t - start) / (end - start);
        return lerp(prev, nextValue, pct);
    }
    
    public static T GetFirstOrDefault<T>(int IDX, MutableM2Track<T> track, T def, float t, Func<T, T, float, T> lerp)
    {
        if (track.Length == 0)
            return def;
        if (track.Length <= IDX)
            IDX = 0;
        ref readonly var values = ref track.Values(IDX);
        if (values.Length == 0 || !values.IsLoaded)
            return def;
        if (values.Length == 1)
            return values[0];
            
        ref readonly var timestamps = ref track.Timestamps(IDX);
        
        int firstIndexGreaterThan = FirstIndexGreaterThan(in timestamps, (uint)t);
        if (firstIndexGreaterThan == 0)
        {
            return values[firstIndexGreaterThan];
        }
        
        var prev = values[firstIndexGreaterThan - 1];
        var nextValue = values[firstIndexGreaterThan];
        var start = timestamps[firstIndexGreaterThan - 1];
        var end = timestamps[firstIndexGreaterThan];
        var pct = (t - start) / (end - start);
        return lerp(prev, nextValue, pct);
    }

    private static int FirstIndexGreaterThan(in M2Array<uint> array, uint target)
    {
        if (target >= array[^1])
            return array.Length - 1;

        int st = 0;
        int end = array.Length - 1;
        while(st <= end) {
            int mid = (st + end) / 2;   // or elegant way of st + (end - st) / 2;
            if (array[mid] <= target) {
                st = mid + 1;
            } else { // mid > target
                end = mid - 1;
            }
        }
        return st > array.Length - 1 ? array.Length - 1 : st; // or return end + 1
    }

    private static int FirstIndexGreaterThan(in MutableM2Array<uint> array, uint target)
    {
        if (target >= array[^1])
            return array.Length - 1;

        int st = 0; 
        int end = array.Length - 1; 
        while(st <= end) {
            int mid = (st + end) / 2;   // or elegant way of st + (end - st) / 2; 
            if (array[mid] <= target) {
                st = mid + 1; 
            } else { // mid > target
                end = mid - 1; 
            }
        }
        return st > array.Length - 1 ? array.Length - 1 : st; // or return end + 1
    }

    internal static Quaternion GetFirstOrDefaultQuaternion(int IDX, MutableM2Track<M2CompQuat> track, Quaternion def, float t)
    {
        if (track.Length <= IDX)
            return def;
        ref readonly var values = ref track.Values(IDX);
        if (values.Length == 0 || !values.IsLoaded)
            return def;
        if (values.Length == 1)
            return values[0].Value;

        ref readonly var timestamps = ref track.Timestamps(IDX);

        int firstIndexGreaterThan = FirstIndexGreaterThan(in timestamps, (uint)t);
        if (firstIndexGreaterThan == 0)
        {
            return values[firstIndexGreaterThan].Value;
        }

        var prev = values[firstIndexGreaterThan - 1];
        var nextValue = values[firstIndexGreaterThan];
        var start = timestamps[firstIndexGreaterThan - 1];
        var end = timestamps[firstIndexGreaterThan];
        var pct = (t - start) / (end - start);
        return Quaternion.Slerp(prev.Value, nextValue.Value, pct);
    }

    private static bool AnimationTickTime(float delta, M2AnimationComponentData animation)
    {
        animation._globalTime += delta * MathF.Abs(animation.SpeedModifier);
        if (animation._globalTime > 1e9f)
            animation._globalTime = 0;
        if (animation._currentAnimation == -1)
            return false;

        if (animation.Progress is { } progress)
        {
            animation._time = progress * animation._length;
            return true;
        }

        var step = delta * animation.SpeedModifier;
        animation._bodyFade.Tick(MathF.Abs(step));
        animation._upperFade.Tick(MathF.Abs(step));

        bool oneShot = animation.SetNewOneShotAnimation > 0;
        bool oneShotOnUpperBody = oneShot && animation._currentUpper == animation.SetNewOneShotAnimation;
        if (animation._upperIndex >= 0)
        {
            animation._upperTime += step;
            if (animation._upperTime > animation._upperLength || animation._upperTime < 0)
            {
                if (oneShotOnUpperBody)
                {
                    animation.SetNewOneShotAnimation = 0;
                    animation._upperTime = Math.Clamp(animation._upperTime, 0, animation._upperLength);
                }
                else
                    animation._upperTime = Wrap(animation._upperTime, animation._upperLength);
            }
        }

        if (animation._length == 0)
        {
            animation._time = 0;
            // nothing to wait for
            if (oneShot && !oneShotOnUpperBody)
                animation.SetNewOneShotAnimation = 0;
            return true;
        }

        bool bodyOneShot = oneShot && animation._currentAnimation == animation.SetNewOneShotAnimation;
        var flags = bodyOneShot ? animation.OneShotFlags : animation.Flags;
        if ((flags & AnimationDataFlags.FallbackPlayBackwards) != 0)
            step = -step;
        animation._time += step;
        if (animation._time >= 0 && animation._time <= animation._length)
            return true;

        if (bodyOneShot)
        {
            // stays on its last frame, which the next animation takes over from
            animation.SetNewOneShotAnimation = 0;
            animation._time = Math.Clamp(animation._time, 0, animation._length);
        }
        else if ((flags & AnimationDataFlags.FallbackHoldsLastFrame) != 0)
            animation._time = Math.Clamp(animation._time, 0, animation._length);
        else
        {
            animation._time = Wrap(animation._time, animation._length);
            PlayNextVariation(animation);
        }

        return true;
    }

    private static float Wrap(float time, float length)
    {
        if (length <= 0)
            return 0;
        time %= length;
        return time < 0 ? time + length : time;
    }

    /// <summary>Sequence of the animation in the model, the first variation; its keys are loaded.</summary>
    private static bool TryGetSequence(M2 model, int animationId, out int index)
    {
        index = model.GetAnimationIndexByAnimationId(animationId) ?? -1;
        if (index < 0)
            return false;
        index = ResolveAlias(model, index);
        model.bones.LoadAnimation(index);
        return true;
    }

    private static int ResolveAlias(M2 model, int index)
    {
        for (int step = 0; step < model.sequences.Length; ++step)
        {
            ref readonly var sequence = ref model.sequences[index];
            if (!sequence.flags.HasFlagFast(M2SequenceFlags.IsAlias) || sequence.aliasNext == index || sequence.aliasNext >= model.sequences.Length)
                break;
            index = sequence.aliasNext;
        }
        return index;
    }

    /// <summary>How many times a variation plays before the next one is chosen, the model gives the range.</summary>
    /// <param name="random">0 to 1, without 1</param>
    public static int GetRepeats(uint minimum, uint maximum, float random) =>
        Math.Max(1, (int)(minimum + (maximum - (double)minimum) * random));

    private static int RollRepeats(in M2Sequence sequence) =>
        sequence.replay.maximum <= 1 ? 1 : GetRepeats(sequence.replay.minimum, sequence.replay.maximum, Random.Shared.NextSingle());

    // idle units look around, scratch and so on: every variation has its chance each time the last one played often enough
    private static void PlayNextVariation(M2AnimationComponentData animation)
    {
        if (--animation._repeats > 0)
            return;

        var model = animation.Model;
        if (model.GetAnimationIndexByAnimationId(animation._currentAnimation) is not { } first ||
            model.sequences[first].variationNext < 0)
            return;

        int chosen = first;
        int roll = Random.Shared.Next(short.MaxValue);
        for (int index = first, steps = 0; index >= 0 && index < model.sequences.Length && steps < model.sequences.Length; ++steps)
        {
            ref readonly var sequence = ref model.sequences[index];
            roll -= sequence.frequency;
            if (roll < 0)
            {
                chosen = index;
                break;
            }
            index = sequence.variationNext;
        }

        chosen = ResolveAlias(model, chosen);
        animation._repeats = RollRepeats(in model.sequences[chosen]);
        if (chosen == animation._animInternalIndex || model.sequences[chosen].duration == 0)
            return;
        model.bones.LoadAnimation(chosen);
        animation._bodyFade.Start(animation._animInternalIndex, animation._time, animation._length, true, model.sequences[chosen].BlendTime);
        animation._animInternalIndex = chosen;
        animation._length = model.sequences[chosen].duration;
        animation._time = 0;
    }

    /// <summary>Starts the animations which were asked for since the last time.</summary>
    /// <returns>true when the animation of the body changed</returns>
    private static bool UpdateAnimationData(M2AnimationComponentData animation)
    {
        int body = animation.SetNewAnimation;
        int upper = animation.UpperBodyAnimation;
        int oneShot = animation.SetNewOneShotAnimation;
        if (oneShot > 0)
        {
            if (animation.Model.GetAnimationIndexByAnimationId(oneShot) == null)
                animation.SetNewOneShotAnimation = 0;
            else if (animation.Model.HasUpperBody && (animation.OneShotOnUpperBody || AnimationSplit.IsSplit(body, oneShot)))
                upper = oneShot;
            else
            {
                body = oneShot;
                upper = -1;
            }
        }

        if (animation._currentUpper != upper)
            StartUpperBody(animation, upper);
        if (animation._currentAnimation == body)
            return false;

        if (!TryGetSequence(animation.Model, body, out var index))
        {
            animation._currentAnimation = -1;
            return false;
        }

        ref readonly var sequence = ref animation.Model.sequences[index];
        if (animation._currentAnimation != -1 && animation._posed)
        {
            bool loops = animation._time < animation._length;
            animation._bodyFade.Start(animation._animInternalIndex, animation._time, animation._length, loops, sequence.BlendTime);
        }
        var flags = body == oneShot ? animation.OneShotFlags : animation.Flags;
        animation._animInternalIndex = index;
        animation._length = sequence.duration;
        animation._currentAnimation = body;
        animation._repeats = RollRepeats(in sequence);
        animation._time = (flags & AnimationDataFlags.FallbackPlayBackwards) != 0 ? sequence.duration : 0;
        return true;
    }

    private static void StartUpperBody(M2AnimationComponentData animation, int upper)
    {
        var model = animation.Model;
        int index = -1;
        if (upper >= 0 && (!model.HasUpperBody || !TryGetSequence(model, upper, out index)))
            index = -1;

        float blendTime = index >= 0
            ? model.sequences[index].BlendTime
            : model.sequences.Length > animation._animInternalIndex ? model.sequences[animation._animInternalIndex].BlendTime : 0;
        if (animation._upperIndex >= 0)
            animation._upperFade.Start(animation._upperIndex, animation._upperTime, animation._upperLength,
                animation._upperTime < animation._upperLength, blendTime);
        else if (index >= 0)
            animation._upperFade.Start(AnimationFade.Body, 0, 0, false, blendTime);

        animation._currentUpper = upper;
        animation._upperIndex = index;
        animation._upperTime = 0;
        animation._upperLength = index >= 0 ? model.sequences[index].duration : 0;
    }

    private static Vector3 pivotPoint = new(0.5f, 0.5f, 0);

    private static Matrix AnimationTextureTransform(
        M2 model,
        int animationIndex,
        float time,
        float globalTime,
        ref readonly M2TextureTransform textureTransform
    )
    {
        Matrix transformMat = Matrix.Identity;
        if (textureTransform.rotation.Length > 0)
        {
            int idx = animationIndex;
            float t = time;
            AnimationPose.ResolveTrackTime(model, textureTransform.rotation.global_sequence, globalTime, ref idx, ref t);
            Quaternion quaternionResult = GetFirstOrDefault<Quaternion>(idx,
                textureTransform.rotation,
                Quaternion.Identity,
                t,
                Quaternion.Slerp
            );

            transformMat *= Matrix.CreateTranslation(pivotPoint);
            transformMat *= Matrix.CreateFromQuaternion(quaternionResult);
            transformMat *= Matrix.CreateTranslation(-pivotPoint);
        }

        if (textureTransform.scaling.Length > 0)
        {
            int idx = animationIndex;
            float t = time;
            AnimationPose.ResolveTrackTime(model, textureTransform.scaling.global_sequence, globalTime, ref idx, ref t);
            Vector3 scaleResult = GetFirstOrDefault(
                idx,
                textureTransform.scaling,
                Vector3.One,
                t,
                Vector3.Lerp
            );

            transformMat *= Matrix.CreateTranslation(pivotPoint);
            transformMat *= Matrix.CreateScale(scaleResult);
            transformMat *= Matrix.CreateTranslation(-pivotPoint);
        }

        if (textureTransform.translation.Length > 0)
        {
            int idx = animationIndex;
            float t = time;
            AnimationPose.ResolveTrackTime(model, textureTransform.translation.global_sequence, globalTime, ref idx, ref t);
            Vector3 transVec = GetFirstOrDefault(
                idx,
                textureTransform.translation,
                Vector3.Zero,
                t,
                Vector3.Lerp
            );

            transformMat *= Matrix4x4.CreateTranslation(transVec);
        }
        return transformMat;
    }
    
    // the bones of a part which is worn with a body are those of the body
    private static void CopyBonesOfBody(M2AnimationComponentData part, M2AnimationComponentData body, Span<Matrix> bones)
    {
        var map = part._bonesOfBody;
        if (map == null)
        {
            part._bonesOfBody = map = new int[bones.Length];
            var ofBody = body.Model.bones;
            for (int i = 0; i < map.Length; ++i)
            {
                map[i] = -1;
                int name = part.Model.bones[i].boneNameCRC;
                for (int j = 0; j < ofBody.Length; ++j)
                {
                    if (ofBody[j].boneNameCRC == name)
                    {
                        map[i] = j;
                        break;
                    }
                }
            }
        }
        var posed = body._boneCache;
        for (int i = 0; i < bones.Length; ++i)
            bones[i] = posed != null && map[i] >= 0 && map[i] < posed.Length ? posed[map[i]] : Matrix.Identity;
    }

    private static void CalculateBones(M2AnimationComponentData animation, in Matrix objectMatrix, in CameraAxes camera)
    {
        var bonesLength = animation.Model.bones.Length;
        var bones = animation._boneCache;
        if (bones == null || bones.Length < bonesLength)
            animation._boneCache = bones = new Matrix[bonesLength];

        if (animation.SkinnedBy is { } body)
        {
            CopyBonesOfBody(animation, body, bones.AsSpan(0, bonesLength));
            return;
        }

        Span<BoneTrack> tracks = stackalloc BoneTrack[AnimationPose.RegionCount];
        bool attached = TryGetAttachmentMatrix(animation, tracks, in objectMatrix, in camera, out var attachment);
        var modelToWorld = attached ? attachment * objectMatrix : objectMatrix;
        var axes = camera.ToModelSpace(in modelToWorld);

        if (animation.ClosedHands != M2Hands.None)
            TryGetSequence(animation.Model, (int)M2AnimationType.HandsClosed, out _); // loads the keys
        AnimationPose.GetTracks(animation, tracks);
        var result = bones.AsSpan(0, bonesLength);
        AnimationPose.CalculateBones(animation.Model, tracks, animation._globalTime, in axes, new BodyTwist(animation), result);

        if (attached)
        {
            for (int j = 0; j < result.Length; ++j)
                result[j] *= attachment;
        }
    }

    /// <summary>Place of an item, a rider... on the model it is attached to, which can be attached to another one</summary>
    private static bool TryGetAttachmentMatrix(M2AnimationComponentData animation, Span<BoneTrack> tracks, in Matrix objectMatrix,
        in CameraAxes camera, out Matrix matrix)
    {
        matrix = Matrix.Identity;
        if (!animation.AttachmentType.HasValue || animation.AttachedTo == null)
            return false;

        var attachmentType = animation.AttachmentType.Value;
        var axes = camera.ToModelSpace(in objectMatrix);
        for (var parent = animation.AttachedTo; parent != null; parent = parent.AttachedTo)
        {
            var attachments = parent.Model.attachments;
            for (int index = 0; index < attachments.Length; ++index)
            {
                ref readonly var attachment = ref attachments[index];
                if (attachment.id != attachmentType)
                    continue;
                if (attachment.bone < parent.Model.bones.Length)
                {
                    AnimationPose.GetTracks(parent, tracks);
                    matrix *= Matrix.CreateTranslation(attachment.position) *
                              AnimationPose.CalculateSingleBone(parent.Model, attachment.bone, tracks, parent._globalTime, in axes, new BodyTwist(parent));
                }
                break;
            }
            attachmentType = parent.AttachmentType ?? M2AttachmentType.ItemVisual0;
        }
        return true;
    }

    // tints and opacities, then movement of the textures
    private static void CalculateSurfaces(M2AnimationComponentData animation)
    {
        var model = animation.Model;
        var slots = model.ColorSlots;
        var colorCount = GetColorCount(model);
        var colors = animation._colorCache;
        if (colors == null || colors.Length < colorCount)
            animation._colorCache = colors = new Vector4[colorCount];
        for (int i = 0; i < slots.Length; ++i)
        {
            ref readonly var slot = ref slots[i];
            var tint = Vector4.One;
            if (slot.Color >= 0)
            {
                ref readonly var modelColor = ref model.colors[slot.Color];
                int colorIdx = animation._animInternalIndex, alphaIdx = colorIdx;
                float colorTime = animation._time, alphaTime = colorTime;
                AnimationPose.ResolveTrackTime(model, modelColor.color.global_sequence, animation._globalTime, ref colorIdx, ref colorTime);
                AnimationPose.ResolveTrackTime(model, modelColor.alpha.global_sequence, animation._globalTime, ref alphaIdx, ref alphaTime);
                tint = new Vector4(Get(colorIdx, in modelColor.color, Vector3.One, colorTime, Vector3.Lerp),
                    Get(alphaIdx, in modelColor.alpha, Fixed16.One, alphaTime, Fixed16.Lerp).Value);
            }

            var weights = new Vector4(GetWeight(animation, slot.Weight1), GetWeight(animation, slot.Weight2), GetWeight(animation, slot.Weight3), 1);
            if (slot.WeightInAlpha)
                tint.W *= weights.X;
            tint.W *= animation.Opacity;
            colors[i * VectorsPerColorSlot] = tint;
            colors[i * VectorsPerColorSlot + 1] = weights;
        }

        var transformCount = model.texture_transforms.Length;
        var transforms = animation._texTransformCache;
        if (transforms == null || transforms.Length < transformCount + 1)
            animation._texTransformCache = transforms = new Matrix[transformCount + 1];
        for (int i = 0; i < transformCount; ++i)
            transforms[i] = AnimationTextureTransform(model, animation._animInternalIndex, animation._time, animation._globalTime, in model.texture_transforms[i]);
        transforms[transformCount] = Matrix.Identity;
    }

    private static float GetWeight(M2AnimationComponentData animation, short weight)
    {
        if (weight < 0)
            return 1;
        ref readonly var track = ref animation.Model.textureWeights[weight].weight;
        int index = animation._animInternalIndex;
        float time = animation._time;
        AnimationPose.ResolveTrackTime(animation.Model, track.global_sequence, animation._globalTime, ref index, ref time);
        return Get(index, in track, Fixed16.One, time, Fixed16.Lerp).Value;
    }

    /// <summary>For models which the regular update doesn't animate: they are not in the archetype or far away.</summary>
    public static bool ManualAnimationStep(float delta, M2AnimationComponentData animationData, ref readonly LocalToWorld objectMatrix,
        ref readonly Matrix cameraViewMatrix, bool bonesOnly = false)
    {
        UpdateAnimationData(animationData);
        if (!AnimationTickTime(delta, animationData))
            return false;

        CalculateBones(animationData, objectMatrix.Matrix, CameraAxes.FromView(in cameraViewMatrix));
        if (!bonesOnly)
            CalculateSurfaces(animationData);
        animationData._posed = true;
        animationData._poseSerial++;
        animationData._uploadedSlots = 0;
        return true;
    }

    // nearer than this everything is animated in every frame
    private const float FullRateDistance = 150;
    // further away the poses are computed less often: (distance, milliseconds between two poses)
    private static readonly (float Distance, float Interval)[] ReducedRates = { (300, 33), (500, 66), (800, 125) };
    // a big model is seen from further: a model this many times bigger than a man counts as that many times nearer
    private const float ReferenceSize = 3;
    private const float MaxSizeFactor = 6;

    /// <returns>Milliseconds between two poses, 0 = every frame, infinity = it doesn't move at all</returns>
    private static float GetPoseInterval(float distance, float size)
    {
        distance /= Math.Clamp(size / ReferenceSize, 1, MaxSizeFactor);
        if (distance < FullRateDistance)
            return 0;
        foreach (var rate in ReducedRates)
            if (distance < rate.Distance)
                return rate.Interval;
        return float.PositiveInfinity;
    }

    private float cachedDelta;
    private readonly List<M2AnimationComponentData> partsOfBodies = new();

    public void Update(float delta)
    {
        sw.Restart();
        cachedDelta = delta;

        archetypes.AnimatedEntityArchetype.ParallelForEachRRROOOState<AnimationSystem, RenderEnabledBit, LocalToWorld, M2AnimationComponentData, MeshBounds, DirtyPosition, WorldMeshBounds>(this, static (self, itr, thread, start, end, renderEnabledAccess, localToWorldAccess, animationAccess, meshBoundsAccess, dirtPositionAccess, worldMeshBounds) =>
        {
            float delta = self.cachedDelta;
            var cameraPosition = self.cameraManager.MainCamera.Transform.Position;
            var camera = CameraAxes.FromView(self.cameraManager.MainCamera.ViewMatrix);

            for (int i = start; i < end; ++i)
            {
                if (!renderEnabledAccess[i])
                    continue;

                var animationData = animationAccess[i];
                // very far away nothing moves, but everything has the pose of what it does
                float interval = GetPoseInterval(Vector3.Distance(cameraPosition, localToWorldAccess[i].Position),
                    worldMeshBounds.HasValue ? worldMeshBounds.Value[i].box.Size.Length() : 0);
                bool far = float.IsPositiveInfinity(interval);
                if (far)
                {
                    animationData.SetNewOneShotAnimation = 0;
                    if (animationData._posed && animationData._currentAnimation == animationData.SetNewAnimation && animationData.SkinnedBy == null)
                        continue;
                }

                if (UpdateAnimationData(animationData))
                {
                    var bounds = animationData.Model.sequences[animationData._animInternalIndex].bounds;
                    var bb = new BoundingBox(bounds.extent.min, bounds.extent.max);

                    if (meshBoundsAccess.HasValue)
                        meshBoundsAccess.Value[i].box = bb;

                    if (worldMeshBounds.HasValue)
                        worldMeshBounds.Value[i].box = RenderManager.LocalToWorld((MeshBounds)bb, in localToWorldAccess[i]);

                    if (dirtPositionAccess.HasValue)
                        dirtPositionAccess.Value[i].Enable();
                }

                if (far)
                    animationData._bodyFade = animationData._upperFade = default;

                // a part worn with a body takes the bones of the body after all the bodies have theirs: here its
                // body may be in the middle of its pose, in the hands of another thread
                if (animationData.SkinnedBy != null)
                {
                    AnimationTickTime(delta, animationData);
                    lock (self.partsOfBodies)
                        self.partsOfBodies.Add(animationData);
                    continue;
                }

                float step = delta;
                if (interval > 0 && !far)
                {
                    // not all in the same frame
                    if (animationData._sincePose < 0)
                        animationData._sincePose = interval * (itr[i].Id * 0.618034f % 1);
                    animationData._sincePose += delta;
                    if (animationData._sincePose < interval && animationData._posed)
                        continue;
                    step = animationData._sincePose;
                    animationData._sincePose = 0;
                }
                else
                    animationData._sincePose = -1;

                if (!AnimationTickTime(step, animationData))
                    continue;

                animationData._uploadedSlots = 0;
                animationData._posed = true;
                animationData._poseSerial++;
                CalculateBones(animationData, localToWorldAccess[i].Matrix, in camera);
                CalculateSurfaces(animationData);
            }
        });

        // with the pose of its body and not more often: far away a body has a new pose only a few times a second
        foreach (var part in partsOfBodies)
        {
            var body = part.SkinnedBy!;
            if (part._posed && part._poseOfBody == body._poseSerial)
                continue;
            part._poseOfBody = body._poseSerial;
            part._uploadedSlots = 0;
            part._posed = true;
            CalculateBones(part, default, default);
            CalculateSurfaces(part);
        }
        partsOfBodies.Clear();
        sw.Stop();
    }

    /// <summary>
    /// Copies all per-entity animation caches to the frame-global GPU buffers.
    /// Must be called post-fence (i.e. from the render phase after BeginFrame).
    /// </summary>
    private ref partial struct UploadToGpuJob : IJob
    {
        public Span<Matrix> bonesSpan;
        public Span<Vector4> colorsSpan;
        public Span<Matrix> texSpan;
        public uint slotBit;
        public bool uploadAll;

        private IChunkDataIterator itr;
        private ManagedComponentDataAccess<M2AnimationComponentData> animations;

        public void Execute(int start, int end)
        {
            for (int i = start; i < end; i++)
            {
                var a = animations[i];
                // the managed component is null for entities whose model hasn't loaded yet (they're
                // not render-enabled, so the Update pass skips them too); don't upload those.
                if (a == null || (a._uploadedSlots & slotBit) != 0 && !uploadAll)
                    continue;
                a._uploadedSlots |= slotBit;

                if (a._boneCache != null && a.BoneBase >= IdentityBoneCount)
                    a._boneCache.AsSpan().CopyTo(bonesSpan.Slice(a.BoneBase, a._boneCache.Length));
                if (a._colorCache != null && a.ColorBase >= IdentityColorCount)
                    a._colorCache.AsSpan().CopyTo(colorsSpan.Slice(a.ColorBase, a._colorCache.Length));
                if (a._texTransformCache != null && a.TexTransformBase >= IdentityTexTransformCount)
                    a._texTransformCache.AsSpan().CopyTo(texSpan.Slice(a.TexTransformBase, a._texTransformCache.Length));
            }
        }
    }
    public void UploadToGpu()
    {
        // only the animations which changed since this frame slot was written the last time are copied
        var bonesSpan = _globalBoneBuffer.BeginWrite(IdentityBoneCount + _bones.End, out int frameSlot, out bool bonesLost);
        var colorsSpan = _globalColorBuffer.BeginWrite(IdentityColorCount + _colors.End, out _, out bool colorsLost);
        var texSpan = _globalTexTransformBuffer.BeginWrite(IdentityTexTransformCount + _texTransforms.End, out _, out bool texLost);
        bool uploadAll = bonesLost || colorsLost || texLost;

        if (uploadAll)
        {
            // fill identity prefixes — static entities (BoneBase=0) read from here
            bonesSpan.Slice(0, IdentityBoneCount).Fill(Matrix.Identity);
            colorsSpan.Slice(0, IdentityColorCount).Fill(Vector4.One);
            texSpan.Slice(0, IdentityTexTransformCount).Fill(Matrix.Identity);
        }

        var job = new UploadToGpuJob()
        {
            bonesSpan = bonesSpan,
            colorsSpan = colorsSpan,
            texSpan = texSpan,
            slotBit = 1u << frameSlot,
            uploadAll = uploadAll
        };

        job.Run(archetypes.AnimatedEntityArchetype);
    }

    public unsafe M2AnimationType? GetAnimationType(M2? model, uint? emoteState, uint? standState, AnimTier? animTier)
    {
        M2AnimationType? animationId = null;
        if (emoteState.HasValue && emoteState.Value != 0 && emoteStore.TryGetValue(emoteState.Value, out var emote))
        {
            animationId = (M2AnimationType)emote->AnimId;
        }
        else if (standState.HasValue)
        {
            if (standState.Value == 1)
                animationId = M2AnimationType.SitGround;
            else if (standState.Value == 2)
                animationId = M2AnimationType.SitChairMed;
            else if (standState.Value == 3)
                animationId = M2AnimationType.Sleep;
            else if (standState.Value == 4)
                animationId = M2AnimationType.SitChairLow;
            else if (standState.Value == 5)
                animationId = M2AnimationType.SitChairMed;
            else if (standState.Value == 6)
                animationId = M2AnimationType.SitChairHigh;
            else if (standState.Value == 7)
                animationId = M2AnimationType.Dead;
            else if (standState.Value == 8)
                animationId = M2AnimationType.KneelLoop;
            else if (standState.Value == 9)
                animationId = M2AnimationType.Submerged;
        }

        if (!animationId.HasValue && animTier.HasValue)
        {
            switch (animTier)
            {
                case AnimTier.Ground:
                    animationId = M2AnimationType.Stand;
                    break;
                case AnimTier.Swim:
                    animationId = M2AnimationType.Swim;
                    break;
                case AnimTier.Hover:
                    animationId = M2AnimationType.Hover;
                    break;
                case AnimTier.Fly:
                {
                    if (model?.GetAnimationIndexByAnimationId((int)M2AnimationType.FlyStand) == null)
                        animationId = M2AnimationType.Fly;
                    else
                        animationId = M2AnimationType.FlyStand;
                    break;
                }
                case AnimTier.Submerged:
                    animationId = M2AnimationType.Submerged;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(animTier), animTier, null);
            }
        }

        return animationId;
    }
}
