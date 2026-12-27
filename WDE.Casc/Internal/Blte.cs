using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace WDE.Casc.Internal;

/// <summary>A buffer for the encoded bytes of a file while it is decoded. Each thread keeps one for the usual sizes,
/// so reading a file allocates nothing; a very big file takes its buffer from the shared pool.</summary>
internal static class Scratch
{
    private const int MaxKeptPerThread = 2 * 1024 * 1024;

    [ThreadStatic] private static byte[]? threadBuffer;

    public static byte[] Rent(int size, out bool pooled)
    {
        if (size > MaxKeptPerThread)
        {
            pooled = true;
            return ArrayPool<byte>.Shared.Rent(size);
        }

        pooled = false;
        var buffer = threadBuffer;
        if (buffer == null || buffer.Length < size)
        {
            int capacity = 64 * 1024;
            while (capacity < size)
                capacity *= 2;
            threadBuffer = buffer = GC.AllocateUninitializedArray<byte>(capacity);
        }
        return buffer;
    }

    public static void Return(byte[] buffer, bool pooled)
    {
        if (pooled)
            ArrayPool<byte>.Shared.Return(buffer);
    }
}

/// <summary>Decodes the BLTE form of a file: a table of frames, each plain, compressed, encrypted or BLTE again.</summary>
internal static class Blte
{
    /// <summary>In an archive each file has 30 bytes before its BLTE data (its key, its size and checksums).</summary>
    public const int ArchiveHeaderSize = 30;

    public const uint Magic = 0x45544C42; // "BLTE"
    private const int MaxDepth = 4;

    /// <summary>Reads exactly the bytes asked for, from a place in a file.</summary>
    public static void ReadFully(SafeFileHandle handle, Span<byte> buffer, long offset)
    {
        while (buffer.Length > 0)
        {
            int read = RandomAccess.Read(handle, buffer, offset);
            if (read <= 0)
                throw new CascException("An archive of the storage is shorter than its index says");
            buffer = buffer.Slice(read);
            offset += read;
        }
    }

    /// <summary>Where the BLTE data starts in the bytes an index entry points to: after the 30 bytes header of
    /// the archive, or (some storages have such files) right at the start.</summary>
    public static int DataStart(ReadOnlySpan<byte> encoded)
    {
        if (encoded.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(encoded) == Magic)
            return 0;
        return Math.Min(ArchiveHeaderSize, encoded.Length);
    }

    /// <summary>Decodes BLTE data to the destination and returns how many bytes were written. A destination
    /// shorter than the content gets the start of the content. The data is changed: encrypted frames are
    /// decrypted in place.</summary>
    public static int Decode(Span<byte> blte, Span<byte> destination, TactKeyTable keys, bool verify, int depth = 0)
    {
        if (blte.Length < 8 || BinaryPrimitives.ReadUInt32LittleEndian(blte) != Magic)
            throw new CascException("The data of a file does not start with BLTE");

        int headerSize = (int)BinaryPrimitives.ReadUInt32BigEndian(blte.Slice(4));
        if (headerSize == 0)
            return DecodeFrame(blte.Slice(8), destination, 0, keys, depth);

        if (headerSize < 12 || headerSize > blte.Length)
            throw new CascException("The header of a file is damaged");
        int frameCount = (blte[9] << 16) | (blte[10] << 8) | blte[11];
        int entrySize = frameCount == 0 ? 24 : (headerSize - 12) / frameCount;
        if (entrySize < 24 || 12 + (long)frameCount * entrySize > headerSize)
            throw new CascException("The table of frames of a file is damaged");

        int written = 0;
        int position = headerSize;
        for (int i = 0; i < frameCount && written < destination.Length; i++)
        {
            var entry = blte.Slice(12 + i * entrySize, 24);
            int encodedSize = (int)BinaryPrimitives.ReadUInt32BigEndian(entry);
            int contentSize = (int)BinaryPrimitives.ReadUInt32BigEndian(entry.Slice(4));
            if (encodedSize < 0 || contentSize < 0 || encodedSize > blte.Length - position)
                throw new CascException("A frame of a file is out of its data");

            var frame = blte.Slice(position, encodedSize);
            if (verify)
                VerifyFrame(frame, entry.Slice(8, 16));

            int want = Math.Min(contentSize, destination.Length - written);
            var target = destination.Slice(written, want);
            int produced = DecodeFrame(frame, target, i, keys, depth);
            // a frame which gave less than its size is filled up with zeros
            if (produced < want)
                target.Slice(produced).Clear();
            written += want;
            position += encodedSize;
        }

        return written;
    }

