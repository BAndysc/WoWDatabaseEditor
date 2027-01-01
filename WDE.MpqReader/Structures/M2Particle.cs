using TheMaths;
using WDE.MpqReader.Readers;

namespace WDE.MpqReader.Structures
{
    [Flags]
    public enum M2ParticleFlags : uint
    {
        AffectedByLighting = 0x1,
        TravelUpInWorldSpace = 0x8,
        DoNotTrail = 0x10,              // particles stay in the emitter's space and follow it
        Unlit = 0x20,
        UseBurstMultiplier = 0x40,
        ParticlesInModelSpace = 0x80,
        RandomSpinDirection = 0x200,    // half of the particles turn the other way
        Pinned = 0x400,
        XYQuad = 0x1000,                // flat quad on the XY plane instead of a billboard
        ClampToGround = 0x2000,
        ChooseRandomTexture = 0x10000,
        Head = 0x20000,
        Tail = 0x40000,
        ScaleVaryIndependent = 0x80000,
        PackedLayers = 0x100000,        // since Legion: the channels of the texture are layers, not a colour
        RandomFlipBookStart = 0x200000,
        CompressedGravity = 0x800000,
        BoneGenerator = 0x1000000,
        MultiTexture = 0x10000000,
        ThirdTextureHasColor = 0x40000000 // of a multi-textured emitter; else only its alpha counts
    }

    public enum M2ParticleEmitterType : byte
    {
        Plane = 1,
        Sphere = 2,
        Spline = 3,
        Bone = 4
    }

    /// <summary>Keys over the normalized life of a particle (timestamps 0..1).</summary>
    public readonly struct M2FBlock<T>
    {
        public readonly float[] Times;
        public readonly T[] Keys;

        public M2FBlock(float[] times, T[] keys)
        {
            Times = times;
            Keys = keys;
        }

        public int Length => Keys == null ? 0 : Math.Min(Times.Length, Keys.Length);

        public static M2FBlock<T> Read(IBinaryReader reader, Func<IBinaryReader, T> read)
        {
            var times = reader.ReadArray(r => r.ReadUInt16() / 32767.0f);
            var keys = reader.ReadArray(read);
            return new M2FBlock<T>(times.Raw, keys.Raw);
        }
    }

    public sealed class M2ParticleEmitter
    {
        public const int SizeWrath = 476;
        public const int SizeCata = 492;
        private const uint VersionLegion = 274;

        public int Id;
        public M2ParticleFlags Flags;
        public Vector3 Position;
        public short Bone;
        public ushort Texture;
        public string? GeometryModel;
        public string? RecursionModel;
        public byte BlendingType;
        public M2ParticleEmitterType EmitterType;
        public ushort ParticleColorIndex;
        public bool HasHead;
        public bool HasTail;
        public short TextureTileRotation;
        public ushort TextureRows;
        public ushort TextureColumns;
        public M2Track<float> EmissionSpeed;
        public M2Track<float> SpeedVariation;
        public M2Track<float> VerticalRange;
        public M2Track<float> HorizontalRange;
        public M2Track<float> Gravity;
        public M2Track<float> Lifespan;
        public float LifespanVary;
        public M2Track<float> EmissionRate;
        public float EmissionRateVary;
        public M2Track<float> EmissionAreaLength;
        public M2Track<float> EmissionAreaWidth;
        public M2Track<float> ZSource;
        public M2FBlock<Vector3> ColorTrack;    // 0..255 per channel
        public M2FBlock<float> AlphaTrack;      // 0..1
        public M2FBlock<Vector2> ScaleTrack;
        public Vector2 ScaleVary;
        public M2FBlock<ushort> HeadCellTrack;
        public M2FBlock<ushort> TailCellTrack;
        public float TailLength;
        public float TwinkleSpeed;
        /// <summary>The part of the time in which a particle is seen: less than 1 = it blinks</summary>
        public float TwinklePercent = 1;
        /// <summary>The size of a particle is multiplied by a number between these two, which changes as it lives</summary>
        public float TwinkleScaleMin = 1;
        public float TwinkleScaleMax = 1;
        public float BurstMultiplier;
        public float Drag;
        public float BaseSpin;
        public float BaseSpinVary;
        public float Spin;
        public float SpinVary;
        public Vector3 WindVector;
        public float WindTime;
        public float FollowSpeed1;
        public float FollowScale1;
        public float FollowSpeed2;
        public float FollowScale2;
        public M2Track<byte> EnabledIn;
        /// <summary>The second and the third layer (texture or channel): how many times they fit in a particle, how fast
        /// they slide over it (in textures per second) and how much that speed differs between particles</summary>
        public Vector2 LayerScale = Vector2.One;
        public Vector2 SecondLayerSpeed;
        public Vector2 ThirdLayerSpeed;
        public Vector2 SecondLayerSpeedVary;
        public Vector2 ThirdLayerSpeedVary;
        /// <summary>The texture has three layers in its channels: red is the shape, green and blue slide over it</summary>
        public bool HasPackedLayers;
        // of the models since Legion, which have a chunk with more about their emitters
        public float ColorMultiplier = 1;
        public float AlphaMultiplier = 1;
        /// <summary>What is more transparent than this is not drawn at all: a cloud which is eaten away as it ages</summary>
        public M2FBlock<float> AlphaCutoffTrack;

