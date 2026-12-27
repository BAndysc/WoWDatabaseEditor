using System;
using System.IO;
using System.Numerics;
using NUnit.Framework;
using WDE.MpqReader.Readers;
using WDE.MpqReader.Structures;

namespace WDE.MapSpawns.Test.Effects;

public class M2ParticleParsingTests
{
    private const int ArrayOffset = 64;

    // a file with (count, offset) at 0 and `count` emitters of the given size at ArrayOffset
    private static byte[] BuildFile(int count, int emitterSize, Action<BinaryWriter, int, long> writeEmitter)
    {
        var stream = new MemoryStream(new byte[ArrayOffset + count * emitterSize + 16]);
        var writer = new BinaryWriter(stream);
        writer.Write(count);
        writer.Write(ArrayOffset);
        for (int i = 0; i < count; ++i)
            writeEmitter(writer, i, ArrayOffset + (long)i * emitterSize);
        return stream.ToArray();
    }

    private static void WriteCommon(BinaryWriter writer, int index, long start, uint flags, byte headOrTail)
    {
        writer.Seek((int)start, SeekOrigin.Begin);
        writer.Write(100 + index);                  // id
        writer.Write(flags);
        writer.Write(1f); writer.Write(2f); writer.Write(3f);
        writer.Write((short)0);                     // bone
        writer.Write((ushort)0);                    // texture
        writer.Seek((int)start + 0x28, SeekOrigin.Begin);
        writer.Write((byte)4);                      // blend: add
        writer.Write((byte)2);                      // sphere
        writer.Write((ushort)0);
        writer.Write((byte)0);
        writer.Write(headOrTail);
        writer.Write((short)0);
        writer.Write((ushort)4);                    // rows
        writer.Write((ushort)8);                    // columns
        writer.Seek((int)start + 0xAC, SeekOrigin.Begin);
        writer.Write(0.25f);                        // lifespan vary
        writer.Seek((int)start + 0xC4, SeekOrigin.Begin);
        writer.Write(0.5f);                         // emission rate vary
        writer.Seek((int)start + 0x134, SeekOrigin.Begin);
        writer.Write(0.1f); writer.Write(0.2f);     // scale vary
        writer.Seek((int)start + 0x15C, SeekOrigin.Begin);
        writer.Write(0.75f);                        // tail length
        writer.Seek((int)start + 0x174, SeekOrigin.Begin);
        writer.Write(1.5f);                         // drag
        writer.Write(2.5f);                         // base spin
        writer.Seek((int)start + 0x180, SeekOrigin.Begin);
        writer.Write(3.5f);                         // spin
    }

    [TestCase(274u, 0x100000u, true)]
    [TestCase(272u, 0x100000u, false)] // another meaning, if any
    [TestCase(274u, 0x10100000u, false)]
    public void LayersOfParticlesAreRead(uint version, uint flags, bool channels)
    {
        var bytes = BuildFile(1, M2ParticleEmitter.SizeCata, (writer, index, start) =>
        {
            WriteCommon(writer, index, start, flags, 0);
            writer.Seek((int)start + 0x2C, SeekOrigin.Begin);
            writer.Write((byte)16);
            writer.Write((byte)64);
            writer.Seek((int)start + 476, SeekOrigin.Begin);
            foreach (ushort value in new ushort[] { 256, 0x8000 | 128, 512, 0, 1, 2, 3, 0x8004 })
                writer.Write(value);
        });
        var emitter = M2ParticleEmitter.ReadArray(new MemoryBinaryReader(bytes), version, OneSequence(), 1, 1)[0];
        Assert.That(emitter.HasPackedLayers, Is.EqualTo(channels));
        Assert.That(emitter.LayerScale, Is.EqualTo(new Vector2(0.5f, 2)));
        Assert.That(emitter.SecondLayerSpeed, Is.EqualTo(new Vector2(0.5f, -0.25f)));
        Assert.That(emitter.ThirdLayerSpeed, Is.EqualTo(new Vector2(1, 0)));
        Assert.That(emitter.SecondLayerSpeedVary, Is.EqualTo(new Vector2(1, 2) / 512));
        Assert.That(emitter.ThirdLayerSpeedVary, Is.EqualTo(new Vector2(3, -4) / 512));
    }

