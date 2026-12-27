using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using TheMaths;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Effects;

/// <summary>One corner of an effect quad as the shader reads it (3 x vec4).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct EffectVertex
{
    public Vector3 Position;
    public float U;
    public Vector4 Color;
    public float V;
    public int Texture;         // packed bindless index
    public float AlphaTest;     // fragments below are discarded
    public EffectLayers Layers;
    // packed bindless index + 1 of the textures which are multiplied with the first, 0 = none
    public int Texture2;
    public int Texture3;
    // where on them the corner is
    public uint UV2;
    public uint UV3;

    /// <summary>0 to 16 in 16 bits each</summary>
    public static uint PackUV(Vector2 uv)
    {
        uint u = (uint)(Math.Clamp(uv.X / 16, 0, 1) * 65535 + 0.5f);
        uint v = (uint)(Math.Clamp(uv.Y / 16, 0, 1) * 65535 + 0.5f);
        return u | v << 16;
    }
}

/// <summary>What the second and the third texture do with the first</summary>
public enum EffectLayers
{
    /// <summary>Multiplied, but the third only with its alpha</summary>
    TwoColors,
    /// <summary>All are multiplied</summary>
    ThreeColors,
    /// <summary>The product of the red of the first, the green of the second and the blue of the third is the alpha</summary>
    Channels
}

/// <summary>Growable list of effect quads (4 vertices each), reused between frames.</summary>
public sealed class EffectQuadBuffer
{
    private EffectVertex[] vertices = new EffectVertex[4 * 256];
    public int QuadCount { get; private set; }
    public int MaxQuads { get; set; } = 16384;

    public ReadOnlySpan<EffectVertex> Vertices => vertices.AsSpan(0, QuadCount * 4);

    public void Clear() => QuadCount = 0;

    /// <summary>Gives the quads from one on two more textures (packed bindless indices, -1 = none).</summary>
    public void SetMoreTextures(int fromQuad, int texture2, int texture3, EffectLayers layers)
    {
        for (int i = fromQuad * 4; i < QuadCount * 4; ++i)
        {
            vertices[i].Texture2 = texture2 + 1;
            vertices[i].Texture3 = texture3 + 1;
            vertices[i].Layers = layers;
        }
    }

    /// <summary>Reserves one quad; false when the cap is reached (the quad is dropped).</summary>
    public bool TryAdd(out Span<EffectVertex> quad)
    {
        if (QuadCount >= MaxQuads)
        {
            quad = default;
            return false;
        }
        if ((QuadCount + 1) * 4 > vertices.Length)
            Array.Resize(ref vertices, vertices.Length * 2);
        quad = vertices.AsSpan(QuadCount * 4, 4);
        QuadCount++;
        return true;
    }
}

/// <summary>Small deterministic generator (xorshift32), one per emitter.</summary>
public struct EffectRandom
{
    private uint state;

    public EffectRandom(uint seed) => state = seed == 0 ? 0x9E3779B9u : seed;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint NextUInt()
    {
        var x = state;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        return state = x;
    }

    /// <summary>0..1</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Next() => (NextUInt() >> 8) * (1.0f / 16777216.0f);

    /// <summary>-1..1</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float NextSigned() => Next() * 2 - 1;
}

/// <summary>What the animation of the owning model looks like this frame.</summary>
public readonly struct EffectAnimationState
{
    public readonly int Sequence;
    public readonly uint Time;
    public readonly uint GlobalTime;

    public EffectAnimationState(int sequence, uint time, uint globalTime)
    {
        Sequence = sequence;
        Time = time;
        GlobalTime = globalTime;
    }
}

/// <summary>View vectors the quads are built against.</summary>
public readonly struct EffectView
{
    public readonly Vector3 Right;
    public readonly Vector3 Up;
    public readonly Vector3 Position;

    public EffectView(Vector3 right, Vector3 up, Vector3 position)
    {
        Right = right;
        Up = up;
        Position = position;
    }
}