        /// <summary>Index into M2.textures (multi-textured emitters pack three 5 bit indices, this is the first).</summary>
        public int TextureIndex => (Flags & M2ParticleFlags.MultiTexture) != 0 ? Texture & 0x1F : Texture;

        /// <summary>The second and the third texture of a multi-textured emitter (they are laid over the whole
        /// particle and multiplied with the first), -1 = it has only one.</summary>
        public int SecondTextureIndex => (Flags & M2ParticleFlags.MultiTexture) != 0 ? (Texture >> 5) & 0x1F : -1;
        public int ThirdTextureIndex => (Flags & M2ParticleFlags.MultiTexture) != 0 ? (Texture >> 10) & 0x1F : -1;

        public bool HasLayers => HasPackedLayers || (Flags & M2ParticleFlags.MultiTexture) != 0;

        /// <summary>The longer emitter with multi-texture params: every model newer than version 271 (4.x+),
        /// and older ones that ask for it with global flag 0x200.</summary>
        public static bool IsExtendedLayout(uint m2Version, uint globalFlags) => m2Version > 271 || (globalFlags & 0x200) != 0;

        public static M2ParticleEmitter Read(IBinaryReader reader, bool extendedLayout, in M2Array<M2Sequence> sequences)
        {
            var start = reader.Offset;
            var e = new M2ParticleEmitter();
            e.Id = reader.ReadInt32();
            e.Flags = (M2ParticleFlags)reader.ReadUInt32();
            e.Position = reader.ReadVector3();
            e.Bone = reader.ReadInt16();
            e.Texture = reader.ReadUInt16();
            e.GeometryModel = ReadName(reader);
            e.RecursionModel = ReadName(reader);
            e.BlendingType = reader.ReadByte();
            e.EmitterType = (M2ParticleEmitterType)reader.ReadByte();
            e.ParticleColorIndex = reader.ReadUInt16();
            if (extendedLayout)
            {
                e.LayerScale = new Vector2(reader.ReadByte(), reader.ReadByte()) / 32;
                e.HasTail = (e.Flags & M2ParticleFlags.Tail) != 0;
                e.HasHead = (e.Flags & M2ParticleFlags.Head) != 0 || !e.HasTail;
            }
            else
            {
                reader.ReadByte(); // particleType
                var headOrTail = reader.ReadByte();
                e.HasHead = headOrTail != 1;
                e.HasTail = headOrTail >= 1;
            }
            e.TextureTileRotation = reader.ReadInt16();
            e.TextureRows = reader.ReadUInt16();
            e.TextureColumns = reader.ReadUInt16();
            e.EmissionSpeed = ReadTrack(reader, sequences, r => r.ReadFloat());
            e.SpeedVariation = ReadTrack(reader, sequences, r => r.ReadFloat());
            e.VerticalRange = ReadTrack(reader, sequences, r => r.ReadFloat());
            e.HorizontalRange = ReadTrack(reader, sequences, r => r.ReadFloat());
            e.Gravity = ReadTrack(reader, sequences, r => r.ReadFloat());
            e.Lifespan = ReadTrack(reader, sequences, r => r.ReadFloat());
            e.LifespanVary = reader.ReadFloat();
            e.EmissionRate = ReadTrack(reader, sequences, r => r.ReadFloat());
            e.EmissionRateVary = reader.ReadFloat();
            e.EmissionAreaLength = ReadTrack(reader, sequences, r => r.ReadFloat());
            e.EmissionAreaWidth = ReadTrack(reader, sequences, r => r.ReadFloat());
            e.ZSource = ReadTrack(reader, sequences, r => r.ReadFloat());
            e.ColorTrack = M2FBlock<Vector3>.Read(reader, r => r.ReadVector3());
            e.AlphaTrack = M2FBlock<float>.Read(reader, r => r.ReadUInt16() / 32767.0f);
            e.ScaleTrack = M2FBlock<Vector2>.Read(reader, r => r.ReadVector2());
            e.ScaleVary = reader.ReadVector2();
            e.HeadCellTrack = M2FBlock<ushort>.Read(reader, r => r.ReadUInt16());
            e.TailCellTrack = M2FBlock<ushort>.Read(reader, r => r.ReadUInt16());
            e.TailLength = reader.ReadFloat();
            e.TwinkleSpeed = reader.ReadFloat();
            e.TwinklePercent = reader.ReadFloat();
            e.TwinkleScaleMin = reader.ReadFloat();
            e.TwinkleScaleMax = reader.ReadFloat();
            e.BurstMultiplier = reader.ReadFloat();
            e.Drag = reader.ReadFloat();
            e.BaseSpin = reader.ReadFloat();
            e.BaseSpinVary = reader.ReadFloat();
            e.Spin = reader.ReadFloat();
            e.SpinVary = reader.ReadFloat();
            reader.Offset += 24; // tumble
            e.WindVector = reader.ReadVector3();
            e.WindTime = reader.ReadFloat();
            e.FollowSpeed1 = reader.ReadFloat();
            e.FollowScale1 = reader.ReadFloat();
            e.FollowSpeed2 = reader.ReadFloat();
            e.FollowScale2 = reader.ReadFloat();
            reader.SkipM2Array(); // splinePoints
            e.EnabledIn = ReadTrack(reader, sequences, r => r.ReadByte());
            if (extendedLayout)
            {
                e.SecondLayerSpeed = ReadSpeed(reader);
                e.ThirdLayerSpeed = ReadSpeed(reader);
                e.SecondLayerSpeedVary = ReadSpeed(reader);
                e.ThirdLayerSpeedVary = ReadSpeed(reader);
            }
            reader.Offset = start + (extendedLayout ? SizeCata : SizeWrath);
            return e;
        }