    private static M2Array<M2Sequence> OneSequence() => new(1, 0, new M2Sequence[1]);

    private static void AssertCommon(M2ParticleEmitter emitter, int index)
    {
        Assert.AreEqual(100 + index, emitter.Id);
        Assert.AreEqual(new Vector3(1, 2, 3), emitter.Position);
        Assert.AreEqual(4, emitter.BlendingType);
        Assert.AreEqual(M2ParticleEmitterType.Sphere, emitter.EmitterType);
        Assert.AreEqual(4, emitter.TextureRows);
        Assert.AreEqual(8, emitter.TextureColumns);
        Assert.AreEqual(0.25f, emitter.LifespanVary);
        Assert.AreEqual(0.5f, emitter.EmissionRateVary);
        Assert.AreEqual(new Vector2(0.1f, 0.2f), emitter.ScaleVary);
        Assert.AreEqual(0.75f, emitter.TailLength);
        Assert.AreEqual(1.5f, emitter.Drag);
        Assert.AreEqual(2.5f, emitter.BaseSpin);
        Assert.AreEqual(3.5f, emitter.Spin);
    }

    [Test]
    public void WrathLayoutIs476BytesWithHeadOrTailByte()
    {
        var bytes = BuildFile(3, M2ParticleEmitter.SizeWrath, (w, i, start) => WriteCommon(w, i, start, 0, (byte)i));
        var emitters = M2ParticleEmitter.ReadArray(new MemoryBinaryReader(bytes), 264, OneSequence(), 1, 1);

        Assert.AreEqual(3, emitters.Length);
        for (int i = 0; i < 3; ++i)
            AssertCommon(emitters[i], i);
        Assert.IsTrue(emitters[0].HasHead && !emitters[0].HasTail);
        Assert.IsTrue(!emitters[1].HasHead && emitters[1].HasTail);
        Assert.IsTrue(emitters[2].HasHead && emitters[2].HasTail);
    }

    [Test]
    public void CataLayoutIs492BytesWithHeadTailFlags()
    {
        var bytes = BuildFile(3, M2ParticleEmitter.SizeCata, (w, i, start) =>
            WriteCommon(w, i, start, i switch { 0 => 0u, 1 => (uint)M2ParticleFlags.Tail, _ => (uint)(M2ParticleFlags.Tail | M2ParticleFlags.Head) }, 0));
        foreach (uint version in new uint[] { 272, 274 })
        {
            var emitters = M2ParticleEmitter.ReadArray(new MemoryBinaryReader(bytes), version, OneSequence(), 1, 1);
            Assert.AreEqual(3, emitters.Length);
            for (int i = 0; i < 3; ++i)
                AssertCommon(emitters[i], i);
            Assert.IsTrue(emitters[0].HasHead && !emitters[0].HasTail);
            Assert.IsTrue(!emitters[1].HasHead && emitters[1].HasTail);
            Assert.IsTrue(emitters[2].HasHead && emitters[2].HasTail);
        }
    }

    [Test]
    public void OldModelWithGlobalFlag200UsesTheLongLayout()
    {
        var bytes = BuildFile(2, M2ParticleEmitter.SizeCata, (w, i, start) => WriteCommon(w, i, start, (uint)M2ParticleFlags.Tail, 0));
        var emitters = M2ParticleEmitter.ReadArray(new MemoryBinaryReader(bytes), 264, OneSequence(), 1, 1, 0x200);
        Assert.AreEqual(2, emitters.Length);
        AssertCommon(emitters[1], 1);
        Assert.IsTrue(emitters[1].HasTail && !emitters[1].HasHead);
    }

