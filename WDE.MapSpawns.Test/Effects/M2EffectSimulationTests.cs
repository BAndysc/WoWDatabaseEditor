using System;
using System.Numerics;
using NUnit.Framework;
using WDE.MapRenderer.Managers.Effects;
using WDE.MpqReader.Structures;

namespace WDE.MapSpawns.Test.Effects;

public class M2EffectSimulationTests
{
    private static M2Array<T> Array1<T>(params T[] values) => new(values.Length, 0, values);

    private static M2Track<T> Constant<T>(T value) => new()
    {
        interpolation_type = 0,
        global_sequence = 0xFFFF,
        timestamps = Array1(Array1(0u)),
        values = Array1(Array1(value))
    };

    private static M2Track<float> Keys(ushort interpolation, ushort globalSequence, uint[] times, float[] values) => new()
    {
        interpolation_type = interpolation,
        global_sequence = globalSequence,
        timestamps = Array1(Array1(times)),
        values = Array1(Array1(values))
    };

    private static readonly M2Array<uint> NoLoops = Array1<uint>();
    private static readonly EffectAnimationState Animation = new(0, 0, 0);
    private static readonly EffectView View = new(Vector3.UnitX, Vector3.UnitZ, new Vector3(0, -10, 0));

    private static M2ParticleEmitter Emitter(float rate, float lifespan, float speed = 0)
    {
        return new M2ParticleEmitter
        {
            EmitterType = M2ParticleEmitterType.Plane,
            HasHead = true,
            TextureRows = 1,
            TextureColumns = 1,
            EmissionRate = Constant(rate),
            Lifespan = Constant(lifespan),
            EmissionSpeed = Constant(speed),
            EnabledIn = Constant((byte)1),
            ColorTrack = new M2FBlock<Vector3>(new[] { 0f, 1f }, new[] { new Vector3(255, 0, 0), new Vector3(0, 0, 255) }),
            AlphaTrack = new M2FBlock<float>(new[] { 0f, 1f }, new[] { 1f, 0.5f }),
            ScaleTrack = new M2FBlock<Vector2>(new[] { 0f, 1f }, new[] { new Vector2(1, 1), new Vector2(3, 3) }),
        };
    }

    [Test]
    public void TrackInterpolatesLinearlyAndClampsAtTheEnds()
    {
        var track = Keys(1, 0xFFFF, new uint[] { 100, 200 }, new[] { 10f, 20f });
        Assert.AreEqual(10f, M2TrackSampler.Float(in track, 0, 0, 0, NoLoops, -1));
        Assert.AreEqual(15f, M2TrackSampler.Float(in track, 0, 150, 0, NoLoops, -1));
        Assert.AreEqual(20f, M2TrackSampler.Float(in track, 0, 5000, 0, NoLoops, -1));
    }

    [Test]
    public void TrackWithoutInterpolationHoldsTheKey()
    {
        var track = Keys(0, 0xFFFF, new uint[] { 100, 200 }, new[] { 10f, 20f });
        Assert.AreEqual(10f, M2TrackSampler.Float(in track, 0, 199, 0, NoLoops, -1));
        Assert.AreEqual(20f, M2TrackSampler.Float(in track, 0, 200, 0, NoLoops, -1));
    }

    [Test]
    public void GlobalSequenceTrackLoopsOnTheGlobalClock()
    {
        var track = Keys(1, 0, new uint[] { 0, 1000 }, new[] { 0f, 100f });
        var loops = Array1(1000u);
        // animation time is ignored, global time wraps at the loop length
        Assert.AreEqual(25f, M2TrackSampler.Float(in track, 7, 999999, 250, loops, -1));
        Assert.AreEqual(25f, M2TrackSampler.Float(in track, 7, 0, 3250, loops, -1));
    }

    [Test]
    public void MissingSequenceFallsBackToTheFirstAndEmptyTrackToTheDefault()
    {
        var track = Constant(42f);
        Assert.AreEqual(42f, M2TrackSampler.Float(in track, 5, 0, 0, NoLoops, -1));
        var empty = default(M2Track<float>);
        Assert.AreEqual(-1f, M2TrackSampler.Float(in empty, 0, 0, 0, NoLoops, -1));
    }