        private static Vector2 ReadSpeed(IBinaryReader reader)
        {
            return new Vector2(Decode(reader.ReadUInt16()), Decode(reader.ReadUInt16()));

            // a bit for the sign, 6 of the whole part and 9 of the fraction
            static float Decode(ushort value) => (value & 0x7FFF) / 512.0f * ((value & 0x8000) != 0 ? -1 : 1);
        }

        /// <summary>Cheap plausibility test of a parsed emitter, used to reject a wrong layout guess.</summary>
        public bool LooksValid(int boneCount, int textureCount)
        {
            if (Bone < -1 || Bone >= Math.Max(boneCount, 1))
                return false;
            if (BlendingType > 7 || (byte)EmitterType > 4)
                return false;
            if (TextureRows > 64 || TextureColumns > 64)
                return false;
            if (float.IsNaN(Position.X) || MathF.Abs(Position.X) > 100000)
                return false;
            return (Flags & M2ParticleFlags.MultiTexture) != 0 || Texture < Math.Max(textureCount, 1);
        }

        private static string? ReadName(IBinaryReader reader)
        {
            var size = reader.ReadInt32();
            var offset = reader.ReadInt32();
            if (size <= 1 || size > 512 || offset <= 0 || offset + size > reader.Size)
                return null;
            var current = reader.Offset;
            reader.Offset = offset;
            Span<char> chars = stackalloc char[size];
            int length = 0;
            for (int i = 0; i < size; ++i)
            {
                var c = (char)reader.ReadByte();
                if (c == 0)
                    break;
                chars[length++] = c;
            }
            reader.Offset = current;
            return length == 0 ? null : new string(chars.Slice(0, length));
        }