    private static void VerifyFrame(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> expected)
    {
        Span<byte> hash = stackalloc byte[16];
        MD5.HashData(frame, hash);
        if (!hash.SequenceEqual(expected))
            throw new CascException("A frame of a file does not match its checksum");
    }

    /// <summary>Decodes one frame and returns how many bytes it gave (at most the length of the destination).</summary>
    public static int DecodeFrame(Span<byte> frame, Span<byte> destination, int frameIndex, TactKeyTable keys, int depth)
    {
        if (frame.Length == 0)
            return 0;

        switch (frame[0])
        {
            case (byte)'N':
            {
                int count = Math.Min(frame.Length - 1, destination.Length);
                frame.Slice(1, count).CopyTo(destination);
                return count;
            }
            case (byte)'Z':
                return Inflater.ForThread.InflateZlib(frame.Slice(1), destination);
            case (byte)'E':
                return DecodeEncrypted(frame, destination, frameIndex, keys, depth);
            case (byte)'F':
                if (depth >= MaxDepth)
                    throw new CascException("BLTE data is nested too deep");
                return Decode(frame.Slice(1), destination, keys, false, depth + 1);
            default:
                throw new CascException($"A frame of an unknown kind '{(char)frame[0]}'");
        }
    }

    private static int DecodeEncrypted(Span<byte> frame, Span<byte> destination, int frameIndex, TactKeyTable keys, int depth)
    {
        // 'E', length of the key name, the key name, length of the vector, the vector, the cipher, the data
        int position = 1;
        if (frame.Length < 3)
            throw new CascException("An encrypted frame is cut");
        int nameSize = frame[position++];
        if (nameSize > 8 || frame.Length < position + nameSize + 1)
            throw new CascException("An encrypted frame has a key name of an unknown size");
        ulong keyName = 0;
        for (int i = 0; i < nameSize; i++)
            keyName |= (ulong)frame[position + i] << (i * 8);
        position += nameSize;

        int vectorSize = frame[position++];
        if (vectorSize > 8 || frame.Length < position + vectorSize + 1)
            throw new CascException("An encrypted frame has a vector of an unknown size");
        ulong vector = 0;
        for (int i = 0; i < vectorSize; i++)
            vector |= (ulong)frame[position + i] << (i * 8);
        position += vectorSize;

        byte cipher = frame[position++];
        if (cipher != 'S' && cipher != 'A')
            throw new CascException($"An encrypted frame with an unknown cipher '{(char)cipher}'");

        if (!keys.TryGetKey(keyName, out var keyLow, out var keyHigh))
        {
            // Without the key the frame reads as zeros, so the rest of the file can still be used.
            keys.ReportMissing(keyName);
            destination.Clear();
            return destination.Length;
        }

        // each frame has its own vector: the number of the frame is mixed in
        vector ^= (uint)frameIndex;

        var inner = frame.Slice(position);
        if (cipher == 'S')
            Salsa20.Transform(inner, keyLow, keyHigh, vector);
        else
            Arc4.TransformFrame(inner, keyLow, keyHigh, vector);

        if (inner.Length > 0 && inner[0] == 'E' || depth >= MaxDepth)
            throw new CascException("An encrypted frame inside an encrypted frame");
        return DecodeFrame(inner, destination, frameIndex, keys, depth + 1);
    }
}

/// <summary>The frames of one big file in an archive, to decode them on many threads: each thread reads the
/// bytes of its frame itself. Used for the big files a storage needs when it is opened.</summary>
internal sealed class BlteFrameReader
{
    private readonly SafeFileHandle handle;
    private readonly long[] encodedOffsets; // in the archive
    private readonly int[] encodedSizes;
    private readonly long[] contentOffsets; // one more than the frames: the last is the size of the content
    private readonly bool singleFrame;

    public int FrameCount => encodedSizes.Length;
    public long ContentSize => contentOffsets[^1];
    public long ContentEnd(int frame) => contentOffsets[frame + 1];

