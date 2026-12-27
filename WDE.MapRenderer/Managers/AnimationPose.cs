using System.Runtime.CompilerServices;
using TheMaths;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers;

/// <summary>The animation which is left when another one starts; it stays mixed in until the time runs out.</summary>
public struct AnimationFade
{
    /// <summary>Sequence of the model; <see cref="Body"/> = whatever the whole body plays</summary>
    public int Index;
    public float Time;
    public float Length;
    public bool Loops;
    public float TimeLeft;
    public float Duration;

    public const int Body = -1;

    public bool IsActive => TimeLeft > 0;

    /// <summary>How much of the old animation is still seen</summary>
    public float Weight
    {
        get
        {
            if (TimeLeft <= 0)
                return 0;
            var t = Math.Min(TimeLeft / Duration, 1);
            return t * t * (3 - 2 * t);
        }
    }

    public void Start(int index, float time, float length, bool loops, float duration)
    {
        // a new change early in the previous one: the pose is still mostly the older animation
        if (Weight > 0.5f)
            return;
        Index = index;
        Time = time;
        Length = length;
        Loops = loops;
        TimeLeft = Duration = duration;
    }

    public void Tick(float delta)
    {
        if (TimeLeft <= 0)
            return;
        TimeLeft -= delta;
        Time += delta;
        if (Time > Length)
            Time = Loops && Length > 0 ? Time % Length : Length;
    }
}

/// <summary>Two moments of animations and how they are mixed; what a bone of a skeleton follows.</summary>
internal struct BoneTrack
{
    public int Index;
    public float Time;
    public int FromIndex;
    public float FromTime;
    public float FromWeight;
}

/// <summary>The back and the head turned aside from the legs, e.g. of somebody who runs sideways and looks ahead.</summary>
public readonly struct BodyTwist
{
    // neither turns further than this
    private const float Max = MathF.PI / 4;

    public readonly int SpineBone = -1, HeadBone = -1;
    public readonly Quaternion Spine, Head;

    public BodyTwist(M2AnimationComponentData animation)
    {
        if (animation.SpineTwist != 0)
        {
            SpineBone = animation.Model.SpineBone;
            Spine = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, animation.SpineTwist);
        }
        if (animation.HeadTwist != 0)
        {
            HeadBone = animation.Model.HeadBone;
            Head = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, animation.HeadTwist);
        }
    }

    /// <summary>What the back and what the head does to look aside. Who sits on a mount turns only the head.</summary>
    public static (float Spine, float Head) Split(float angle, bool hasSpine, bool hasHead)
    {
        float spine = hasSpine ? Math.Clamp(angle / 2, -Max, Max) : 0;
        return (spine, hasHead ? Math.Clamp(angle - spine, -Max, Max) : 0);
    }
}

/// <summary>Axes of the camera, in the space of the model whose bones are calculated.</summary>
internal readonly struct CameraAxes
{
    public readonly Vector3 Right;
    public readonly Vector3 Up;
    public readonly Vector3 Back;

    private CameraAxes(Vector3 right, Vector3 up, Vector3 back)
    {
        Right = right;
        Up = up;
        Back = back;
    }

    public static CameraAxes FromView(in Matrix view) => new(
        new Vector3(view.M11, view.M21, view.M31),
        new Vector3(view.M12, view.M22, view.M32),
        new Vector3(view.M13, view.M23, view.M33));

    public CameraAxes ToModelSpace(in Matrix modelToWorld)
    {
        var x = Vectors.Normalize(new Vector3(modelToWorld.M11, modelToWorld.M12, modelToWorld.M13));
        var y = Vectors.Normalize(new Vector3(modelToWorld.M21, modelToWorld.M22, modelToWorld.M23));
        var z = Vectors.Normalize(new Vector3(modelToWorld.M31, modelToWorld.M32, modelToWorld.M33));
        return new CameraAxes(Transform(Right), Transform(Up), Transform(Back));

        Vector3 Transform(Vector3 v) => new(Vector3.Dot(v, x), Vector3.Dot(v, y), Vector3.Dot(v, z));
    }
}

/// <summary>Bones of a model at a moment. Matrices are relative to the model.</summary>
internal static class AnimationPose
{
    public const int RegionCount = 4;
    private const ushort NoGlobalSequence = 0xFFFF;
    private const M2CompBoneFlag BillboardMask = M2CompBoneFlag.spherical_billboard |
                                                 M2CompBoneFlag.cylindrical_billboard_lock_x |
                                                 M2CompBoneFlag.cylindrical_billboard_lock_y |
                                                 M2CompBoneFlag.cylindrical_billboard_lock_z;