public struct M2Particle
{
    public Vector3 Position;
    public Vector3 Velocity;
    public float Age;
    public float Lifespan;
    public Vector2 ScaleVary;
    public float BaseSpin;
    public float SpinSpeed;
    public int RandomCell;
    // only of emitters with layers: where the second and the third begin, and how fast they slide
    public Vector2 SecondLayer;
    public Vector2 ThirdLayer;
    public Vector2 SecondLayerSpeed;
    public Vector2 ThirdLayerSpeed;
}

/// <summary>
/// Live particles of one M2 particle emitter. Pure simulation: no engine or GPU access, so the same
/// code runs in tests. Emission follows the M2 emitter description (plane and sphere generators,
/// life-time colour/alpha/scale/flip-book tracks, gravity, drag, spin, head and tail quads).
/// </summary>
public sealed class M2ParticleEmitterState
{
    public const int MaxParticles = 384;
    // a longer frame (pause, hitch, seek) must not emit a burst
    public const float MaxStep = 0.1f;

    public readonly M2ParticleEmitter Emitter;
    private readonly M2Array<uint> globalLoops;
    private M2Particle[] particles = new M2Particle[16];
    private int count;
    private float emissionRemainder;
    private EffectRandom random;
    private Matrix emitterToWorld = Matrix.Identity;
    private float worldScale = 1;

    public int Count => count;
    public ReadOnlySpan<M2Particle> Particles => particles.AsSpan(0, count);
    private bool FollowsEmitter => (Emitter.Flags & M2ParticleFlags.DoNotTrail) != 0;

    public M2ParticleEmitterState(M2ParticleEmitter emitter, M2Array<uint> globalLoops, uint seed)
    {
        Emitter = emitter;
        this.globalLoops = globalLoops;
        random = new EffectRandom(seed);
    }

    public void Clear()
    {
        count = 0;
        emissionRemainder = 0;
    }