        private static readonly Dictionary<(int, int), IBinaryReader> NoExternalAnims = new();

        /// <summary>An effect which has no keys in a sequence does nothing in it. The keys in external .anim files are not read:
        /// those sequences get the keys of standing, the first sequence can be e.g. the death with its explosion.</summary>
        internal static M2Track<T> ReadTrack<T>(IBinaryReader reader, in M2Array<M2Sequence> sequences, Func<IBinaryReader, T> read)
        {
            var track = M2Track<T>.Read(NoExternalAnims, reader, sequences, read);
            int count = Math.Min(Math.Min(track.values.Length, track.timestamps.Length), sequences.Length), standing = 0;
            for (int i = count - 1; i >= 0; --i)
                if (sequences[i].id == 0 && sequences[i].flags.HasFlagFast(M2SequenceFlags.HasEmbeddedAnimationData))
                    standing = i;
            for (int i = 0; i < count; ++i)
                if (!sequences[i].flags.HasFlagFast(M2SequenceFlags.HasEmbeddedAnimationData))
                    (track.values.Raw[i], track.timestamps.Raw[i]) = (track.values[standing], track.timestamps[standing]);
            return track;
        }

        private const int MoreSize = 28;

        /// <summary>The chunk with more about the emitters (EXP2). Broken data changes nothing.</summary>
        /// <param name="reader">the content of the chunk</param>
        /// <param name="emitters">of the model</param>
        public static void ReadMore(IBinaryReader reader, M2ParticleEmitter[] emitters)
        {
            try
            {
                var count = reader.ReadInt32();
                var offset = reader.ReadInt32();
                if (count != emitters.Length || (long)offset + (long)count * MoreSize > reader.Size)
                    return;
                for (int i = 0; i < count; ++i)
                {
                    reader.Offset = offset + i * MoreSize;
                    reader.ReadFloat(); // the source, which the emitter itself has too
                    var color = reader.ReadFloat();
                    var alpha = reader.ReadFloat();
                    var cutoff = M2FBlock<float>.Read(reader, r => r.ReadUInt16() / 32767.0f);
                    emitters[i].ColorMultiplier = color;
                    emitters[i].AlphaMultiplier = alpha;
                    emitters[i].AlphaCutoffTrack = cutoff;
                }
            }
            catch (Exception)
            {
                // the emitters are fine without it
            }
        }