    private BlteFrameReader(SafeFileHandle handle, long[] encodedOffsets, int[] encodedSizes, long[] contentOffsets, bool singleFrame)
    {
        this.handle = handle;
        this.encodedOffsets = encodedOffsets;
        this.encodedSizes = encodedSizes;
        this.contentOffsets = contentOffsets;
        this.singleFrame = singleFrame;
    }

    /// <summary>Reads the table of frames of a file which is at this place of an archive. The size of the content
    /// is needed when the file has no table of frames.</summary>
    public static BlteFrameReader Open(SafeFileHandle handle, long offset, long encodedSize, long contentSize)
    {
        Span<byte> header = stackalloc byte[Blte.ArchiveHeaderSize + 12];
        if (encodedSize < 8)
            throw new CascException("A file of the storage is too short");
        header.Clear();
        Blte.ReadFully(handle, header.Slice(0, (int)Math.Min(header.Length, encodedSize)), offset);
        int dataStart = Blte.DataStart(header);
        var blte = header.Slice(dataStart);
        if (BinaryPrimitives.ReadUInt32LittleEndian(blte) != Blte.Magic)
            throw new CascException("The data of a file does not start with BLTE");

        long blteStart = offset + dataStart;
        int headerSize = (int)BinaryPrimitives.ReadUInt32BigEndian(blte.Slice(4));
        if (headerSize == 0)
        {
            return new BlteFrameReader(handle, [blteStart + 8], [(int)(encodedSize - dataStart - 8)],
                [0, contentSize], true);
        }

        int frameCount = (blte[9] << 16) | (blte[10] << 8) | blte[11];
        int entrySize = frameCount == 0 ? 24 : (headerSize - 12) / frameCount;
        if (headerSize < 12 || entrySize < 24 || headerSize > encodedSize)
            throw new CascException("The table of frames of a file is damaged");

        var table = new byte[frameCount * entrySize];
        Blte.ReadFully(handle, table, blteStart + 12);
        var encodedOffsets = new long[frameCount];
        var encodedSizes = new int[frameCount];
        var contentOffsets = new long[frameCount + 1];
        long position = blteStart + headerSize;
        long content = 0;
        for (int i = 0; i < frameCount; i++)
        {
            var entry = table.AsSpan(i * entrySize);
            encodedOffsets[i] = position;
            encodedSizes[i] = (int)BinaryPrimitives.ReadUInt32BigEndian(entry);
            contentOffsets[i] = content;
            position += encodedSizes[i];
            content += BinaryPrimitives.ReadUInt32BigEndian(entry.Slice(4));
        }
        contentOffsets[frameCount] = content;
        if (position > offset + encodedSize)
            throw new CascException("The frames of a file are out of its data");
        return new BlteFrameReader(handle, encodedOffsets, encodedSizes, contentOffsets, false);
    }

    /// <summary>How many frames from the first one are needed to have this many bytes of the content.</summary>
    public int FramesFor(long contentLength)
    {
        int count = 0;
        while (count < FrameCount && contentOffsets[count] < contentLength)
            count++;
        return count;
    }

    /// <summary>Decodes some frames to their places in the destination, which starts at the start of the content.</summary>
    public void Decode(int firstFrame, int count, byte[] destination, TactKeyTable keys)
    {
        if (count <= 0)
            return;
        if (count == 1)
        {
            DecodeOne(firstFrame, destination, keys);
            return;
        }

        // biggest frames first would balance better, but frames of such files are about the same size
        Parallel.For(firstFrame, firstFrame + count, i => DecodeOne(i, destination, keys));
    }

    private void DecodeOne(int frame, byte[] destination, TactKeyTable keys)
    {
        int encodedSize = encodedSizes[frame];
        var buffer = Scratch.Rent(encodedSize, out var pooled);
        try
        {
            var encoded = buffer.AsSpan(0, encodedSize);
            Blte.ReadFully(handle, encoded, encodedOffsets[frame]);
            var target = destination.AsSpan((int)contentOffsets[frame], (int)(contentOffsets[frame + 1] - contentOffsets[frame]));
            int produced = Blte.DecodeFrame(encoded, target, singleFrame ? 0 : frame, keys, 0);
            if (produced < target.Length)
                target.Slice(produced).Clear();
        }
        finally
        {
            Scratch.Return(buffer, pooled);
        }
    }
}