    /// <summary>Advances the live particles and emits new ones.</summary>
    /// <param name="emitterToWorld">emitter space (bone) to world</param>
    /// <param name="emit">false = only age what is alive (effect is ending)</param>
    /// <param name="deltaSeconds">time since the last update</param>
    /// <param name="animation">which animation of the model plays and how far it is</param>
    public void Update(float deltaSeconds, in Matrix emitterToWorld, in EffectAnimationState animation, bool emit)
    {
        if (deltaSeconds <= 0)
            return;
        if (deltaSeconds > MaxStep)
            deltaSeconds = MaxStep;

        this.emitterToWorld = emitterToWorld;
        worldScale = Vector3.TransformNormal(Vector3.UnitZ, emitterToWorld).Length();

        var e = Emitter;
        var gravity = M2TrackSampler.DecodeGravity(
            M2TrackSampler.Float(in e.Gravity, animation.Sequence, animation.Time, animation.GlobalTime, globalLoops, 0),
            (e.Flags & M2ParticleFlags.CompressedGravity) != 0);
        if (!FollowsEmitter)
            gravity *= worldScale;
        float drag = e.Drag;

        for (int i = 0; i < count;)
        {
            ref var p = ref particles[i];
            p.Age += deltaSeconds;
            if (p.Age >= p.Lifespan)
            {
                particles[i] = particles[--count];
                continue;
            }
            p.Velocity += gravity * deltaSeconds;
            if (drag != 0)
                p.Velocity *= MathF.Max(0, 1 - drag * deltaSeconds);
            p.Position += p.Velocity * deltaSeconds;
            ++i;
        }

        if (!emit)
            return;

        bool enabled = M2TrackSampler.Step(in e.EnabledIn, animation.Sequence, animation.Time, animation.GlobalTime, globalLoops, 1) != 0;
        if (!enabled)
        {
            emissionRemainder = 0;
            return;
        }

        float rate = M2TrackSampler.Float(in e.EmissionRate, animation.Sequence, animation.Time, animation.GlobalTime, globalLoops, 0);
        if (e.EmissionRateVary != 0)
            rate += e.EmissionRateVary * random.NextSigned();
        if (rate <= 0 || float.IsNaN(rate))
            return;

        emissionRemainder += rate * deltaSeconds;
        int toEmit = (int)emissionRemainder;
        emissionRemainder -= toEmit;
        if (toEmit <= 0)
            return;
        if (toEmit > MaxParticles)
            toEmit = MaxParticles;

        float lifespan = M2TrackSampler.Float(in e.Lifespan, animation.Sequence, animation.Time, animation.GlobalTime, globalLoops, 0);
        float speed = M2TrackSampler.Float(in e.EmissionSpeed, animation.Sequence, animation.Time, animation.GlobalTime, globalLoops, 0);
        float speedVariation = M2TrackSampler.Float(in e.SpeedVariation, animation.Sequence, animation.Time, animation.GlobalTime, globalLoops, 0);
        float verticalRange = M2TrackSampler.Float(in e.VerticalRange, animation.Sequence, animation.Time, animation.GlobalTime, globalLoops, 0);
        float horizontalRange = M2TrackSampler.Float(in e.HorizontalRange, animation.Sequence, animation.Time, animation.GlobalTime, globalLoops, 0);
        float areaLength = M2TrackSampler.Float(in e.EmissionAreaLength, animation.Sequence, animation.Time, animation.GlobalTime, globalLoops, 0);
        float areaWidth = M2TrackSampler.Float(in e.EmissionAreaWidth, animation.Sequence, animation.Time, animation.GlobalTime, globalLoops, 0);
        float zSource = M2TrackSampler.Float(in e.ZSource, animation.Sequence, animation.Time, animation.GlobalTime, globalLoops, 0);

        for (int n = 0; n < toEmit; ++n)
        {
            float life = lifespan + e.LifespanVary * random.NextSigned();
            if (life < 0.001f || float.IsNaN(life))
                continue;
            if (count >= MaxParticles)
                break;
            if (count == particles.Length)
                Array.Resize(ref particles, Math.Min(MaxParticles, particles.Length * 2));

            ref var p = ref particles[count++];
            p = default;
            p.Lifespan = life;
            // spread the births of one frame over the frame, or fast emitters come out in clumps
            p.Age = deltaSeconds * random.Next();

            float particleSpeed = speed * (1 + speedVariation * random.NextSigned());
            Vector3 position, direction;
            if (e.EmitterType == M2ParticleEmitterType.Sphere)
            {
                float radius = areaLength + (areaWidth - areaLength) * random.Next();
                float polar = verticalRange * random.NextSigned();
                float azimuth = horizontalRange * random.NextSigned();
                var (sinPolar, cosPolar) = MathF.SinCos(polar);
                var (sinAzimuth, cosAzimuth) = MathF.SinCos(azimuth);
                direction = new Vector3(cosPolar * cosAzimuth, cosPolar * sinAzimuth, sinPolar);
                position = direction * radius;
                if (zSource > 0.001f)
                {
                    var fromSource = position - new Vector3(0, 0, zSource);
                    if (fromSource.LengthSquared() > 0.0001f)
                        direction = Vector3.Normalize(fromSource);
                }
                else if ((e.Flags & M2ParticleFlags.TravelUpInWorldSpace) != 0)
                    direction = Vector3.UnitZ;
            }
            else
            {
                position = new Vector3(areaLength * 0.5f * random.NextSigned(), areaWidth * 0.5f * random.NextSigned(), 0);
                if (zSource > 0.001f)
                {
                    var fromSource = position - new Vector3(0, 0, zSource);
                    direction = fromSource.LengthSquared() > 0.0001f ? Vector3.Normalize(fromSource) : Vector3.UnitZ;
                }
                else
                {
                    float polar = verticalRange * random.NextSigned();
                    float azimuth = horizontalRange * random.NextSigned();
                    var (sinPolar, cosPolar) = MathF.SinCos(polar);
                    var (sinAzimuth, cosAzimuth) = MathF.SinCos(azimuth);
                    direction = new Vector3(cosAzimuth * sinPolar, sinAzimuth * sinPolar, cosPolar);
                }
            }

            position += e.Position;
            var velocity = direction * particleSpeed;
            // "Up in the world": whichever way the emitter is turned. An emitter on a bone which faces the camera
            // (the lights which rise around a portal) sent them at the camera instead, a streak along the ground.
            bool upInWorld = (e.Flags & M2ParticleFlags.TravelUpInWorldSpace) != 0 && zSource <= 0.001f;
            if (FollowsEmitter)
            {
                p.Position = position;
                p.Velocity = upInWorld && Matrix.Invert(emitterToWorld, out var worldToEmitter)
                    ? Vector3.TransformNormal(Vector3.UnitZ * (particleSpeed * worldScale), worldToEmitter)
                    : velocity;
            }
            else
            {
                p.Position = Vector3.Transform(position, emitterToWorld);
                p.Velocity = upInWorld ? Vector3.UnitZ * (particleSpeed * worldScale) : Vector3.TransformNormal(velocity, emitterToWorld);
            }
            p.Position += p.Velocity * p.Age;

            float varyX = random.NextSigned();
            float varyY = (e.Flags & M2ParticleFlags.ScaleVaryIndependent) != 0 ? random.NextSigned() : varyX;
            p.ScaleVary = new Vector2(
                MathF.Max(0, 1 + e.ScaleVary.X * varyX),
                MathF.Max(0, 1 + ((e.Flags & M2ParticleFlags.ScaleVaryIndependent) != 0 ? e.ScaleVary.Y : e.ScaleVary.X) * varyY));
            p.BaseSpin = e.BaseSpin + e.BaseSpinVary * random.NextSigned();
            p.SpinSpeed = e.Spin + e.SpinVary * random.NextSigned();
            p.RandomCell = (int)(random.NextUInt() & 0xFFFF);
            if ((e.Flags & M2ParticleFlags.RandomSpinDirection) != 0 && (random.NextUInt() & 0x100) != 0)
            {
                p.BaseSpin = -p.BaseSpin;
                p.SpinSpeed = -p.SpinSpeed;
            }
            if (e.HasLayers)
            {
                p.SecondLayer = new Vector2(random.Next(), random.Next());
                p.ThirdLayer = new Vector2(random.Next(), random.Next());
                p.SecondLayerSpeed = e.SecondLayerSpeed + e.SecondLayerSpeedVary * random.NextSigned();
                p.ThirdLayerSpeed = e.ThirdLayerSpeed + e.ThirdLayerSpeedVary * random.NextSigned();
            }
        }
    }

