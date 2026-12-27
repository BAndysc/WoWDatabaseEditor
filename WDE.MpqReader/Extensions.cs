using System.Diagnostics;
using WDE.Common.MPQ;
using WDE.MpqReader.Structures;

namespace WDE.MpqReader
{
    public static class Extensions
    {
        public static byte[]? ReadFile(this IMpqArchive archive, FileId path)
        {
            var size = archive.GetFileSize(path.ToString());
            if (!size.HasValue)
                return null;

            var buf = new byte[size.Value];
            archive.ReadFile(buf, (int)size.Value, path.ToString());
            return buf;
        }

        public static PooledArray<byte>? ReadFilePool(this IMpqArchive archive, FileId path, int? maxReadBytes = null)
        {
            var size = archive.GetFileSize(path.ToString());
            if (!size.HasValue)
                return null;

            int wanted = maxReadBytes.HasValue ? Math.Min(size.Value, maxReadBytes.Value) : size.Value;
            // the managed reader gives a file only as a whole (it writes all of it to the buffer, however little was
            // asked for): the start of a file is then cut out of the whole file
            int toRead = archive.Library == MpqLibrary.Managed ? size.Value : wanted;

            var buf = new PooledArray<byte>(toRead);
            int? read;
            try
            {
                read = archive.ReadFile(buf.AsArray(), toRead, path.ToString());
            }
            catch
            {
                buf.Dispose();
                throw;
            }
            if (read != toRead)
            {
                buf.Dispose();
                throw new Exception("Couldn't load file " + path);
            }
            if (wanted < toRead)
                buf.Shrink(wanted);
            return buf;
        }
    }
}