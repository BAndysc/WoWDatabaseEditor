using System.Buffers.Binary;
using System.Numerics;

namespace WDE.Casc.Internal;

/// <summary>The Salsa20 stream cipher with a key of 16 bytes, as the encrypted frames of a file use it.</summary>
internal static class Salsa20
{
    // "expand 16-byte k"
    private const uint Sigma0 = 0x61707865, Sigma1 = 0x3120646e, Sigma2 = 0x79622d36, Sigma3 = 0x6b206574;

    /// <summary>Decrypts (or encrypts: it is the same) the data in place.</summary>
    public static void Transform(Span<byte> data, ulong keyLow, ulong keyHigh, ulong iv)
    {
        Span<uint> state = stackalloc uint[16];
        Span<uint> block = stackalloc uint[16];
        uint k0 = (uint)keyLow, k1 = (uint)(keyLow >> 32), k2 = (uint)keyHigh, k3 = (uint)(keyHigh >> 32);
        state[0] = Sigma0;
        state[1] = k0; state[2] = k1; state[3] = k2; state[4] = k3;
        state[5] = Sigma1;
        state[6] = (uint)iv; state[7] = (uint)(iv >> 32);
        state[8] = 0; state[9] = 0;
        state[10] = Sigma2;
        // a key of 16 bytes is used twice
        state[11] = k0; state[12] = k1; state[13] = k2; state[14] = k3;
        state[15] = Sigma3;

        while (data.Length > 0)
        {
            MakeBlock(state, block);
            int count = Math.Min(64, data.Length);
            if (count == 64 && BitConverter.IsLittleEndian)
            {
                var words = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ulong>(data.Slice(0, 64));
                var keyWords = System.Runtime.InteropServices.MemoryMarshal.Cast<uint, ulong>(block);
                for (int i = 0; i < 8; i++)
                    words[i] ^= keyWords[i];
            }
            else
            {
                for (int i = 0; i < count; i++)
                    data[i] ^= (byte)(block[i >> 2] >> ((i & 3) * 8));
            }

            if (++state[8] == 0)
                state[9]++;
            data = data.Slice(count);
        }
    }

    private static void MakeBlock(ReadOnlySpan<uint> s, Span<uint> output)
    {
        uint x0 = s[0], x1 = s[1], x2 = s[2], x3 = s[3], x4 = s[4], x5 = s[5], x6 = s[6], x7 = s[7];
        uint x8 = s[8], x9 = s[9], x10 = s[10], x11 = s[11], x12 = s[12], x13 = s[13], x14 = s[14], x15 = s[15];

        for (int round = 0; round < 10; round++)
        {
            x4 ^= BitOperations.RotateLeft(x0 + x12, 7);
            x8 ^= BitOperations.RotateLeft(x4 + x0, 9);
            x12 ^= BitOperations.RotateLeft(x8 + x4, 13);
            x0 ^= BitOperations.RotateLeft(x12 + x8, 18);

            x9 ^= BitOperations.RotateLeft(x5 + x1, 7);
            x13 ^= BitOperations.RotateLeft(x9 + x5, 9);
            x1 ^= BitOperations.RotateLeft(x13 + x9, 13);
            x5 ^= BitOperations.RotateLeft(x1 + x13, 18);

            x14 ^= BitOperations.RotateLeft(x10 + x6, 7);
            x2 ^= BitOperations.RotateLeft(x14 + x10, 9);
            x6 ^= BitOperations.RotateLeft(x2 + x14, 13);
            x10 ^= BitOperations.RotateLeft(x6 + x2, 18);

            x3 ^= BitOperations.RotateLeft(x15 + x11, 7);
            x7 ^= BitOperations.RotateLeft(x3 + x15, 9);
            x11 ^= BitOperations.RotateLeft(x7 + x3, 13);
            x15 ^= BitOperations.RotateLeft(x11 + x7, 18);

            x1 ^= BitOperations.RotateLeft(x0 + x3, 7);
            x2 ^= BitOperations.RotateLeft(x1 + x0, 9);
            x3 ^= BitOperations.RotateLeft(x2 + x1, 13);
            x0 ^= BitOperations.RotateLeft(x3 + x2, 18);

            x6 ^= BitOperations.RotateLeft(x5 + x4, 7);
            x7 ^= BitOperations.RotateLeft(x6 + x5, 9);
            x4 ^= BitOperations.RotateLeft(x7 + x6, 13);
            x5 ^= BitOperations.RotateLeft(x4 + x7, 18);

            x11 ^= BitOperations.RotateLeft(x10 + x9, 7);
            x8 ^= BitOperations.RotateLeft(x11 + x10, 9);
            x9 ^= BitOperations.RotateLeft(x8 + x11, 13);
            x10 ^= BitOperations.RotateLeft(x9 + x8, 18);

            x12 ^= BitOperations.RotateLeft(x15 + x14, 7);
            x13 ^= BitOperations.RotateLeft(x12 + x15, 9);
            x14 ^= BitOperations.RotateLeft(x13 + x12, 13);
            x15 ^= BitOperations.RotateLeft(x14 + x13, 18);
        }

        output[0] = x0 + s[0]; output[1] = x1 + s[1]; output[2] = x2 + s[2]; output[3] = x3 + s[3];
        output[4] = x4 + s[4]; output[5] = x5 + s[5]; output[6] = x6 + s[6]; output[7] = x7 + s[7];
        output[8] = x8 + s[8]; output[9] = x9 + s[9]; output[10] = x10 + s[10]; output[11] = x11 + s[11];
        output[12] = x12 + s[12]; output[13] = x13 + s[13]; output[14] = x14 + s[14]; output[15] = x15 + s[15];
    }
}

/// <summary>The ARC4 stream cipher.</summary>
internal static class Arc4
{
    /// <summary>Decrypts (or encrypts: it is the same) the data in place with a key of any length.</summary>
    public static void Transform(Span<byte> data, ReadOnlySpan<byte> key)
    {
        Span<byte> s = stackalloc byte[256];
        for (int n = 0; n < 256; n++)
            s[n] = (byte)n;
        int j = 0;
        for (int n = 0; n < 256; n++)
        {
            j = (j + s[n] + key[n % key.Length]) & 0xFF;
            (s[n], s[j]) = (s[j], s[n]);
        }

        int i = 0;
        j = 0;
        for (int n = 0; n < data.Length; n++)
        {
            i = (i + 1) & 0xFF;
            j = (j + s[i]) & 0xFF;
            (s[i], s[j]) = (s[j], s[i]);
            data[n] ^= s[(s[i] + s[j]) & 0xFF];
        }
    }

    /// <summary>Decrypts a frame of a file: the key of the cipher is the key of the storage, then the vector of the
    /// frame, then zeros up to 32 bytes.</summary>
    public static void TransformFrame(Span<byte> data, ulong keyLow, ulong keyHigh, ulong iv)
    {
        Span<byte> key = stackalloc byte[32];
        key.Clear();
        BinaryPrimitives.WriteUInt64LittleEndian(key, keyLow);
        BinaryPrimitives.WriteUInt64LittleEndian(key.Slice(8), keyHigh);
        BinaryPrimitives.WriteUInt64LittleEndian(key.Slice(16), iv);
        Transform(data, key);
    }
}