        /// <summary>Reads the emitter array at the reader (count + offset). Never throws: unknown or broken
        /// data gives no emitters.</summary>
        public static M2ParticleEmitter[] ReadArray(IBinaryReader reader, uint m2Version, M2Array<M2Sequence> sequences, int boneCount, int textureCount, uint globalFlags = 0)
        {
            bool extendedLayout = IsExtendedLayout(m2Version, globalFlags);
            var count = reader.ReadInt32();
            var offset = reader.ReadInt32();
            var resume = reader.Offset;
            try
            {
                if (count <= 0 || count > 512 || offset <= 0)
                    return Array.Empty<M2ParticleEmitter>();
                var size = extendedLayout ? SizeCata : SizeWrath;
                if ((long)offset + (long)count * size > reader.Size)
                    return Array.Empty<M2ParticleEmitter>();
                var result = new M2ParticleEmitter[count];
                for (int i = 0; i < count; ++i)
                {
                    reader.Offset = offset + i * size;
                    result[i] = Read(reader, extendedLayout, in sequences);
                    result[i].HasPackedLayers = m2Version >= VersionLegion && (result[i].Flags & (M2ParticleFlags.PackedLayers | M2ParticleFlags.MultiTexture)) == M2ParticleFlags.PackedLayers;
                    if (!result[i].LooksValid(boneCount, textureCount))
                        return Array.Empty<M2ParticleEmitter>();
                }
                return result;
            }
            catch (Exception)
            {
                return Array.Empty<M2ParticleEmitter>();
            }
            finally
            {
                reader.Offset = resume;
            }
        }
    }

    public sealed class M2RibbonEmitter
    {
        public const int Size = 176;

        public int Id;
        public int Bone;
        public Vector3 Position;
        public ushort[] TextureIndices = Array.Empty<ushort>();
        public ushort[] MaterialIndices = Array.Empty<ushort>();
        public M2Track<Vector3> Color;
        public M2Track<Fixed16> Alpha;
        public M2Track<float> HeightAbove;
        public M2Track<float> HeightBelow;
        public float EdgesPerSecond;
        public float EdgeLifetime;
        public float Gravity;
        public ushort TextureRows;
        public ushort TextureColumns;
        public M2Track<ushort> TexSlot;
        public M2Track<byte> Visibility;

        public static M2RibbonEmitter Read(IBinaryReader reader, in M2Array<M2Sequence> sequences)
        {
            var start = reader.Offset;
            var r = new M2RibbonEmitter();
            r.Id = reader.ReadInt32();
            r.Bone = reader.ReadInt32();
            r.Position = reader.ReadVector3();
            r.TextureIndices = reader.ReadArrayUInt16().Raw;
            r.MaterialIndices = reader.ReadArrayUInt16().Raw;
            r.Color = M2ParticleEmitter.ReadTrack(reader, sequences, x => x.ReadVector3());
            r.Alpha = M2ParticleEmitter.ReadTrack(reader, sequences, x => new Fixed16(x.ReadUInt16()));
            r.HeightAbove = M2ParticleEmitter.ReadTrack(reader, sequences, x => x.ReadFloat());
            r.HeightBelow = M2ParticleEmitter.ReadTrack(reader, sequences, x => x.ReadFloat());
            r.EdgesPerSecond = reader.ReadFloat();
            r.EdgeLifetime = reader.ReadFloat();
            r.Gravity = reader.ReadFloat();
            r.TextureRows = reader.ReadUInt16();
            r.TextureColumns = reader.ReadUInt16();
            r.TexSlot = M2ParticleEmitter.ReadTrack(reader, sequences, x => x.ReadUInt16());
            r.Visibility = M2ParticleEmitter.ReadTrack(reader, sequences, x => x.ReadByte());
            reader.Offset = start + Size;
            return r;
        }

        public bool LooksValid(int boneCount, int textureCount)
        {
            if (Bone < -1 || Bone >= Math.Max(boneCount, 1))
                return false;
            if (TextureIndices.Length > 8 || MaterialIndices.Length > 8)
                return false;
            if (float.IsNaN(EdgesPerSecond) || EdgesPerSecond < 0 || EdgesPerSecond > 10000 ||
                float.IsNaN(EdgeLifetime) || EdgeLifetime < 0 || EdgeLifetime > 10000)
                return false;
            foreach (var texture in TextureIndices)
                if (texture >= Math.Max(textureCount, 1))
                    return false;
            return true;
        }