    /// <summary>Appends the quads of all live particles.</summary>
    public void BuildQuads(EffectQuadBuffer output, in EffectView view, int texture, float alphaTest)
    {
        if (count == 0)
            return;
        var e = Emitter;
        int columns = Math.Max((int)e.TextureColumns, 1);
        int rows = Math.Max((int)e.TextureRows, 1);
        int cells = columns * rows;
        float cellWidth = 1.0f / columns;
        float cellHeight = 1.0f / rows;
        bool follows = FollowsEmitter;
        bool flat = (e.Flags & M2ParticleFlags.XYQuad) != 0;
        // a picture by chance only where nothing says which one it is at an age
        bool randomCell = (e.Flags & M2ParticleFlags.ChooseRandomTexture) != 0 && e.HeadCellTrack.Length == 0;
        bool blinks = e.TwinklePercent < 1;
        float twinkleSpan = e.TwinkleScaleMax - e.TwinkleScaleMin;
        bool twinkles = blinks || twinkleSpan != 0;
        bool eaten = e.AlphaCutoffTrack.Length > 0;
        float ownAlphaTest = alphaTest;

        for (int i = 0; i < count; ++i)
        {
            ref var p = ref particles[i];
            float life = p.Age / p.Lifespan;
            // a number by chance which changes a few times in a second, for the particles which blink or shimmer
            float twinkle = twinkles ? TwinkleAt(p.RandomCell, (int)(e.TwinkleSpeed * p.Age)) : 0;
            if (blinks && twinkle > e.TwinklePercent)
                continue;
            var rgb = M2TrackSampler.Sample(in e.ColorTrack, life, new Vector3(255, 255, 255)) * (e.ColorMultiplier / 255.0f);
            float alpha = M2TrackSampler.Sample(in e.AlphaTrack, life, 1) * e.AlphaMultiplier;
            if (alpha <= 0.001f)
                continue;
            var scale = M2TrackSampler.Sample(in e.ScaleTrack, life, Vector2.One) * p.ScaleVary * (worldScale * (e.TwinkleScaleMin + twinkle * twinkleSpan));
            if (eaten)
                alphaTest = MathF.Max(ownAlphaTest, M2TrackSampler.Sample(in e.AlphaCutoffTrack, life, 0));
            var color = new Vector4(rgb, alpha);

            var position = p.Position;
            var velocity = p.Velocity;
            if (follows)
            {
                position = Vector3.Transform(position, emitterToWorld);
                velocity = Vector3.TransformNormal(velocity, emitterToWorld);
            }

            if (e.HasHead)
            {
                int cell = randomCell ? p.RandomCell % cells : M2TrackSampler.SampleCell(in e.HeadCellTrack, life) % cells;
                Vector3 right, up;
                if (flat)
                {
                    right = Vector3.UnitX;
                    up = Vector3.UnitY;
                }
                else
                {
                    right = view.Right;
                    up = view.Up;
                }
                float spin = p.BaseSpin + p.SpinSpeed * p.Age;
                if (spin != 0)
                {
                    var (sin, cos) = MathF.SinCos(spin);
                    var rotatedRight = right * cos + up * sin;
                    up = up * cos - right * sin;
                    right = rotatedRight;
                }
                right *= scale.X;
                up *= scale.Y;
                if (!output.TryAdd(out var quad))
                    return;
                WriteQuad(quad, position - right - up, position + right - up, position + right + up, position - right + up,
                    cell, columns, cellWidth, cellHeight, color, texture, alphaTest);
                if (e.HasLayers)
                    WriteLayers(quad, in p, e.LayerScale);
            }

            if (e.HasTail)
            {
                float trail = MathF.Min(p.Age, e.TailLength);
                var axis = velocity * -trail;
                var toCamera = view.Position - position;
                var side = Vector3.Cross(axis, toCamera);
                if (side.LengthSquared() < 1e-10f)
                    continue;
                side = Vector3.Normalize(side) * scale.X;
                int cell = M2TrackSampler.SampleCell(in e.TailCellTrack, life) % cells;
                if (!output.TryAdd(out var quad))
                    return;
                WriteQuad(quad, position + axis - side, position + axis + side, position + side, position - side,
                    cell, columns, cellWidth, cellHeight, color, texture, alphaTest);
                if (e.HasLayers)
                    WriteLayers(quad, in p, e.LayerScale);
            }
        }
    }