    /// <summary>e.g. only the death has an explosion: nothing explodes in the others</summary>
    [Test]
    public void ASequenceWithoutKeysHasTheDefault()
    {
        var track = new M2Track<float>
        {
            global_sequence = 0xFFFF,
            timestamps = Array1(Array1(0u, 1500u), Array1<uint>()),
            values = Array1(Array1(0f, 30f), Array1<float>())
        };
        Assert.AreEqual(30f, M2TrackSampler.Float(in track, 0, 1500, 0, NoLoops, 7));
        Assert.AreEqual(7f, M2TrackSampler.Float(in track, 1, 1500, 0, NoLoops, 7));
    }

    [Test]
    public void LifeBlocksInterpolateAndCellsStep()
    {
        var alpha = new M2FBlock<float>(new[] { 0f, 0.5f, 1f }, new[] { 0f, 1f, 0f });
        Assert.AreEqual(0.5f, M2TrackSampler.Sample(in alpha, 0.25f, 9), 1e-5f);
        Assert.AreEqual(1f, M2TrackSampler.Sample(in alpha, 0.5f, 9), 1e-5f);
        Assert.AreEqual(0f, M2TrackSampler.Sample(in alpha, 2f, 9), 1e-5f);
        Assert.AreEqual(9f, M2TrackSampler.Sample(default(M2FBlock<float>), 0.5f, 9));

        var cells = new M2FBlock<ushort>(new[] { 0f, 0.5f }, new ushort[] { 3, 7 });
        Assert.AreEqual(3, M2TrackSampler.SampleCell(in cells, 0.49f));
        Assert.AreEqual(7, M2TrackSampler.SampleCell(in cells, 0.5f));
    }

    [Test]
    public void GravityIsDownwardsUnlessCompressed()
    {
        Assert.AreEqual(new Vector3(0, 0, -4), M2TrackSampler.DecodeGravity(4, false));
        // packed: x = 0, y = 0, magnitude 100 -> straight along +Z with 100 * 0.04238648
        var packed = BitConverter.Int32BitsToSingle(100 << 16);
        var gravity = M2TrackSampler.DecodeGravity(packed, true);
        Assert.AreEqual(0, gravity.X, 1e-5f);
        Assert.AreEqual(4.238648f, gravity.Z, 1e-4f);
    }

    [Test]
    public void EmitsAtTheEmissionRate()
    {
        var state = new M2ParticleEmitterState(Emitter(rate: 50, lifespan: 100), NoLoops, 1);
        for (int i = 0; i < 60; ++i)
            state.Update(1 / 60f, Matrix4x4.Identity, in Animation, true);
        Assert.AreEqual(50, state.Count, 1);
    }

    [Test]
    public void ParticlesDieAfterTheirLifespan()
    {
        var state = new M2ParticleEmitterState(Emitter(rate: 100, lifespan: 0.5f), NoLoops, 1);
        for (int i = 0; i < 120; ++i)
            state.Update(1 / 60f, Matrix4x4.Identity, in Animation, true);
        // steady state: rate * lifespan
        Assert.AreEqual(50, state.Count, 3);

        for (int i = 0; i < 40; ++i)
            state.Update(1 / 60f, Matrix4x4.Identity, in Animation, false);
        Assert.AreEqual(0, state.Count);
    }

    [Test]
    public void LongFrameDoesNotEmitABurst()
    {
        var state = new M2ParticleEmitterState(Emitter(rate: 100, lifespan: 100), NoLoops, 1);
        state.Update(30f, Matrix4x4.Identity, in Animation, true); // back from a pause
        Assert.LessOrEqual(state.Count, (int)(100 * M2ParticleEmitterState.MaxStep) + 1);
    }

    [Test]
    public void NeverExceedsTheParticleCap()
    {
        var state = new M2ParticleEmitterState(Emitter(rate: 100000, lifespan: 100), NoLoops, 1);
        for (int i = 0; i < 100; ++i)
            state.Update(1 / 60f, Matrix4x4.Identity, in Animation, true);
        Assert.AreEqual(M2ParticleEmitterState.MaxParticles, state.Count);
    }

