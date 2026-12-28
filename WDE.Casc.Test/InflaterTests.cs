using System.IO.Compression;
using NUnit.Framework;
using WDE.Casc.Internal;

namespace WDE.Casc.Test;

public class InflaterTests
{
    private static IEnumerable<byte[]> Samples()
    {
        yield return [];
        yield return [42];
        yield return Make.Text(1, 10);
        yield return Make.Text(2, 300);
        yield return Make.Text(3, 5000);
        yield return Make.Text(4, 400_000);
        yield return Make.Bytes(5, 100);
        yield return Make.Bytes(6, 70_000);
        yield return new byte[100_000]; // runs: the distance of one
        // patterns of every short period, to copy a match over itself
        for (int period = 2; period <= 20; period++)
        {
            var pattern = new byte[3000 + period];
            for (int i = 0; i < pattern.Length; i++)
                pattern[i] = (byte)(i % period * 7 + period);
            yield return pattern;
        }
        // text with noise in it: literals and matches mixed, long codes
        var mixed = Make.Text(7, 200_000);
        var random = new Random(8);
        for (int i = 0; i < mixed.Length; i += random.Next(1, 40))
            mixed[i] = (byte)random.Next(256);
        yield return mixed;
        // bytes of a skewed spread: codes of very different lengths
        var skewed = new byte[150_000];
        for (int i = 0; i < skewed.Length; i++)
            skewed[i] = (byte)Math.Min(255, (int)(-Math.Log(1 - random.NextDouble()) * 12));
        yield return skewed;
    }

    private static readonly CompressionLevel[] Levels =
        [CompressionLevel.NoCompression, CompressionLevel.Fastest, CompressionLevel.Optimal, CompressionLevel.SmallestSize];

    [Test]
    public void Zlib_RoundTrip_AllSamplesAndLevels()
    {
        int index = 0;
        foreach (var sample in Samples())
        {
            foreach (var level in Levels)
            {
                var packed = Make.Zlib(sample, level);
                var output = new byte[sample.Length];
                int written = Inflater.ForThread.InflateZlib(packed, output);
                Assert.AreEqual(sample.Length, written, $"sample {index} level {level}");
                Assert.IsTrue(output.AsSpan().SequenceEqual(sample), $"sample {index} level {level}");
            }
            index++;
        }
    }

    [Test]
    public void RawDeflate_RoundTrip()
    {
        foreach (var sample in Samples())
        {
            var packed = Make.Deflate(sample);
            var output = new byte[sample.Length];
            Assert.AreEqual(sample.Length, Inflater.ForThread.Inflate(packed, output));
            Assert.IsTrue(output.AsSpan().SequenceEqual(sample));
        }
    }

    [Test]
    public void ShortDestination_GetsTheStart()
    {
        foreach (var sample in Samples().Where(s => s.Length > 10))
        {
            foreach (var level in Levels)
            {
                var packed = Make.Zlib(sample, level);
                foreach (int length in new[] { 0, 1, 7, sample.Length / 2, sample.Length - 1 })
                {
                    // bytes after the destination must stay as they are
                    var output = new byte[length + 32];
                    output.AsSpan().Fill(0xEE);
                    int written = Inflater.ForThread.InflateZlib(packed, output.AsSpan(0, length));
                    Assert.AreEqual(length, written);
                    Assert.IsTrue(output.AsSpan(0, length).SequenceEqual(sample.AsSpan(0, length)));
                    Assert.IsTrue(output.AsSpan(length).IndexOfAnyExcept((byte)0xEE) < 0, "wrote after the destination");
                }
            }
        }
    }

    [Test]
    public void LongDestination_SaysHowMuchWasWritten()
    {
        var sample = Make.Text(11, 9000);
        var output = new byte[20000];
        Assert.AreEqual(9000, Inflater.ForThread.InflateZlib(Make.Zlib(sample), output));
        Assert.IsTrue(output.AsSpan(0, 9000).SequenceEqual(sample));
    }

    [Test]
    public void FixedCodes_Block()
    {
        // a block with the fixed codes, by hand: the literal 'a' (code 0x91 of 8 bits) and the end of block (7 zeros)
        // bits, first bit of the stream first: 1 (last block), 10 (fixed), 10010001, 0000000
        var output = new byte[1];
        Assert.AreEqual(1, Inflater.ForThread.Inflate([0x4B, 0x04, 0x00], output));
        Assert.AreEqual((byte)'a', output[0]);
    }

    [Test]
    public void StoredBlock_ByHand()
    {
        byte[] packed = [0x01, 0x03, 0x00, 0xFC, 0xFF, 1, 2, 3];
        var output = new byte[3];
        Assert.AreEqual(3, Inflater.ForThread.Inflate(packed, output));
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, output);
    }

    [Test]
    public void DamagedData_IsAnErrorNotACrash()
    {
        var sample = Make.Text(12, 50_000);
        var packed = Make.Zlib(sample);
        var output = new byte[sample.Length];

        // cut short
        foreach (int length in new[] { 0, 1, 2, 3, 10, packed.Length / 2, packed.Length - 20 })
            Assert.Throws<CascException>(() => Inflater.ForThread.InflateZlib(packed.AsSpan(0, length), output), $"cut at {length}");

        // a wrong header
        var wrongHeader = (byte[])packed.Clone();
        wrongHeader[0] = 0x79;
        Assert.Throws<CascException>(() => Inflater.ForThread.InflateZlib(wrongHeader, output));

        // noise instead of the data: an error or some bytes, never a write out of the destination
        var random = new Random(13);
        for (int round = 0; round < 300; round++)
        {
            var noise = (byte[])packed.Clone();
            int from = random.Next(2, noise.Length - 1);
            int count = Math.Min(random.Next(1, 200), noise.Length - from);
            random.NextBytes(noise.AsSpan(from, count));
            var guarded = new byte[sample.Length + 64];
            guarded.AsSpan(sample.Length).Fill(0xEE);
            try
            {
                Inflater.ForThread.InflateZlib(noise, guarded.AsSpan(0, sample.Length));
            }
            catch (CascException)
            {
            }
            Assert.IsTrue(guarded.AsSpan(sample.Length).IndexOfAnyExcept((byte)0xEE) < 0, "wrote after the destination");
        }
    }

    [Test]
    public void ManyThreads_EachHasItsOwnTables()
    {
        var samples = Samples().Where(s => s.Length > 1000).ToArray();
        var packed = samples.Select(s => Make.Zlib(s)).ToArray();
        Parallel.For(0, 8, _ =>
        {
            for (int round = 0; round < 20; round++)
            {
                for (int i = 0; i < samples.Length; i++)
                {
                    var output = new byte[samples[i].Length];
                    Inflater.ForThread.InflateZlib(packed[i], output);
                    if (!output.AsSpan().SequenceEqual(samples[i]))
                        throw new Exception("a thread read wrong data");
                }
            }
        });
    }

#if !DEBUG // only optimized code keeps everything on the stack
    [Test]
    public void NoAllocation_ForACall()
    {
        var sample = Make.Text(14, 100_000);
        var packed = Make.Zlib(sample);
        var output = new byte[sample.Length];
        for (int i = 0; i < 50; i++)
            Inflater.ForThread.InflateZlib(packed, output);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
            Inflater.ForThread.InflateZlib(packed, output);
        // taken before the check, which itself allocates
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(0, allocated);
    }
#endif
}