    // they lie over the whole quad, whatever cell of the first texture it shows
    private static void WriteLayers(Span<EffectVertex> quad, in M2Particle p, Vector2 scale)
    {
        var second = Fraction(p.SecondLayer + p.SecondLayerSpeed * p.Age);
        var third = Fraction(p.ThirdLayer + p.ThirdLayerSpeed * p.Age);
        for (int i = 0; i < 4; ++i)
        {
            var corner = new Vector2(i is 1 or 2 ? 1 : 0, i < 2 ? 1 : 0);
            quad[i].UV2 = EffectVertex.PackUV(second + corner * scale.X);
            quad[i].UV3 = EffectVertex.PackUV(third + corner * scale.Y);
        }

        static Vector2 Fraction(Vector2 v) => new(v.X - MathF.Floor(v.X), v.Y - MathF.Floor(v.Y));
    }

    // 0..1, the same for a particle and a step of its time
    private static float TwinkleAt(int particle, int step)
    {
        uint mixed = (uint)particle * 0x9E3779B1u + (uint)step * 0x85EBCA77u;
        mixed = (mixed ^ mixed >> 15) * 0xC2B2AE3Du;
        return (mixed >> 16) / 65535.0f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteQuad(Span<EffectVertex> quad, Vector3 bottomLeft, Vector3 bottomRight, Vector3 topRight, Vector3 topLeft,
        int cell, int columns, float cellWidth, float cellHeight, Vector4 color, int texture, float alphaTest)
    {
        float u0 = (cell % columns) * cellWidth;
        float v0 = (cell / columns) * cellHeight;
        float u1 = u0 + cellWidth;
        float v1 = v0 + cellHeight;
        quad[0] = new EffectVertex { Position = bottomLeft, U = u0, V = v1, Color = color, Texture = texture, AlphaTest = alphaTest };
        quad[1] = new EffectVertex { Position = bottomRight, U = u1, V = v1, Color = color, Texture = texture, AlphaTest = alphaTest };
        quad[2] = new EffectVertex { Position = topRight, U = u1, V = v0, Color = color, Texture = texture, AlphaTest = alphaTest };
        quad[3] = new EffectVertex { Position = topLeft, U = u0, V = v0, Color = color, Texture = texture, AlphaTest = alphaTest };
    }
}

public struct M2RibbonEdge
{
    public Vector3 Center;
    public Vector3 Up;      // world direction of the ribbon's width
    public float Above;
    public float Below;
    public float Age;
}

/// <summary>
/// Trail of one M2 ribbon emitter: a chain of edges dropped at the emitter's position, each living
/// for the edge life time. The newest edge always sits on the emitter so the ribbon stays attached.
/// </summary>
public sealed class M2RibbonEmitterState
{
    public const int MaxEdges = 128;
    // a jump this far in one frame is a teleport, not a swing: start a new trail
    private const float TeleportDistance = 30;