    [Test]
    public void DisabledEmitterAndClearLeaveNothing()
    {
        var emitter = Emitter(rate: 100, lifespan: 100);
        emitter.EnabledIn = Constant((byte)0);
        var disabled = new M2ParticleEmitterState(emitter, NoLoops, 1);
        disabled.Update(0.05f, Matrix4x4.Identity, in Animation, true);
        Assert.AreEqual(0, disabled.Count);

        var state = new M2ParticleEmitterState(Emitter(rate: 100, lifespan: 100), NoLoops, 1);
        state.Update(0.05f, Matrix4x4.Identity, in Animation, true);
        Assert.Greater(state.Count, 0);
        state.Clear();
        Assert.AreEqual(0, state.Count);
    }

    [Test]
    public void PlaneEmitterShootsAlongItsZAxisInWorldSpace()
    {
        var state = new M2ParticleEmitterState(Emitter(rate: 100, lifespan: 100, speed: 2), NoLoops, 1);
        var world = Matrix4x4.CreateTranslation(10, 20, 30);
        state.Update(0.05f, in world, in Animation, true);
        state.Update(0.05f, in world, in Animation, false);
        foreach (var particle in state.Particles)
        {
            Assert.AreEqual(10, particle.Position.X, 1e-3f);
            Assert.AreEqual(20, particle.Position.Y, 1e-3f);
            Assert.Greater(particle.Position.Z, 30);
            Assert.AreEqual(2, particle.Velocity.Z, 1e-4f);
        }
    }

    [Test]
    public void GravityAndDragChangeTheVelocity()
    {
        var emitter = Emitter(rate: 100, lifespan: 100);
        emitter.Gravity = Constant(10f);
        var state = new M2ParticleEmitterState(emitter, NoLoops, 1);
        state.Update(0.01f, Matrix4x4.Identity, in Animation, true);
        for (int i = 0; i < 10; ++i)
            state.Update(0.1f, Matrix4x4.Identity, in Animation, false);
        foreach (var particle in state.Particles)
            Assert.AreEqual(-10f, particle.Velocity.Z, 1e-3f); // 1 s of 10 units/s² downwards
    }

    private static float WidthOfFirst(M2ParticleEmitter emitter)
    {
        emitter.ScaleTrack = new M2FBlock<Vector2>(new[] { 0f }, new[] { new Vector2(4.2f, 4.2f) });
        var state = new M2ParticleEmitterState(emitter, NoLoops, 1);
        state.Update(0.05f, Matrix4x4.Identity, in Animation, true);
        var quads = new EffectQuadBuffer();
        state.BuildQuads(quads, in View, 1, 0);
        return Vector3.Distance(quads.Vertices[0].Position, quads.Vertices[1].Position);
    }

    [Test]
    public void SizeIsMultipliedByTheFactorOfTheEmitter()
    {
        Assert.AreEqual(8.4f, WidthOfFirst(Emitter(rate: 100, lifespan: 1)), 1e-3f);
        var small = Emitter(rate: 100, lifespan: 1);
        small.TwinkleScaleMin = small.TwinkleScaleMax = 0.05f;
        Assert.AreEqual(0.42f, WidthOfFirst(small), 1e-3f);
        var shimmering = Emitter(rate: 100, lifespan: 1);
        shimmering.TwinkleScaleMin = 0.5f;
        shimmering.TwinkleScaleMax = 1;
        Assert.That(WidthOfFirst(shimmering), Is.InRange(4.2f, 8.4f));
    }

    [Test]
    public void ABlinkingEmitterShowsAPartOfItsParticles()
    {
        var emitter = Emitter(rate: 1000, lifespan: 10);
        emitter.TwinklePercent = 0.25f;
        emitter.TwinkleSpeed = 10;
        var state = new M2ParticleEmitterState(emitter, NoLoops, 1);
        for (int i = 0; i < 10; ++i)
            state.Update(0.05f, Matrix4x4.Identity, in Animation, true);
        var quads = new EffectQuadBuffer();
        state.BuildQuads(quads, in View, 1, 0);
        Assert.That(quads.QuadCount / (float)state.Count, Is.InRange(0.12f, 0.4f));
    }