    [Test]
    public void ReaderContinuesAfterTheArrayHeader()
    {
        var bytes = BuildFile(1, M2ParticleEmitter.SizeWrath, (w, i, start) => WriteCommon(w, i, start, 0, 0));
        var reader = new MemoryBinaryReader(bytes);
        M2ParticleEmitter.ReadArray(reader, 264, OneSequence(), 1, 1);
        Assert.AreEqual(8, reader.Offset);
    }

    [Test]
    public void WrongLayoutGivesNoEmittersInsteadOfGarbage()
    {
        // 3.x data read with the 4.x size: the second emitter starts 16 bytes late and fails the plausibility test
        var bytes = BuildFile(3, M2ParticleEmitter.SizeWrath, (w, i, start) => WriteCommon(w, i, start, 0, 0));
        Assert.IsEmpty(M2ParticleEmitter.ReadArray(new MemoryBinaryReader(bytes), 272, OneSequence(), 1, 1));
    }

    [Test]
    public void BrokenHeadersGiveNoEmitters()
    {
        byte[] Header(int count, int offset)
        {
            var bytes = new byte[32];
            BitConverter.GetBytes(count).CopyTo(bytes, 0);
            BitConverter.GetBytes(offset).CopyTo(bytes, 4);
            return bytes;
        }

        Assert.IsEmpty(M2ParticleEmitter.ReadArray(new MemoryBinaryReader(Header(0, 0)), 264, OneSequence(), 1, 1));
        Assert.IsEmpty(M2ParticleEmitter.ReadArray(new MemoryBinaryReader(Header(5, 16)), 264, OneSequence(), 1, 1));      // past the end
        Assert.IsEmpty(M2ParticleEmitter.ReadArray(new MemoryBinaryReader(Header(-1, 16)), 264, OneSequence(), 1, 1));
        Assert.IsEmpty(M2ParticleEmitter.ReadArray(new MemoryBinaryReader(Header(100000, 16)), 264, OneSequence(), 1, 1));
        Assert.IsEmpty(M2RibbonEmitter.ReadArray(new MemoryBinaryReader(Header(3, 1 << 30)), OneSequence(), 1, 1));
    }

    [Test]
    public void RibbonLayoutIs176Bytes()
    {
        var stream = new MemoryStream(new byte[ArrayOffset + 2 * M2RibbonEmitter.Size]);
        var writer = new BinaryWriter(stream);
        writer.Write(2);
        writer.Write(ArrayOffset);
        for (int i = 0; i < 2; ++i)
        {
            int start = ArrayOffset + i * M2RibbonEmitter.Size;
            writer.Seek(start, SeekOrigin.Begin);
            writer.Write(-1);
            writer.Write(0);
            writer.Write(1f); writer.Write(2f); writer.Write(3f);
            writer.Seek(start + 0x74, SeekOrigin.Begin);
            writer.Write(30f + i);  // edges per second
            writer.Write(0.5f);     // edge life time
            writer.Write(1.25f);    // gravity
            writer.Write((ushort)1);
            writer.Write((ushort)2);
        }
        var ribbons = M2RibbonEmitter.ReadArray(new MemoryBinaryReader(stream.ToArray()), OneSequence(), 1, 1);

        Assert.AreEqual(2, ribbons.Length);
        Assert.AreEqual(31f, ribbons[1].EdgesPerSecond);
        Assert.AreEqual(0.5f, ribbons[1].EdgeLifetime);
        Assert.AreEqual(1.25f, ribbons[1].Gravity);
        Assert.AreEqual(1, ribbons[1].TextureRows);
        Assert.AreEqual(2, ribbons[1].TextureColumns);
        Assert.AreEqual(new Vector3(1, 2, 3), ribbons[1].Position);
    }
}
