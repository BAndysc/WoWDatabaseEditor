using System;
using System.Text;
using NUnit.Framework;

namespace TheEngine.Test.Utils
{
    public class Utf8TextTests
    {
        private enum Kind { None, Second }

        private static string Make(ref Utf8Text text) => Encoding.UTF8.GetString(text.AsSpan());

        [Test]
        public void LiteralsAndValues()
        {
            int entry = 42;
            float height = 1.2345f;
            Assert.AreEqual("Unit: Lou (42), 1.23", Make($"Unit: {"Lou"} ({entry}), {height:0.##}"));
        }

        [Test]
        public void EnumsTimesAndNulls()
        {
            string? none = null;
            Assert.AreEqual("Second 00:01:05.250 []", Make($"{Kind.Second} {TimeSpan.FromMilliseconds(65250):hh\\:mm\\:ss\\.fff} [{none}]"));
        }

        [Test]
        public void Utf8AndNotAscii()
        {
            Assert.AreEqual("zażółć gęślą", Make($"zażółć {"gęślą"u8}"));
        }

        [Test]
        public void NullTerminated()
        {
            Utf8Text text = $"ab{1}";
            var bytes = text.AsNullTerminated();
            Assert.AreEqual(4, bytes.Length);
            Assert.AreEqual(0, bytes[3]);
        }

        [Test]
        public void TooLongIsCutAtWholeCharacter()
        {
            var longText = new string('ż', Utf8Text.MaxLength); // two bytes each
            Utf8Text text = $"a{longText}";
            var bytes = text.AsSpan();
            Assert.LessOrEqual(bytes.Length, Utf8Text.MaxLength);
            // an odd number of bytes: 'a' and whole letters only
            Assert.AreEqual(1, bytes.Length % 2);
            Assert.AreEqual("a" + new string('ż', (bytes.Length - 1) / 2), Encoding.UTF8.GetString(bytes));
        }

        [Test]
        public void AllocatesNothing()
        {
            int value = 7;
            float number = 3.5f;
            Make1(value, number); // the buffer of the thread is made here
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; ++i)
                Make1(value + i, number);
            // not one object for a text: something made once by the runtime on the way is not counted
            Assert.Less(GC.GetAllocatedBytesForCurrentThread() - before, 100);
        }

        private static int Make1(int value, float number)
        {
            Utf8Text text = $"Position: {number:0.##}, {value} {(uint)value:X} {"name"}";
            return text.AsSpan().Length;
        }
    }
}
