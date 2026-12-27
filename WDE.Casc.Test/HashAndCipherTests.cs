using System.Text;
using NUnit.Framework;
using WDE.Casc.Internal;

namespace WDE.Casc.Test;

public class HashAndCipherTests
{
    // the vectors which come with the hash function itself
    [TestCase("", 0u, 0u, 0xdeadbeefu, 0xdeadbeefu)]
    [TestCase("", 0u, 0xdeadbeefu, 0xbd5b7ddeu, 0xdeadbeefu)]
    [TestCase("", 0xdeadbeefu, 0xdeadbeefu, 0x9c093ccdu, 0xbd5b7ddeu)]
    [TestCase("Four score and seven years ago", 0u, 0u, 0x17770551u, 0xce7226e6u)]
    [TestCase("Four score and seven years ago", 0u, 1u, 0xe3607caeu, 0xbd371de4u)]
    [TestCase("Four score and seven years ago", 1u, 0u, 0xcd628161u, 0x6cbea4b3u)]
    public void Jenkins_KnownVectors(string text, uint seedC, uint seedB, uint expectedC, uint expectedB)
    {
        uint pc = seedC, pb = seedB;
        Jenkins.HashLittle2(Encoding.ASCII.GetBytes(text), ref pc, ref pb);
        Assert.AreEqual(expectedC, pc);
        Assert.AreEqual(expectedB, pb);
    }

    [Test]
    public void Jenkins_EveryLengthOfTheLastBlock()
    {
        // the hash of n bytes must not depend on what is after them, for every length around the size of a block
        var data = Make.Bytes(3, 64);
        var seen = new HashSet<ulong>();
        for (int length = 0; length <= 40; length++)
        {
            uint c1 = 0, b1 = 0, c2 = 0, b2 = 0;
            Jenkins.HashLittle2(data.AsSpan(0, length), ref c1, ref b1);
            var copy = data.AsSpan(0, length).ToArray();
            Jenkins.HashLittle2(copy, ref c2, ref b2);
            Assert.AreEqual(c1, c2);
            Assert.AreEqual(b1, b2);
            Assert.IsTrue(seen.Add(((ulong)c1 << 32) | b1), "lengths give different hashes");
        }
    }

    [Test]
    public void FileNameHash_IgnoresCaseAndKindOfSlash()
    {
        ulong hash = CascStorage.HashFileName("WORLD\\MAPS\\AZEROTH\\AZEROTH.WDT");
        Assert.AreEqual(hash, CascStorage.HashFileName("World\\Maps\\Azeroth\\Azeroth.wdt"));
        Assert.AreEqual(hash, CascStorage.HashFileName("world/maps/azeroth/azeroth.wdt"));
        Assert.AreNotEqual(hash, CascStorage.HashFileName("world/maps/azeroth/azeroth.wdl"));

        // the hash is of the upper case name: the two halves the other way round than the function gives them
        uint pc = 0, pb = 0;
        Jenkins.HashLittle2("WORLD\\MAPS\\AZEROTH\\AZEROTH.WDT"u8, ref pc, ref pb);
        Assert.AreEqual(((ulong)pc << 32) | pb, hash);
    }

    [Test]
    public void FileNameHash_LongName()
    {
        var name = new string('a', 2000) + "/x.blp";
        Assert.AreEqual(CascStorage.HashFileName(name), CascStorage.HashFileName(name.ToUpperInvariant().Replace('/', '\\')));
    }

    [Test]
    public void Salsa20_KnownVector_Key128()
    {
        // ECRYPT, Salsa20/20, key of 128 bits, set 1, vector 0: key 80 00 .. 00, vector of zeros
        var stream = new byte[64];
        Salsa20.Transform(stream, 0x80, 0, 0);
        Assert.AreEqual(
            "4DFA5E481DA23EA09A31022050859936DA52FCEE218005164F267CB65F5CFD7F2B4F97E0FF16924A52DF269515110A07F9E460BC65EF95DA58F740B7D1DBB0AA",
            Convert.ToHexString(stream));
    }

