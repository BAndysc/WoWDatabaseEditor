using NUnit.Framework;
using WDE.Casc.Internal;

namespace WDE.Casc.Test;

public class BlteTests
{
    private const ulong KeyName = 0x1122334455667788;
    private static readonly byte[] Key = Make.Bytes(77, 16);

    private static TactKeyTable Keys(bool withKey = true)
    {
        var keys = new TactKeyTable(false);
        if (withKey)
            keys.AddKey(KeyName, Key);
        return keys;
    }

    private static byte[] Decode(byte[] blte, int size, TactKeyTable? keys = null, bool verify = false)
    {
        var output = new byte[size];
        // the decoder changes its input (it decrypts in place): give it a copy
        int written = Blte.Decode((byte[])blte.Clone(), output, keys ?? Keys(), verify);
        Assert.AreEqual(size, written);
        return output;
    }

    [Test]
    public void PlainFrames()
    {
        var a = Make.Bytes(1, 1000);
        var b = Make.Bytes(2, 1);
        var blte = Make.Blte((Make.PlainFrame(a), a.Length), (Make.PlainFrame(b), b.Length));
        CollectionAssert.AreEqual(Make.Concat(a, b), Decode(blte, 1001));
    }

    [Test]
    public void ZlibFrames()
    {
        var a = Make.Text(1, 70_000);
        var b = Make.Text(2, 300);
        var blte = Make.Blte((Make.ZlibFrame(a), a.Length), (Make.ZlibFrame(b), b.Length));
        CollectionAssert.AreEqual(Make.Concat(a, b), Decode(blte, a.Length + b.Length, verify: true));
    }

    [Test]
    public void NoTableOfFrames_OneFrame()
    {
        var content = Make.Text(3, 5000);
        CollectionAssert.AreEqual(content, Decode(Make.BlteSingle(Make.ZlibFrame(content)), content.Length));
        CollectionAssert.AreEqual(content, Decode(Make.BlteSingle(Make.PlainFrame(content)), content.Length));
    }

    [TestCase('S')]
    [TestCase('A')]
    public void EncryptedFrames_EachWithItsOwnVector(char cipher)
    {
        var a = Make.Text(4, 3000);
        var b = Make.Bytes(5, 500);
        var c = Make.Text(6, 100);
        var blte = Make.Blte(
            (Make.EncryptedFrame(KeyName, Key, 0xCAFEBABE, 0, Make.ZlibFrame(a), cipher), a.Length),
            (Make.PlainFrame(b), b.Length),
            (Make.EncryptedFrame(KeyName, Key, 0xCAFEBABE, 2, Make.PlainFrame(c), cipher), c.Length));
        CollectionAssert.AreEqual(Make.Concat(a, b, c), Decode(blte, a.Length + b.Length + c.Length, verify: true));
    }

    [Test]
    public void EncryptedFrame_WithoutTheKey_ReadsAsZeros()
    {
        var a = Make.Text(4, 3000);
        var b = Make.Bytes(5, 500);
        var blte = Make.Blte(
            (Make.EncryptedFrame(KeyName, Key, 1, 0, Make.ZlibFrame(a)), a.Length),
            (Make.PlainFrame(b), b.Length));
        var keys = Keys(false);
        var output = Decode(blte, a.Length + b.Length, keys);
        CollectionAssert.AreEqual(Make.Concat(new byte[a.Length], b), output);
        Assert.AreEqual(KeyName, keys.LastMissingKey);
        Assert.AreEqual(1, keys.MissingKeyCount);

        // with the key added the same data reads
        keys.AddKey(KeyName, Key);
        CollectionAssert.AreEqual(Make.Concat(a, b), Decode(blte, a.Length + b.Length, keys));
    }

    [Test]
    public void NestedBlte()
    {
        var a = Make.Text(7, 2000);
        var b = Make.Text(8, 3000);
        var inner = Make.Blte((Make.ZlibFrame(a), a.Length), (Make.PlainFrame(b), b.Length));
        var c = Make.Bytes(9, 10);
        var blte = Make.Blte((Make.NestedFrame(inner), a.Length + b.Length), (Make.PlainFrame(c), c.Length));
        CollectionAssert.AreEqual(Make.Concat(a, b, c), Decode(blte, a.Length + b.Length + c.Length));
    }

    [Test]
    public void ShortDestination_GetsTheStart()
    {
        var a = Make.Text(10, 2000);
        var b = Make.Bytes(11, 3000);
        var c = Make.Text(12, 4000);
        var all = Make.Concat(a, b, c);
        var blte = Make.Blte((Make.ZlibFrame(a), a.Length), (Make.PlainFrame(b), b.Length),
            (Make.EncryptedFrame(KeyName, Key, 3, 2, Make.ZlibFrame(c)), c.Length));
        foreach (int length in new[] { 1, 1999, 2000, 2001, 4999, 5000, 5001, 8999 })
            CollectionAssert.AreEqual(all.AsSpan(0, length).ToArray(), Decode(blte, length), $"length {length}");
    }

    [Test]
    public void Verify_FindsADamagedFrame()
    {
        var a = Make.Bytes(13, 1000);
        var blte = Make.Blte((Make.PlainFrame(a), a.Length));
        blte[^1] ^= 1;
        var output = new byte[1000];
        Assert.Throws<CascException>(() => Blte.Decode((byte[])blte.Clone(), output, Keys(), true));
        // without the check the damaged byte is simply read
        Assert.AreEqual(1000, Blte.Decode((byte[])blte.Clone(), output, Keys(), false));
    }

    [Test]
    public void DamagedHeaders_AreErrors()
    {
        var output = new byte[100];
        var keys = Keys();
        Assert.Throws<CascException>(() => Blte.Decode(new byte[4], output, keys, false));
        Assert.Throws<CascException>(() => Blte.Decode("BLTX\0\0\0\0N123"u8.ToArray(), output, keys, false));
        Assert.Throws<CascException>(() => Blte.Decode(Make.BlteSingle([(byte)'Q', 1, 2]), output, keys, false));

        // a frame which says it is longer than the data
        var blte = Make.Blte((Make.PlainFrame(new byte[50]), 50));
        blte[15] = 200;
        Assert.Throws<CascException>(() => Blte.Decode(blte, output, keys, false));

        // an encrypted frame inside an encrypted frame is not let through
        var twice = Make.EncryptedFrame(KeyName, Key, 1, 0, Make.EncryptedFrame(KeyName, Key, 1, 0, Make.PlainFrame(new byte[10])));
        Assert.Throws<CascException>(() => Blte.Decode(Make.Blte((twice, 10)), output, keys, false));
    }

    [Test]
    public void DataStart_WithAndWithoutTheHeaderOfTheArchive()
    {
        var blte = Make.BlteSingle(Make.PlainFrame([1, 2, 3]));
        Assert.AreEqual(0, Blte.DataStart(blte));
        Assert.AreEqual(Blte.ArchiveHeaderSize, Blte.DataStart(Make.Concat(new byte[30], blte)));
    }
}
