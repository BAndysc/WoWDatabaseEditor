using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using SixLabors.ImageSharp.PixelFormats;
using WDE.MpqReader.Structures;

namespace WDE.MapSpawns.Test;

public class BlpTests
{
    private const int HeaderSize = 148;

    private static byte[] CreateFile(BLP.ColorEncoding encoding, byte alphaDepth, BLP.PixelFormat format, uint width, uint height, params byte[][] levels)
    {
        var stream = new MemoryStream();
        var writer = new BinaryWriter(stream);
        writer.Write(0x32504C42);
        writer.Write(1);
        writer.Write((byte)encoding);
        writer.Write(alphaDepth);
        writer.Write((byte)format);
        writer.Write((byte)(levels.Length > 1 ? 1 : 0));
        writer.Write(width);
        writer.Write(height);
        int offset = HeaderSize;
        for (int i = 0; i < 16; ++i)
        {
            writer.Write(i < levels.Length ? offset : 0);
            offset += i < levels.Length ? levels[i].Length : 0;
        }
        for (int i = 0; i < 16; ++i)
            writer.Write(i < levels.Length ? levels[i].Length : 0);
        foreach (var level in levels)
            writer.Write(level);
        return stream.ToArray();
    }

    private static byte[] Level(int size, byte value) => Enumerable.Repeat(value, size).ToArray();

    [TestCase((byte)0, BLP.PixelFormat.Dxt1, DXTDecompression.DXTFlags.DXT1, 8)]
    [TestCase((byte)1, BLP.PixelFormat.Dxt1, DXTDecompression.DXTFlags.DXT1, 8)]
    [TestCase((byte)8, BLP.PixelFormat.Dxt3, DXTDecompression.DXTFlags.DXT3, 16)]
    [TestCase((byte)8, BLP.PixelFormat.Dxt5, DXTDecompression.DXTFlags.DXT5, 16)]
    public void Compressed_KeepsTheBlocks(byte alphaDepth, BLP.PixelFormat format, DXTDecompression.DXTFlags expected, int block)
    {
        var levels = new[] { Level(4 * block, 1), Level(block, 2), Level(block, 3), Level(block, 4) };
        var file = CreateFile(BLP.ColorEncoding.Dxt, alphaDepth, format, 8, 8, levels);
        var blp = new BLP(file, 0, file.Length, 0, true);
        Assert.That(blp.CompressedFormat, Is.EqualTo(expected));
        Assert.That(blp.CompressedLevels, Is.EqualTo(4));
        Assert.That(blp.CompressedData, Is.EqualTo(levels.SelectMany(l => l).ToArray()));
        Assert.That(blp.Data, Is.Empty);
    }

    [Test]
    public void TwoChannelTexturesAreDecompressed()
    {
        // red: 200, then all of the second colour (10); green: the first colour everywhere
        byte[] block =
        {
            200, 10, 0b01_001_000, 0b1_001_001_0, 0b001_001_00, 0b01_001_001, 0b1_001_001_0, 0b001_001_00,
            77, 0, 0, 0, 0, 0, 0, 0
        };
        var file = CreateFile(BLP.ColorEncoding.Dxt, 0, BLP.PixelFormat.Bc5, 4, 4, block, block, block);
        var blp = new BLP(file, 0, file.Length, 0, true);
        Assert.That(blp.CompressedData, Is.Null);
        Assert.That(blp.Data[0][0], Is.EqualTo(new Rgba32(200, 77, 255, 255)));
        Assert.That(blp.Data[0].Skip(1), Is.All.EqualTo(new Rgba32(10, 77, 255, 255)));
    }

    [Test]
    public void Compressed_SkipsLevelsBiggerThanTheLimit()
    {
        var file = CreateFile(BLP.ColorEncoding.Dxt, 0, BLP.PixelFormat.Dxt1, 8, 8, Level(32, 1), Level(8, 2), Level(8, 3), Level(8, 4));
        var blp = new BLP(file, 0, file.Length, 4, true);
        Assert.That(blp.RealWidth, Is.EqualTo(4));
        Assert.That(blp.CompressedLevels, Is.EqualTo(3));
        Assert.That(blp.CompressedData![0], Is.EqualTo(2));
        Assert.That(blp.CompressedData, Has.Length.EqualTo(24));
    }

    [Test]
    public void Compressed_DropsBrokenLevels()
    {
        var file = CreateFile(BLP.ColorEncoding.Dxt, 0, BLP.PixelFormat.Dxt1, 8, 8, Level(32, 1), Level(8, 2), Level(2, 3), Level(2, 4));
        var blp = new BLP(file, 0, file.Length, 0, true);
        Assert.That(blp.CompressedLevels, Is.EqualTo(2));
        Assert.That(blp.CompressedData, Has.Length.EqualTo(40));
    }

    [Test]
    public void Compressed_HasAllLevelsOfWideTextures()
    {
        var file = CreateFile(BLP.ColorEncoding.Dxt, 0, BLP.PixelFormat.Dxt1, 16, 4, Level(32, 1), Level(16, 2), Level(8, 3), Level(8, 4), Level(8, 5), Level(8, 6));
        var blp = new BLP(file, 0, file.Length, 0, true);
        Assert.That(blp.CompressedLevels, Is.EqualTo(5)); // 16, 8, 4, 2, 1
    }

    [Test]
    public void WithoutSmallerLevels_IsDecompressed()
    {
        // they have to be generated from pixels
        var file = CreateFile(BLP.ColorEncoding.Dxt, 0, BLP.PixelFormat.Dxt1, 4, 4, Level(8, 255));
        var blp = new BLP(file, 0, file.Length, 0, true);
        Assert.That(blp.CompressedData, Is.Null);
        Assert.That(blp.Data[0], Has.Length.EqualTo(16));
    }

    [Test]
    public void Uncompressed_IsStoredAsBgra()
    {
        var file = CreateFile(BLP.ColorEncoding.Argb8888, 8, BLP.PixelFormat.Argb8888, 1, 1, new byte[] { 10, 20, 30, 40 });
        var blp = new BLP(file, 0, file.Length);
        Assert.That(blp.Data[0][0], Is.EqualTo(new Rgba32(30, 20, 10, 40)));
    }
}