    public readonly M2RibbonEmitter Emitter;
    private readonly M2Array<uint> globalLoops;
    private readonly M2RibbonEdge[] edges = new M2RibbonEdge[MaxEdges];
    private int start;      // ring: oldest edge
    private int count;
    private float sinceLastEdge;
    private Vector4 color = Vector4.One;
    private int texSlot;

    public int Count => count;
    public M2RibbonEdge this[int index] => edges[(start + index) % MaxEdges];

    public M2RibbonEmitterState(M2RibbonEmitter emitter, M2Array<uint> globalLoops)
    {
        Emitter = emitter;
        this.globalLoops = globalLoops;
    }

    public void Clear()
    {
        count = 0;
        start = 0;
        sinceLastEdge = 0;
    }

    public void Update(float deltaSeconds, in Matrix emitterToWorld, in EffectAnimationState animation, bool emit)
    {
        if (deltaSeconds <= 0)
            return;
        var e = Emitter;
        float lifetime = e.EdgeLifetime;
        if (lifetime <= 0 || e.EdgesPerSecond <= 0)
        {
            Clear();
            return;
        }
        if (deltaSeconds > M2ParticleEmitterState.MaxStep)
            deltaSeconds = M2ParticleEmitterState.MaxStep;

        float sink = e.Gravity * deltaSeconds;
        for (int i = 0; i < count; ++i)
        {
            ref var edge = ref edges[(start + i) % MaxEdges];
            edge.Age += deltaSeconds;
            edge.Center.Z -= sink;
        }
        while (count > 0 && edges[start].Age >= lifetime)
        {
            start = (start + 1) % MaxEdges;
            count--;
        }

        bool visible = emit && M2TrackSampler.Step(in e.Visibility, animation.Sequence, animation.Time, animation.GlobalTime, globalLoops, 1) != 0;
        if (!visible)
        {
            sinceLastEdge = float.MaxValue; // the next visible frame starts with a fresh edge
            return;
        }

        var rgb = M2TrackSampler.Vector(in e.Color, animation.Sequence, animation.Time, animation.GlobalTime, globalLoops, Vector3.One);
        float alpha = M2TrackSampler.Fixed(in e.Alpha, animation.Sequence, animation.Time, animation.GlobalTime, globalLoops, 1);
        color = new Vector4(rgb, alpha);
        texSlot = M2TrackSampler.Step(in e.TexSlot, animation.Sequence, animation.Time, animation.GlobalTime, globalLoops, 0);

        var head = new M2RibbonEdge
        {
            Center = Vector3.Transform(e.Position, emitterToWorld),
            Up = Vector3.TransformNormal(Vector3.UnitZ, emitterToWorld),
            Above = M2TrackSampler.Float(in e.HeightAbove, animation.Sequence, animation.Time, animation.GlobalTime, globalLoops, 0),
            Below = M2TrackSampler.Float(in e.HeightBelow, animation.Sequence, animation.Time, animation.GlobalTime, globalLoops, 0),
        };

        if (count > 0 && Vector3.DistanceSquared(edges[(start + count - 1) % MaxEdges].Center, head.Center) > TeleportDistance * TeleportDistance)
            Clear();

        sinceLastEdge += deltaSeconds;
        float interval = MathF.Max(1.0f / e.EdgesPerSecond, lifetime / (MaxEdges - 2));
        if (count < 2 || sinceLastEdge >= interval)
        {
            // the previous head stays behind as a trail edge, a new head starts on the emitter
            sinceLastEdge = 0;
            if (count == MaxEdges)
            {
                start = (start + 1) % MaxEdges;
                count--;
            }
            edges[(start + count) % MaxEdges] = head;
            count++;
        }
        else
            edges[(start + count - 1) % MaxEdges] = head;
    }

