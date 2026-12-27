// Original code by https://github.com/Thenarden/nmpq 
// Apache-2.0 License
using System.IO;
using System.IO.Compression;
using ICSharpCode.SharpZipLib.BZip2;

namespace WDE.MPQ
{
    static class Compression
    {
        public static int BZip2Decompress(byte[] input, int start, int length, byte[] output)
        {
            using var inputStream = new MemoryStream(input, start, length);
            using var outputStream = new MemoryStream(output, true);
            BZip2.Decompress(inputStream, outputStream, false);
            return (int)outputStream.Position;
        }
        
        public static int Deflate(byte[] input, int start, int length, byte[] output) => DeflateTo(input, start, length, output);
        
        public static byte[] BZip2Decompress(byte[] input, int start, int length)
        {
            using var inputStream = new MemoryStream(input, start, length);
            using var outputStream = new MemoryStream();
            BZip2.Decompress(inputStream, outputStream, false);
            return outputStream.ToArray();
        }

        public static int DeflateTo(byte[] from, int start, int length, Span<byte> to)
        {
            using var memory = new NoAllocMemoryStream(from, start, length);
            using var inflater = new ZLibStream(memory, CompressionMode.Decompress);
            return inflater.ReadAtLeast(to, to.Length, false);
        }

        private class NoAllocMemoryStream : Stream
        {
            private byte[] array;
            private long startPosition;
            private long position;
            private long endPosition;
            public override void Flush() { }

            public NoAllocMemoryStream(byte[] array, int start, int length)
            {
                this.array = array;
                startPosition = start;
                position = start;
                endPosition = start + length;
            }
            
            public override int Read(byte[] buffer, int offset, int count)
            {
                var left = endPosition - position;
                var toCopyLength = Math.Min(count, left); // never copy more than we have
                Array.Copy(array, position, buffer, offset, toCopyLength);
                position += toCopyLength;
                return (int)toCopyLength;
            }

            public override long Seek(long offset, SeekOrigin origin)
            {
                switch (origin)
                {
                    case SeekOrigin.Begin:
                        position = startPosition + offset;
                        break;
                    case SeekOrigin.Current:
                        position += offset;
                        break;
                    case SeekOrigin.End:
                        position = endPosition - offset;
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(origin), origin, null);
                }

                return position;
            }

            public override void SetLength(long value)
            {
                throw new NotImplementedException();
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                throw new NotImplementedException();
            }

            public override bool CanRead => true;
            public override bool CanSeek => true;
            public override bool CanWrite => false;
            public override long Length => endPosition - startPosition;

            public override long Position
            {
                get => position - startPosition;
                set => position = value + startPosition;
            }
        }
    }
}