    /// <summary>What each <see cref="M2BoneRegion"/> of the skeleton follows</summary>
    public static void GetTracks(M2AnimationComponentData animation, Span<BoneTrack> tracks)
    {
        ref var body = ref tracks[(int)M2BoneRegion.Body];
        body.Index = animation._animInternalIndex;
        body.Time = animation._time;
        body.FromIndex = animation._bodyFade.Index;
        body.FromTime = animation._bodyFade.Time;
        body.FromWeight = animation._bodyFade.Weight;

        ref var upper = ref tracks[(int)M2BoneRegion.UpperBody];
        upper = body;
        if (animation._upperIndex >= 0)
        {
            upper.Index = animation._upperIndex;
            upper.Time = animation._upperTime;
            upper.FromWeight = 0;
        }
        if (animation._upperFade.IsActive)
        {
            bool fromBody = animation._upperFade.Index == AnimationFade.Body;
            upper.FromIndex = fromBody ? body.Index : animation._upperFade.Index;
            upper.FromTime = fromBody ? body.Time : animation._upperFade.Time;
            upper.FromWeight = animation._upperFade.Weight;
        }

        tracks[(int)M2BoneRegion.RightFingers] = upper;
        tracks[(int)M2BoneRegion.LeftFingers] = upper;
        if (animation.ClosedHands != M2Hands.None &&
            animation.Model.GetAnimationIndexByAnimationId((int)M2AnimationType.HandsClosed) is { } closed)
        {
            var fist = new BoneTrack { Index = closed };
            if ((animation.ClosedHands & M2Hands.Right) != 0)
                tracks[(int)M2BoneRegion.RightFingers] = fist;
            if ((animation.ClosedHands & M2Hands.Left) != 0)
                tracks[(int)M2BoneRegion.LeftFingers] = fist;
        }
    }

    public static void CalculateBones(M2 model, ReadOnlySpan<BoneTrack> tracks, float globalTime, in CameraAxes camera, in BodyTwist twist, Span<Matrix> bones)
    {
        var regions = model.BoneRegions;
        for (int bone = 0; bone < bones.Length; ++bone)
        {
            ref readonly var track = ref tracks[regions.IsEmpty ? 0 : regions[bone]];
            int parent = model.bones[bone].parent_bone;
            // parents always come first
            bones[bone] = parent >= 0 && parent < bone
                ? CalculateBone(model, bone, in track, globalTime, in camera, in twist, in bones[parent])
                : CalculateBone(model, bone, in track, globalTime, in camera, in twist, in Identity);
        }
    }

    /// <summary>One bone without the array of all of them; walks up to the root</summary>
    public static Matrix CalculateSingleBone(M2 model, int bone, ReadOnlySpan<BoneTrack> tracks, float globalTime, in CameraAxes camera, in BodyTwist twist)
    {
        var regions = model.BoneRegions;
        ref readonly var track = ref tracks[regions.IsEmpty ? 0 : regions[bone]];
        int parent = model.bones[bone].parent_bone;
        var parentMatrix = parent >= 0 && parent < bone
            ? CalculateSingleBone(model, parent, tracks, globalTime, in camera, in twist)
            : Matrix.Identity;
        return CalculateBone(model, bone, in track, globalTime, in camera, in twist, in parentMatrix);
    }

    private static readonly Matrix Identity = Matrix.Identity;

    private static Matrix CalculateBone(M2 model, int boneIndex, in BoneTrack track, float globalTime, in CameraAxes camera, in BodyTwist twist, in Matrix parent)
    {
        ref readonly var bone = ref model.bones[boneIndex];
        var billboard = bone.flags & BillboardMask;
        bool twisted = boneIndex == twist.SpineBone || boneIndex == twist.HeadBone;
        bool transformed = twisted || (bone.flags & M2CompBoneFlag.transformed) != 0;
        if (!transformed && billboard == 0 && (bone.flags & M2CompBoneFlag.ignoreParentTransformMask) == 0)
            return parent;

        var local = Matrix.Identity;
        if (transformed)
        {
            GetTransform(model, in bone, track.Index, track.Time, globalTime, out var position, out var rotation, out var scale);
            if (track.FromWeight > 0)
            {
                GetTransform(model, in bone, track.FromIndex, track.FromTime, globalTime, out var fromPosition, out var fromRotation, out var fromScale);
                position = Vector3.Lerp(position, fromPosition, track.FromWeight);
                rotation = Quaternion.Slerp(rotation, fromRotation, track.FromWeight);
                scale = Vector3.Lerp(scale, fromScale, track.FromWeight);
            }

            if (twisted)
                rotation = Quaternion.Concatenate(rotation, boneIndex == twist.SpineBone ? twist.Spine : twist.Head);
            local = Matrix.CreateFromQuaternion(rotation);
            if (scale != Vector3.One)
                local *= Matrix.CreateScale(scale);
            // around the pivot
            local.Translation = bone.pivot + position - Vector3.TransformNormal(bone.pivot, local);
        }

        var result = (bone.flags & M2CompBoneFlag.ignoreParentTransformMask) == 0
            ? local * parent
            : local * WithoutIgnoredParts(bone.flags, bone.pivot, in parent);
        if (billboard != 0)
            FaceCamera(billboard, transformed, in local, bone.pivot, in camera, ref result);
        return result;
    }