    /// <summary>Appends one quad per pair of neighbouring edges. U runs along the trail (0 at the emitter).</summary>
    public void BuildQuads(EffectQuadBuffer output, int texture, float alphaTest)
    {
        if (count < 2 || color.W <= 0.001f)
            return;
        var e = Emitter;
        float lifetime = e.EdgeLifetime;
        int columns = Math.Max((int)e.TextureColumns, 1);
        int rows = Math.Max((int)e.TextureRows, 1);
        int cell = texSlot % (columns * rows);
        float cellWidth = 1.0f / columns;
        float cellHeight = 1.0f / rows;
        float u0 = (cell % columns) * cellWidth;
        float v0 = (cell / columns) * cellHeight;

        for (int i = 0; i < count - 1; ++i)
        {
            ref var older = ref edges[(start + i) % MaxEdges];
            ref var newer = ref edges[(start + i + 1) % MaxEdges];
            if (!output.TryAdd(out var quad))
                return;
            float uOlder = u0 + Math.Clamp(older.Age / lifetime, 0, 1) * cellWidth;
            float uNewer = u0 + Math.Clamp(newer.Age / lifetime, 0, 1) * cellWidth;
            quad[0] = new EffectVertex { Position = older.Center - older.Up * older.Below, U = uOlder, V = v0 + cellHeight, Color = color, Texture = texture, AlphaTest = alphaTest };
            quad[1] = new EffectVertex { Position = newer.Center - newer.Up * newer.Below, U = uNewer, V = v0 + cellHeight, Color = color, Texture = texture, AlphaTest = alphaTest };
            quad[2] = new EffectVertex { Position = newer.Center + newer.Up * newer.Above, U = uNewer, V = v0, Color = color, Texture = texture, AlphaTest = alphaTest };
            quad[3] = new EffectVertex { Position = older.Center + older.Up * older.Above, U = uOlder, V = v0, Color = color, Texture = texture, AlphaTest = alphaTest };
        }
    }
}