        /// <summary>Reads the ribbon array at the reader (count + offset). Never throws.</summary>
        public static M2RibbonEmitter[] ReadArray(IBinaryReader reader, M2Array<M2Sequence> sequences, int boneCount, int textureCount)
        {
            var count = reader.ReadInt32();
            var offset = reader.ReadInt32();
            var resume = reader.Offset;
            try
            {
                if (count <= 0 || count > 256 || offset <= 0 || (long)offset + (long)count * Size > reader.Size)
                    return Array.Empty<M2RibbonEmitter>();
                var result = new M2RibbonEmitter[count];
                for (int i = 0; i < count; ++i)
                {
                    reader.Offset = offset + i * Size;
                    result[i] = Read(reader, in sequences);
                    if (!result[i].LooksValid(boneCount, textureCount))
                        return Array.Empty<M2RibbonEmitter>();
                }
                return result;
            }
            catch (Exception)
            {
                return Array.Empty<M2RibbonEmitter>();
            }
            finally
            {
                reader.Offset = resume;
            }
        }
    }

    /// <summary>Evaluation of M2 tracks for effects: honours global sequences and the interpolation type,
    /// and falls back to the first sequence when the current one has no keys.</summary>
    public static class M2TrackSampler
    {
        private const ushort NoGlobalSequence = 0xFFFF;

        private static bool Locate<T>(in M2Track<T> track, int sequence, uint time, uint globalTime, M2Array<uint> globalLoops,
            out int sequenceIndex, out int key, out float t)
        {
            sequenceIndex = 0;
            key = 0;
            t = 0;
            if (track.values.Raw == null || track.Length == 0 || track.timestamps.Raw == null)
                return false;
            if (track.global_sequence != NoGlobalSequence)
            {
                if (track.global_sequence < globalLoops.Length)
                {
                    var loop = globalLoops[track.global_sequence];
                    time = loop == 0 ? 0 : globalTime % loop;
                }
                sequence = 0;
            }
            if (sequence < 0 || sequence >= track.Length)
                sequence = 0;
            ref readonly var values = ref track.values[sequence];
            if (values.Length == 0 || sequence >= track.timestamps.Length)
                return false;
            ref readonly var times = ref track.timestamps[sequence];
            sequenceIndex = sequence;
            int count = Math.Min(values.Length, times.Length);
            if (count <= 1 || time <= times[0])
                return count > 0;
            if (time >= times[count - 1])
            {
                key = count - 1;
                return true;
            }
            int lo = 0, hi = count - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (times[mid] <= time)
                    lo = mid;
                else
                    hi = mid;
            }
            key = lo;
            var span = times[hi] - times[lo];
            t = track.interpolation_type == 0 || span == 0 ? 0 : (time - times[lo]) / (float)span;
            return true;
        }

        public static float Float(in M2Track<float> track, int sequence, uint time, uint globalTime, M2Array<uint> globalLoops, float @default)
        {
            if (!Locate(in track, sequence, time, globalTime, globalLoops, out var seq, out var key, out var t))
                return @default;
            ref readonly var values = ref track.values[seq];
            return t == 0 ? values[key] : values[key] + (values[key + 1] - values[key]) * t;
        }

        public static Vector3 Vector(in M2Track<Vector3> track, int sequence, uint time, uint globalTime, M2Array<uint> globalLoops, Vector3 @default)
        {
            if (!Locate(in track, sequence, time, globalTime, globalLoops, out var seq, out var key, out var t))
                return @default;
            ref readonly var values = ref track.values[seq];
            return t == 0 ? values[key] : Vector3.Lerp(values[key], values[key + 1], t);
        }

        public static float Fixed(in M2Track<Fixed16> track, int sequence, uint time, uint globalTime, M2Array<uint> globalLoops, float @default)
        {
            if (!Locate(in track, sequence, time, globalTime, globalLoops, out var seq, out var key, out var t))
                return @default;
            ref readonly var values = ref track.values[seq];
            return t == 0 ? values[key].Value : values[key].Value + (values[key + 1].Value - values[key].Value) * t;
        }