    private static Matrix WithoutIgnoredParts(M2CompBoneFlag flags, Vector3 pivot, in Matrix parent)
    {
        bool ignoreScale = (flags & M2CompBoneFlag.ignoreParentScale) != 0;
        var result = parent;
        if ((flags & M2CompBoneFlag.ignoreParentRotation) != 0)
        {
            result = ignoreScale
                ? Matrix.Identity
                : Matrix.CreateScale(Row(in parent, 0).Length(), Row(in parent, 1).Length(), Row(in parent, 2).Length());
        }
        else if (ignoreScale)
            SetRows(ref result, Vectors.Normalize(Row(in parent, 0)), Vectors.Normalize(Row(in parent, 1)), Vectors.Normalize(Row(in parent, 2)));

        // the pivot stays where the parent carries it
        result.Translation = (flags & M2CompBoneFlag.ignoreParentTranslate) != 0
            ? Vector3.Zero
            : Vector3.Transform(pivot, parent) - Vector3.TransformNormal(pivot, result);
        return result;
    }

    // turns the bone around its pivot: fully, or only around the axis which is locked
    private static void FaceCamera(M2CompBoneFlag billboard, bool transformed, in Matrix local, Vector3 pivot, in CameraAxes camera, ref Matrix bone)
    {
        var center = Vector3.Transform(pivot, bone);
        Vector3 x = Row(in bone, 0), y = Row(in bone, 1), z = Row(in bone, 2);
        float scaleX = x.Length(), scaleY = y.Length(), scaleZ = z.Length();
        var forward = -camera.Back;

        if ((billboard & M2CompBoneFlag.spherical_billboard) != 0)
        {
            // x of the model looks at the camera
            x = camera.Back;
            y = camera.Right;
            z = camera.Up;
            if (transformed)
            {
                var (cameraX, cameraY, cameraZ) = (x, y, z);
                x = Vectors.Normalize(local.M11 * cameraX + local.M12 * cameraY + local.M13 * cameraZ);
                y = Vectors.Normalize(local.M21 * cameraX + local.M22 * cameraY + local.M23 * cameraZ);
                z = Vectors.Normalize(local.M31 * cameraX + local.M32 * cameraY + local.M33 * cameraZ);
            }
        }
        else if ((billboard & M2CompBoneFlag.cylindrical_billboard_lock_x) != 0)
        {
            x = Vectors.Normalize(x);
            y = Vectors.Normalize(Vector3.Cross(forward, x));
            z = Vector3.Cross(x, y);
        }
        else if ((billboard & M2CompBoneFlag.cylindrical_billboard_lock_y) != 0)
        {
            y = Vectors.Normalize(y);
            x = Vectors.Normalize(Vector3.Cross(y, forward));
            z = Vector3.Cross(x, y);
        }
        else
        {
            z = Vectors.Normalize(z);
            y = Vectors.Normalize(Vector3.Cross(forward, z));
            x = Vector3.Cross(y, z);
        }

        SetRows(ref bone, x * scaleX, y * scaleY, z * scaleZ);
        bone.Translation = center - Vector3.TransformNormal(pivot, bone);
    }

    private static Vector3 Row(in Matrix matrix, int row) => row switch
    {
        0 => new Vector3(matrix.M11, matrix.M12, matrix.M13),
        1 => new Vector3(matrix.M21, matrix.M22, matrix.M23),
        _ => new Vector3(matrix.M31, matrix.M32, matrix.M33)
    };

    private static void SetRows(ref Matrix matrix, Vector3 x, Vector3 y, Vector3 z)
    {
        (matrix.M11, matrix.M12, matrix.M13) = (x.X, x.Y, x.Z);
        (matrix.M21, matrix.M22, matrix.M23) = (y.X, y.Y, y.Z);
        (matrix.M31, matrix.M32, matrix.M33) = (z.X, z.Y, z.Z);
    }

    private static void GetTransform(M2 model, in M2CompBone bone, int sequence, float time, float globalTime,
        out Vector3 position, out Quaternion rotation, out Vector3 scale)
    {
        int translationIndex = sequence, rotationIndex = sequence, scaleIndex = sequence;
        float translationTime = time, rotationTime = time, scaleTime = time;
        ResolveTrackTime(model, bone.translation.global_sequence, globalTime, ref translationIndex, ref translationTime);
        ResolveTrackTime(model, bone.rotation.global_sequence, globalTime, ref rotationIndex, ref rotationTime);
        ResolveTrackTime(model, bone.scale.global_sequence, globalTime, ref scaleIndex, ref scaleTime);
        position = AnimationSystem.GetFirstOrDefault(translationIndex, bone.translation, Vector3.Zero, translationTime, Vector3.Lerp);
        scale = AnimationSystem.GetFirstOrDefault(scaleIndex, bone.scale, Vector3.One, scaleTime, Vector3.Lerp);
        rotation = AnimationSystem.GetFirstOrDefaultQuaternion(rotationIndex, bone.rotation, Quaternion.Identity, rotationTime);
    }

    // a track bound to a global sequence ignores the playing animation: it loops on its own clock
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ResolveTrackTime(M2 m2, ushort globalSequence, float globalTime, ref int index, ref float time)
    {
        if (globalSequence == NoGlobalSequence || globalSequence >= m2.global_loops.Length)
            return;
        var loop = m2.global_loops[globalSequence];
        time = loop == 0 ? 0 : globalTime % loop;
        index = 0;
    }
}
