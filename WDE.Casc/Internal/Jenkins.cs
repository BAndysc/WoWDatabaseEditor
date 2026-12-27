using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;

namespace WDE.Casc.Internal;

/// <summary>The lookup3 hash of Bob Jenkins ("hashlittle2"), which the storage uses for the names of files.</summary>
internal static class Jenkins
{
    /// <summary>Hashes the bytes. The two numbers are both the seeds and the results, as in the original function.</summary>
    public static void HashLittle2(ReadOnlySpan<byte> data, ref uint pc, ref uint pb)
    {
        uint a, b, c;
        a = b = c = 0xdeadbeef + (uint)data.Length + pc;
        c += pb;

        while (data.Length > 12)
        {
            a += BinaryPrimitives.ReadUInt32LittleEndian(data);
            b += BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4));
            c += BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(8));

            a -= c; a ^= BitOperations.RotateLeft(c, 4); c += b;
            b -= a; b ^= BitOperations.RotateLeft(a, 6); a += c;
            c -= b; c ^= BitOperations.RotateLeft(b, 8); b += a;
            a -= c; a ^= BitOperations.RotateLeft(c, 16); c += b;
            b -= a; b ^= BitOperations.RotateLeft(a, 19); a += c;
            c -= b; c ^= BitOperations.RotateLeft(b, 4); b += a;

            data = data.Slice(12);
        }

        if (data.Length > 0)
        {
            // the bytes which are missing in the last block count as zeros, so the block can be padded
            Span<byte> tail = stackalloc byte[12];
            tail.Clear();
            data.CopyTo(tail);
            a += BinaryPrimitives.ReadUInt32LittleEndian(tail);
            b += BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(4));
            c += BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(8));

            c ^= b; c -= BitOperations.RotateLeft(b, 14);
            a ^= c; a -= BitOperations.RotateLeft(c, 11);
            b ^= a; b -= BitOperations.RotateLeft(a, 25);
            c ^= b; c -= BitOperations.RotateLeft(b, 16);
            a ^= c; a -= BitOperations.RotateLeft(c, 4);
            b ^= a; b -= BitOperations.RotateLeft(a, 14);
            c ^= b; c -= BitOperations.RotateLeft(b, 24);
        }

        pc = c;
        pb = b;
    }

    /// <summary>The hash of the name of a file as the root file has it: of the name in upper case with backslashes.</summary>
    public static ulong HashFileName(ReadOnlySpan<char> name)
    {
        byte[]? rented = null;
        Span<byte> normalized = name.Length <= 512 ? stackalloc byte[512] : (rented = ArrayPool<byte>.Shared.Rent(name.Length));
        for (int i = 0; i < name.Length; i++)
        {
            char ch = name[i];
            if (ch == '/')
                ch = '\\';
            else if (ch is >= 'a' and <= 'z')
                ch = (char)(ch - 0x20);
            normalized[i] = (byte)ch;
        }

        uint pc = 0, pb = 0;
        HashLittle2(normalized.Slice(0, name.Length), ref pc, ref pb);
        if (rented != null)
            ArrayPool<byte>.Shared.Return(rented);
        return ((ulong)pc << 32) | pb;
    }
}