    [Test]
    public void LayersSlideOverTheParticle()
    {
        var emitter = Emitter(rate: 20, lifespan: 10);
        emitter.HasPackedLayers = true;
        emitter.LayerScale = new Vector2(2, 0.5f);
        emitter.SecondLayerSpeed = new Vector2(0.5f, 0);
        var state = new M2ParticleEmitterState(emitter, NoLoops, 1);
        state.Update(0.05f, Matrix4x4.Identity, in Animation, true);
        var before = Layers(state);
        state.Update(0.1f, Matrix4x4.Identity, in Animation, false);
        var after = Layers(state);

        Assert.That((before[1].Second - before[0].Second).X, Is.EqualTo(2).Within(0.001f));
        Assert.That((before[0].Third - before[3].Third).Y, Is.EqualTo(0.5f).Within(0.001f));
        var moved = after[0].Second - before[0].Second;
        Assert.That(moved.X < 0 ? moved.X + 1 : moved.X, Is.EqualTo(0.05f).Within(0.001f));
        Assert.That(moved.Y, Is.EqualTo(0).Within(0.001f));

        static (Vector2 Second, Vector2 Third)[] Layers(M2ParticleEmitterState state)
        {
            var quads = new EffectQuadBuffer();
            state.BuildQuads(quads, in View, 1, 0);
            var result = new (Vector2, Vector2)[4];
            for (int i = 0; i < 4; ++i)
                result[i] = (Unpack(quads.Vertices[i].UV2), Unpack(quads.Vertices[i].UV3));
            return result;
        }

        static Vector2 Unpack(uint uv) => new Vector2(uv & 0xFFFF, uv >> 16) / 65535 * 16;
    }

    [Test]
    public void ACloudIsEatenAwayAsItAges()
    {
        var emitter = Emitter(rate: 20, lifespan: 1);
        emitter.AlphaCutoffTrack = new M2FBlock<float>(new[] { 0f }, new[] { 0.6f });
        emitter.AlphaMultiplier = 0.5f;
        var state = new M2ParticleEmitterState(emitter, NoLoops, 1);
        state.Update(0.05f, Matrix4x4.Identity, in Animation, true);
        var quads = new EffectQuadBuffer();
        state.BuildQuads(quads, in View, 1, 0.004f);
        Assert.AreEqual(0.6f, quads.Vertices[0].AlphaTest, 1e-5f);
        Assert.That(quads.Vertices[0].Color.W, Is.LessThanOrEqualTo(0.5f));
    }

    [Test]
    public void BuildsOneQuadPerParticleWithLifeColourAndFlipBookCell()
    {
        var emitter = Emitter(rate: 100, lifespan: 1);
        emitter.TextureRows = 2;
        emitter.TextureColumns = 4;
        emitter.HeadCellTrack = new M2FBlock<ushort>(new[] { 0f }, new ushort[] { 5 }); // row 1, column 1
        var state = new M2ParticleEmitterState(emitter, NoLoops, 1);
        state.Update(0.05f, Matrix4x4.Identity, in Animation, true);

        var quads = new EffectQuadBuffer();
        state.BuildQuads(quads, in View, 77, 0.5f);

        Assert.AreEqual(state.Count, quads.QuadCount);
        var vertices = quads.Vertices;
        Assert.AreEqual(77, vertices[0].Texture);
        Assert.AreEqual(0.5f, vertices[0].AlphaTest);
        // bottom left corner of cell 5 in a 4x2 sheet
        Assert.AreEqual(0.25f, vertices[0].U, 1e-5f);
        Assert.AreEqual(1.0f, vertices[0].V, 1e-5f);
        Assert.AreEqual(0.5f, vertices[2].U, 1e-5f);
        Assert.AreEqual(0.5f, vertices[2].V, 1e-5f);
        // young particle: still mostly the first colour key, alpha near 1
        Assert.Greater(vertices[0].Color.X, 0.9f);
        Assert.Greater(vertices[0].Color.W, 0.95f);
        // a billboard spanned by the view's right and up vectors
        Assert.AreEqual(vertices[0].Position.Y, vertices[2].Position.Y, 1e-5f);
        Assert.Greater(vertices[2].Position.X, vertices[0].Position.X);
        Assert.Greater(vertices[2].Position.Z, vertices[0].Position.Z);
    }