    [Test]
    public void Salsa20_AnyLength_SameStreamAndBackAgain()
    {
        var whole = new byte[300];
        Salsa20.Transform(whole, 0x1122334455667788, 0x99AABBCCDDEEFF00, 0x0102030405060708);
        foreach (int length in new[] { 1, 63, 64, 65, 128, 200 })
        {
            var part = new byte[length];
            Salsa20.Transform(part, 0x1122334455667788, 0x99AABBCCDDEEFF00, 0x0102030405060708);
            Assert.IsTrue(part.AsSpan().SequenceEqual(whole.AsSpan(0, length)), $"length {length}");
        }

        var data = Make.Bytes(9, 1000);
        var copy = (byte[])data.Clone();
        Salsa20.Transform(copy, 5, 6, 7);
        Assert.IsFalse(copy.AsSpan().SequenceEqual(data));
        Salsa20.Transform(copy, 5, 6, 7);
        Assert.IsTrue(copy.AsSpan().SequenceEqual(data));
    }

    [TestCase("Key", "Plaintext", "BBF316E8D940AF0AD3")]
    [TestCase("Wiki", "pedia", "1021BF0420")]
    [TestCase("Secret", "Attack at dawn", "45A01F645FC35B383552544B9BF5")]
    public void Arc4_KnownVectors(string key, string text, string expected)
    {
        var data = Encoding.ASCII.GetBytes(text);
        Arc4.Transform(data, Encoding.ASCII.GetBytes(key));
        Assert.AreEqual(expected, Convert.ToHexString(data));
    }

    [Test]
    public void TactKeyTable_AddFindAndText()
    {
        var keys = new TactKeyTable();
        Assert.Greater(keys.Count, 100);
        // a key every World of Warcraft storage is known to use
        Assert.IsTrue(keys.Contains(0xFA505078126ACB3E));

        var empty = new TactKeyTable(false);
        Assert.AreEqual(0, empty.Count);
        Assert.IsFalse(empty.Contains(1));
        var key = Make.Bytes(1, 16);
        empty.AddKey(0, key); // a name of zero is a name like any other
        empty.AddKey(0xAABBCCDD11223344, Make.Bytes(2, 16));
        var read = new byte[16];
        Assert.IsTrue(empty.TryGetKey(0, read));
        CollectionAssert.AreEqual(key, read);
        Assert.IsTrue(empty.TryGetKey(0xAABBCCDD11223344, read));
        CollectionAssert.AreEqual(Make.Bytes(2, 16), read);
        // the same name again replaces the key
        empty.AddKey(0xAABBCCDD11223344, key);
        empty.TryGetKey(0xAABBCCDD11223344, read);
        CollectionAssert.AreEqual(key, read);
        Assert.AreEqual(2, empty.Count);

        int added = empty.AddKeysFromText(
            "# a comment\n" +
            "FA505078126ACB3E BDC51862ABED79B2DE48C8E7E66C6200\r\n" +
            "key-00000000000000FF = 000102030405060708090A0B0C0D0E0F\n" +
            "not a key\n" +
            "FA505078126ACB3E;00000000000000000000000000000001\n");
        Assert.AreEqual(3, added);
        Assert.AreEqual(4, empty.Count);
        Assert.IsTrue(empty.TryGetKey(0xFF, read));
        Assert.AreEqual("000102030405060708090A0B0C0D0E0F", Convert.ToHexString(read));
        Assert.IsTrue(empty.TryGetKey(0xFA505078126ACB3E, read));
        Assert.AreEqual("00000000000000000000000000000001", Convert.ToHexString(read));

        var names = new ulong[10];
        Assert.AreEqual(4, empty.CopyKeyNames(names));
        CollectionAssert.AreEquivalent(new[] { 0UL, 0xAABBCCDD11223344UL, 0xFA505078126ACB3EUL, 0xFFUL }, names.Take(4));
    }

    [Test]
    public void CascKey_ParseAndPrint()
    {
        var key = CascKey.Parse("36bcdd3a73972d9dc5dfd8f7f8c52df8");
        Assert.AreEqual("36bcdd3a73972d9dc5dfd8f7f8c52df8", key.ToString());
        var bytes = new byte[16];
        key.CopyTo(bytes);
        Assert.AreEqual(0x36, bytes[0]);
        Assert.AreEqual(0xf8, bytes[15]);
        Assert.AreEqual(key, new CascKey(bytes));
        Assert.IsFalse(CascKey.TryParse("36bc", out _));
        Assert.IsFalse(CascKey.TryParse("zzbcdd3a73972d9dc5dfd8f7f8c52df8", out _));
    }
}