        /// <summary>Step sampled (no interpolation) - flags and texture slots.</summary>
        public static int Step(in M2Track<byte> track, int sequence, uint time, uint globalTime, M2Array<uint> globalLoops, int @default)
        {
            if (!Locate(in track, sequence, time, globalTime, globalLoops, out var seq, out var key, out _))
                return @default;
            return track.values[seq][key];
        }

        public static int Step(in M2Track<ushort> track, int sequence, uint time, uint globalTime, M2Array<uint> globalLoops, int @default)
        {
            if (!Locate(in track, sequence, time, globalTime, globalLoops, out var seq, out var key, out _))
                return @default;
            return track.values[seq][key];
        }

        public static float Sample(in M2FBlock<float> block, float life, float @default)
        {
            int count = block.Length;
            if (count == 0)
                return @default;
            if (count == 1 || life <= block.Times[0])
                return block.Keys[0];
            for (int i = 1; i < count; ++i)
            {
                if (life < block.Times[i])
                {
                    var span = block.Times[i] - block.Times[i - 1];
                    var t = span <= 0 ? 0 : (life - block.Times[i - 1]) / span;
                    return block.Keys[i - 1] + (block.Keys[i] - block.Keys[i - 1]) * t;
                }
            }
            return block.Keys[count - 1];
        }

        public static Vector3 Sample(in M2FBlock<Vector3> block, float life, Vector3 @default)
        {
            int count = block.Length;
            if (count == 0)
                return @default;
            if (count == 1 || life <= block.Times[0])
                return block.Keys[0];
            for (int i = 1; i < count; ++i)
            {
                if (life < block.Times[i])
                {
                    var span = block.Times[i] - block.Times[i - 1];
                    var t = span <= 0 ? 0 : (life - block.Times[i - 1]) / span;
                    return Vector3.Lerp(block.Keys[i - 1], block.Keys[i], t);
                }
            }
            return block.Keys[count - 1];
        }

        public static Vector2 Sample(in M2FBlock<Vector2> block, float life, Vector2 @default)
        {
            int count = block.Length;
            if (count == 0)
                return @default;
            if (count == 1 || life <= block.Times[0])
                return block.Keys[0];
            for (int i = 1; i < count; ++i)
            {
                if (life < block.Times[i])
                {
                    var span = block.Times[i] - block.Times[i - 1];
                    var t = span <= 0 ? 0 : (life - block.Times[i - 1]) / span;
                    return Vector2.Lerp(block.Keys[i - 1], block.Keys[i], t);
                }
            }
            return block.Keys[count - 1];
        }

        /// <summary>Flip book cell: the key at or before the given life (cells never blend).</summary>
        public static int SampleCell(in M2FBlock<ushort> block, float life)
        {
            int count = block.Length;
            if (count == 0)
                return 0;
            int cell = block.Keys[0];
            for (int i = 1; i < count && life >= block.Times[i]; ++i)
                cell = block.Keys[i];
            return cell;
        }

        /// <summary>Gravity of an emitter as a force vector. With the compressed flag the float holds a packed
        /// direction (x, y as signed bytes) and magnitude (signed short) instead of a plain -Z strength.</summary>
        public static Vector3 DecodeGravity(float value, bool compressed)
        {
            if (!compressed)
                return new Vector3(0, 0, -value);
            var bits = BitConverter.SingleToInt32Bits(value);
            float x = (sbyte)(bits & 0xFF) / 128.0f;
            float y = (sbyte)((bits >> 8) & 0xFF) / 128.0f;
            float magnitude = (short)(bits >> 16) * 0.04238648f;
            float z = MathF.Sqrt(MathF.Max(0, 1.0f - (x * x + y * y)));
            if (magnitude < 0)
            {
                z = -z;
                magnitude = -magnitude;
            }
            return new Vector3(x, y, z) * magnitude;
        }
    }
}