    [Test]
    public void QuadBufferDropsQuadsOverItsCap()
    {
        var quads = new EffectQuadBuffer { MaxQuads = 2 };
        Assert.IsTrue(quads.TryAdd(out _));
        Assert.IsTrue(quads.TryAdd(out _));
        Assert.IsFalse(quads.TryAdd(out _));
        Assert.AreEqual(2, quads.QuadCount);
        quads.Clear();
        Assert.AreEqual(0, quads.QuadCount);
    }

    private static M2RibbonEmitter Ribbon(float edgesPerSecond, float lifetime) => new()
    {
        EdgesPerSecond = edgesPerSecond,
        EdgeLifetime = lifetime,
        HeightAbove = Constant(1f),
        HeightBelow = Constant(0.5f),
        Color = Constant(new Vector3(1, 1, 1)),
        Alpha = Constant(Fixed16.One),
        Visibility = Constant((byte)1),
        TextureRows = 1,
        TextureColumns = 1
    };

    [Test]
    public void RibbonLeavesATrailThatExpires()
    {
        var state = new M2RibbonEmitterState(Ribbon(edgesPerSecond: 30, lifetime: 0.5f), NoLoops);
        for (int i = 0; i < 120; ++i)
        {
            var world = Matrix4x4.CreateTranslation(i * 0.1f, 0, 0);
            state.Update(1 / 60f, in world, in Animation, true);
        }
        // 0.5 s of edges at 30 per second (+ the head that sits on the emitter)
        Assert.AreEqual(16, state.Count, 2);
        Assert.AreEqual(11.9f, state[state.Count - 1].Center.X, 1e-3f);
        Assert.Less(state[0].Age, 0.5f + 1e-3f);

        var quads = new EffectQuadBuffer();
        state.BuildQuads(quads, 5, 0);
        Assert.AreEqual(state.Count - 1, quads.QuadCount);
        // width runs along the emitter's Z: 1 above, 0.5 below
        var vertices = quads.Vertices;
        Assert.AreEqual(-0.5f, vertices[0].Position.Z, 1e-5f);
        Assert.AreEqual(1f, vertices[3].Position.Z, 1e-5f);

        // the emitter stops: the trail fades away completely
        for (int i = 0; i < 40; ++i)
            state.Update(1 / 60f, Matrix4x4.Identity, in Animation, false);
        Assert.AreEqual(0, state.Count);
    }

    [Test]
    public void RibbonStartsOverAfterATeleport()
    {
        var state = new M2RibbonEmitterState(Ribbon(edgesPerSecond: 30, lifetime: 5), NoLoops);
        for (int i = 0; i < 30; ++i)
            state.Update(1 / 60f, Matrix4x4.CreateTranslation(i * 0.1f, 0, 0), in Animation, true);
        Assert.Greater(state.Count, 5);

        state.Update(1 / 60f, Matrix4x4.CreateTranslation(1000, 0, 0), in Animation, true);
        Assert.AreEqual(1, state.Count);
        Assert.AreEqual(1000, state[0].Center.X);
    }

    [Test]
    public void RibbonNeverHoldsMoreEdgesThanItsRing()
    {
        var state = new M2RibbonEmitterState(Ribbon(edgesPerSecond: 10000, lifetime: 1000), NoLoops);
        for (int i = 0; i < 1000; ++i)
            state.Update(1 / 60f, Matrix4x4.CreateTranslation(i * 0.01f, 0, 0), in Animation, true);
        Assert.LessOrEqual(state.Count, M2RibbonEmitterState.MaxEdges);
    }
}
