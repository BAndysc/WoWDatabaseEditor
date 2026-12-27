using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace WDE.Casc.Internal;

/// <summary>
/// Unpacks DEFLATE data (and its zlib wrapping) from one span to another, with no allocation for a call.
/// Each thread has its own instance (it holds the decoding tables), see <see cref="ForThread"/>.
/// </summary>
internal sealed unsafe class Inflater
{
    private const int LitLenTableBits = 11;
    private const int DistTableBits = 8;

    // The longest code has 15 bits, so one code of a subtable fills at most 2^(15 - tableBits - 1) of its entries.
    private const int LitLenTableSize = (1 << LitLenTableBits) + 288 * 8;
    private const int DistTableSize = (1 << DistTableBits) + 32 * 64;

    // An entry of the table of literals and lengths:
    //   a literal: LitFlag | value << 16 | bits of the code
    //   a length:  base << 16 | extra bits << 8 | bits of the code
    //   the rest has ExceptionFlag and one of: end of block, a link to a subtable (start << 8 | bits of the subtable), not a code
    private const uint LitFlag = 1u << 31;
    private const uint ExceptionFlag = 1u << 30;
    private const uint EndOfBlockFlag = 1u << 29;
    private const uint SubtableFlag = 1u << 28;
    private const uint InvalidFlag = 1u << 27;

    // An entry of the table of distances: base << 15 | extra bits << 8 | bits of the code,
    // or DistExceptionFlag with a link to a subtable (start << 8 | bits of the subtable) or with DistInvalidFlag
    private const uint DistExceptionFlag = 1u << 31;
    private const uint DistInvalidFlag = 1u << 30;

    private static ReadOnlySpan<ushort> LengthBase =>
        [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];

    private static ReadOnlySpan<byte> LengthExtra =>
        [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];

    private static ReadOnlySpan<ushort> DistBase =>
        [1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577];

    private static ReadOnlySpan<byte> DistExtra =>
        [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13];

    private static ReadOnlySpan<byte> CodeLengthOrder => [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    [ThreadStatic] private static Inflater? threadInstance;

    /// <summary>The instance of the calling thread.</summary>
    public static Inflater ForThread => threadInstance ??= new Inflater();

    // The tables are pinned for the whole life of the instance, so the decoding loop needs no "fixed" and no bounds checks.
    private readonly uint[] dynamicLitLen = GC.AllocateUninitializedArray<uint>(LitLenTableSize, pinned: true);
    private readonly uint[] dynamicDist = GC.AllocateUninitializedArray<uint>(DistTableSize, pinned: true);
    private uint[]? fixedLitLen;
    private uint[]? fixedDist;
    private readonly byte[] lengths = new byte[288 + 32 + 138];
    private readonly ushort[] sorted = new ushort[288];
    private readonly byte[] prefixMax = new byte[1 << LitLenTableBits];
    private readonly ushort[] precode = new ushort[128];

    /// <summary>Unpacks data with the zlib header. Returns how many bytes were written.
    /// When the destination gets full the rest of the data is not read: it is not an error.</summary>
    public int InflateZlib(ReadOnlySpan<byte> input, Span<byte> output)
    {
        if (output.Length == 0)
            return 0;
        if (input.Length < 2)
            throw new CascException("The compressed data is cut");
        int cmf = input[0], flags = input[1];
        if ((cmf & 0x0F) != 8 || ((cmf << 8) | flags) % 31 != 0)
            throw new CascException("The compressed data has a wrong header");
        if ((flags & 0x20) != 0)
            throw new CascException("Compressed data with a preset dictionary is not supported");
        return Inflate(input.Slice(2), output);
    }

    /// <summary>Unpacks raw DEFLATE data. Returns how many bytes were written.
    /// When the destination gets full the rest of the data is not read: it is not an error.</summary>
    public int Inflate(ReadOnlySpan<byte> input, Span<byte> output)
    {
        fixed (byte* inStart = input)
        fixed (byte* outStart = output)
        {
            // an empty span gives a null pointer: the loops below only compare pointers, they don't read through it
            return InflateCore(inStart, inStart + input.Length, outStart, outStart + output.Length);
        }
    }

    private static void Fail(string what) => throw new CascException("The compressed data is damaged: " + what);

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private int InflateCore(byte* ip, byte* ipEnd, byte* outStart, byte* opEnd)
    {
        byte* op = outStart;
        ulong bitbuf = 0;
        int bitcnt = 0;
        bool lastBlock;
        if (outStart == opEnd)
            return 0;

        do
        {
            // -- the header of the block
            while (bitcnt < 3 && ip < ipEnd)
            {
                bitbuf |= (ulong)*ip++ << bitcnt;
                bitcnt += 8;
            }
            if (bitcnt < 3)
                Fail("no block header");
            lastBlock = (bitbuf & 1) != 0;
            int type = (int)(bitbuf >> 1) & 3;
            bitbuf >>= 3;
            bitcnt -= 3;

            uint* litLen;
            uint* dist;
            if (type == 0)
            {
                // Stored bytes start at a whole byte. The bits read ahead are given back first.
                ip -= bitcnt >> 3;
                bitbuf = 0;
                bitcnt = 0;
                if (ipEnd - ip < 4)
                    Fail("a stored block is cut");
                int length = ip[0] | (ip[1] << 8);
                int inverse = ip[2] | (ip[3] << 8);
                if ((length ^ inverse) != 0xFFFF)
                    Fail("a stored block has a wrong length");
                ip += 4;
                if (ipEnd - ip < length)
                    Fail("a stored block is cut");
                long room = opEnd - op;
                if (length >= room)
                {
                    Unsafe.CopyBlockUnaligned(op, ip, (uint)room);
                    return (int)(opEnd - outStart);
                }
                Unsafe.CopyBlockUnaligned(op, ip, (uint)length);
                op += length;
                ip += length;
                continue;
            }

            if (type == 1)
            {
                if (fixedLitLen == null)
                    BuildFixedTables();
                litLen = (uint*)Unsafe.AsPointer(ref fixedLitLen![0]);
                dist = (uint*)Unsafe.AsPointer(ref fixedDist![0]);
            }
            else if (type == 2)
            {
                // Copies are given: a local whose address is taken cannot live in a register, and these three
                // are what the decoding loop works on.
                byte* headerIp = ip;
                ulong headerBits = bitbuf;
                int headerCount = bitcnt;
                ReadDynamicTables(ref headerIp, ipEnd, ref headerBits, ref headerCount);
                ip = headerIp;
                bitbuf = headerBits;
                bitcnt = headerCount;
                litLen = (uint*)Unsafe.AsPointer(ref dynamicLitLen[0]);
                dist = (uint*)Unsafe.AsPointer(ref dynamicDist[0]);
            }
            else
            {
                Fail("a block of an unknown type");
                return 0;
            }

            // -- the codes of the block
            while (true)
            {
                uint entry;

                // The fast loop: enough input for two refills of 8 bytes, and enough room for a run of literals
                // and the longest match copied by whole words, so nothing in it has to check the ends.
                // In this loop a shift by the bits of a code is written as a shift by the whole entry: a shift
                // takes only the low six bits of its count, which are the bits of the code (never more than 15),
                // and the step from one code to the next is one operation shorter.
                while (ipEnd - ip >= 32 && opEnd - op >= 320)
                {
                    bitbuf |= Unsafe.ReadUnaligned<ulong>(ip) << bitcnt;
                    ip += (63 - bitcnt) >> 3;
                    bitcnt |= 56;

                    entry = litLen[bitbuf & ((1 << LitLenTableBits) - 1)];
                    if ((entry & LitFlag) != 0)
                    {
                        // literals often come in runs: they are taken as long as the bits read are enough
                        // to look the next code up
                        do
                        {
                            bitbuf >>= (int)entry;
                            bitcnt -= (int)(entry & 0xFF);
                            *op++ = (byte)(entry >> 16);
                            if (bitcnt < LitLenTableBits)
                                goto NextCode;
                            entry = litLen[bitbuf & ((1 << LitLenTableBits) - 1)];
                        } while ((entry & LitFlag) != 0);

                        bitbuf |= Unsafe.ReadUnaligned<ulong>(ip) << bitcnt;
                        ip += (63 - bitcnt) >> 3;
                        bitcnt |= 56;
                    }

                    if ((entry & ExceptionFlag) != 0)
                    {
                        if ((entry & SubtableFlag) != 0)
                        {
                            bitbuf >>= LitLenTableBits;
                            bitcnt -= LitLenTableBits;
                            entry = litLen[((entry >> 8) & 0xFFFF) + (bitbuf & ((1u << (int)(entry & 0xF)) - 1))];
                            if ((entry & LitFlag) != 0)
                            {
                                bitbuf >>= (int)entry;
                                bitcnt -= (int)(entry & 0xFF);
                                *op++ = (byte)(entry >> 16);
                                continue;
                            }
                        }

                        if ((entry & ExceptionFlag) != 0)
                        {
                            if ((entry & EndOfBlockFlag) == 0)
                                Fail("not a code");
                            bitbuf >>= (int)entry;
                            bitcnt -= (int)(entry & 0xFF);
                            goto BlockDone;
                        }
                    }

                    // a length, then a distance
                    bitbuf >>= (int)entry;
                    bitcnt -= (int)(entry & 0xFF);
                    int extra = (int)(entry >> 8) & 0xFF;
                    int length = (int)((entry >> 16) & 0x1FF) + (int)(bitbuf & ((1u << extra) - 1));
                    bitbuf >>= extra;
                    bitcnt -= extra;

                    uint distEntry = dist[bitbuf & ((1 << DistTableBits) - 1)];
                    if ((distEntry & DistExceptionFlag) != 0)
                    {
                        if ((distEntry & DistInvalidFlag) != 0)
                            Fail("not a distance code");
                        bitbuf >>= DistTableBits;
                        bitcnt -= DistTableBits;
                        distEntry = dist[((distEntry >> 8) & 0xFFFF) + (bitbuf & ((1u << (int)(distEntry & 0xF)) - 1))];
                        if ((distEntry & DistExceptionFlag) != 0)
                            Fail("not a distance code");
                    }
                    bitbuf >>= (int)distEntry;
                    bitcnt -= (int)(distEntry & 0xFF);
                    extra = (int)(distEntry >> 8) & 0x7F;
                    long offset = (distEntry >> 15) + (long)(bitbuf & ((1u << extra) - 1));
                    bitbuf >>= extra;
                    bitcnt -= extra;

                    if (offset > op - outStart)
                        Fail("a distance before the start of the data");

                    byte* source = op - offset;
                    byte* matchEnd = op + length;
                    if (offset >= 16)
                    {
                        // most matches are short: two copies of 16 bytes with no test, then the rest
                        Unsafe.WriteUnaligned(op, Unsafe.ReadUnaligned<Vector128<byte>>(source));
                        Unsafe.WriteUnaligned(op + 16, Unsafe.ReadUnaligned<Vector128<byte>>(source + 16));
                        if (length > 32)
                        {
                            op += 32;
                            source += 32;
                            do
                            {
                                Unsafe.WriteUnaligned(op, Unsafe.ReadUnaligned<Vector128<byte>>(source));
                                op += 16;
                                source += 16;
                            } while (op < matchEnd);
                        }
                    }
                    else
                    {
                        // The match reads what it writes: a pattern of "offset" bytes which repeats. Each copy
                        // of 16 bytes gives one more good run of the pattern and doubles how far back it can
                        // be read from; from 16 bytes back on, whole copies are right.
                        long distance = offset;
                        do
                        {
                            Unsafe.WriteUnaligned(op, Unsafe.ReadUnaligned<Vector128<byte>>(source));
                            op += distance;
                            distance *= 2;
                        } while (distance < 16);

                        while (op < matchEnd)
                        {
                            Unsafe.WriteUnaligned(op, Unsafe.ReadUnaligned<Vector128<byte>>(source));
                            op += 16;
                            source += 16;
                        }
                    }
                    op = matchEnd;
                    NextCode: ;
                }

                // The careful path, one code at a time: near the end of the input or of the output.
                // A full destination ends the work, whatever is left in the data.
                if (op == opEnd)
                    return (int)(op - outStart);
                while (bitcnt <= 56 && ip < ipEnd)
                {
                    bitbuf |= (ulong)*ip++ << bitcnt;
                    bitcnt += 8;
                }

                entry = litLen[bitbuf & ((1 << LitLenTableBits) - 1)];
                int used = 0;
                if ((entry & (ExceptionFlag | SubtableFlag)) == (ExceptionFlag | SubtableFlag))
                {
                    used = LitLenTableBits;
                    entry = litLen[((entry >> 8) & 0xFFFF) + ((bitbuf >> LitLenTableBits) & ((1u << (int)(entry & 0xF)) - 1))];
                }

                if ((entry & LitFlag) != 0)
                {
                    used += (int)(entry & 0xFF);
                    if (used > bitcnt)
                        Fail("the data is cut");
                    bitbuf >>= used;
                    bitcnt -= used;
                    *op++ = (byte)(entry >> 16);
                    continue;
                }

                if ((entry & ExceptionFlag) != 0)
                {
                    if ((entry & EndOfBlockFlag) == 0)
                        Fail("not a code");
                    used += (int)(entry & 0xFF);
                    if (used > bitcnt)
                        Fail("the data is cut");
                    bitbuf >>= used;
                    bitcnt -= used;
                    goto BlockDone;
                }

                {
                    used += (int)(entry & 0xFF);
                    int extra = (int)(entry >> 8) & 0xFF;
                    if (used + extra > bitcnt)
                        Fail("the data is cut");
                    bitbuf >>= used;
                    int length = (int)((entry >> 16) & 0x1FF) + (int)(bitbuf & ((1u << extra) - 1));
                    bitbuf >>= extra;
                    bitcnt -= used + extra;

                    // a length took 20 bits at most, a distance takes up to 28: read more
                    while (bitcnt <= 56 && ip < ipEnd)
                    {
                        bitbuf |= (ulong)*ip++ << bitcnt;
                        bitcnt += 8;
                    }

                    used = 0;
                    uint distEntry = dist[bitbuf & ((1 << DistTableBits) - 1)];
                    if ((distEntry & DistExceptionFlag) != 0)
                    {
                        if ((distEntry & DistInvalidFlag) != 0)
                            Fail("not a distance code");
                        used = DistTableBits;
                        distEntry = dist[((distEntry >> 8) & 0xFFFF) + ((bitbuf >> DistTableBits) & ((1u << (int)(distEntry & 0xF)) - 1))];
                        if ((distEntry & DistExceptionFlag) != 0)
                            Fail("not a distance code");
                    }
                    used += (int)(distEntry & 0xFF);
                    extra = (int)(distEntry >> 8) & 0x7F;
                    if (used + extra > bitcnt)
                        Fail("the data is cut");
                    bitbuf >>= used;
                    long offset = (distEntry >> 15) + (long)(bitbuf & ((1u << extra) - 1));
                    bitbuf >>= extra;
                    bitcnt -= used + extra;

                    if (offset > op - outStart)
                        Fail("a distance before the start of the data");

                    long room = opEnd - op;
                    bool full = length >= room;
                    if (full)
                        length = (int)room;
                    byte* source = op - offset;
                    for (int i = 0; i < length; i++)
                        op[i] = source[i];
                    op += length;
                    if (full)
                        return (int)(op - outStart);
                }
            }

            BlockDone: ;
        } while (!lastBlock && op != opEnd);

        return (int)(op - outStart);
    }

    private void ReadDynamicTables(ref byte* ipRef, byte* ipEnd, ref ulong bitbufRef, ref int bitcntRef)
    {
        byte* ip = ipRef;
        ulong bitbuf = bitbufRef;
        int bitcnt = bitcntRef;

        while (bitcnt <= 56 && ip < ipEnd)
        {
            bitbuf |= (ulong)*ip++ << bitcnt;
            bitcnt += 8;
        }
        if (bitcnt < 14)
            Fail("the header of a block is cut");
        int litLenCount = (int)(bitbuf & 31) + 257;
        int distCount = (int)((bitbuf >> 5) & 31) + 1;
        int codeLengthCount = (int)((bitbuf >> 10) & 15) + 4;
        bitbuf >>= 14;
        bitcnt -= 14;
        if (litLenCount > 286 || distCount > 30)
            Fail("too many codes");

        Span<byte> codeLengths = stackalloc byte[19];
        codeLengths.Clear();
        for (int i = 0; i < codeLengthCount; i++)
        {
            if (bitcnt < 3)
            {
                while (bitcnt <= 56 && ip < ipEnd)
                {
                    bitbuf |= (ulong)*ip++ << bitcnt;
                    bitcnt += 8;
                }
                if (bitcnt < 3)
                    Fail("the header of a block is cut");
            }
            codeLengths[CodeLengthOrder[i]] = (byte)(bitbuf & 7);
            bitbuf >>= 3;
            bitcnt -= 3;
        }

        BuildPrecode(codeLengths);

        int total = litLenCount + distCount;
        int index = 0;
        var allLengths = lengths;
        while (index < total)
        {
            if (bitcnt < 14)
            {
                while (bitcnt <= 56 && ip < ipEnd)
                {
                    bitbuf |= (ulong)*ip++ << bitcnt;
                    bitcnt += 8;
                }
            }

            int code = precode[bitbuf & 127];
            int codeBits = code & 0xFF;
            int symbol = code >> 8;
            if (codeBits == 0)
                Fail("not a code in the header of a block");
            int repeatBits = symbol switch { 16 => 2, 17 => 3, 18 => 7, _ => 0 };
            if (codeBits + repeatBits > bitcnt)
                Fail("the header of a block is cut");
            bitbuf >>= codeBits;
            bitcnt -= codeBits;

            if (symbol < 16)
            {
                allLengths[index++] = (byte)symbol;
                continue;
            }

            int repeat = (int)(bitbuf & ((1u << repeatBits) - 1));
            bitbuf >>= repeatBits;
            bitcnt -= repeatBits;
            byte value = 0;
            if (symbol == 16)
            {
                if (index == 0)
                    Fail("a repeat with nothing before it");
                value = allLengths[index - 1];
                repeat += 3;
            }
            else if (symbol == 17)
                repeat += 3;
            else
                repeat += 11;

            if (index + repeat > total)
                Fail("too many code lengths");
            allLengths.AsSpan(index, repeat).Fill(value);
            index += repeat;
        }

        if (allLengths[256] == 0)
            Fail("no end of block code");

        BuildTable(allLengths.AsSpan(0, litLenCount), dynamicLitLen, LitLenTableBits, true);
        BuildTable(allLengths.AsSpan(litLenCount, distCount), dynamicDist, DistTableBits, false);

        ipRef = ip;
        bitbufRef = bitbuf;
        bitcntRef = bitcnt;
    }

    private void BuildFixedTables()
    {
        var litLen = GC.AllocateUninitializedArray<uint>(LitLenTableSize, pinned: true);
        var dist = GC.AllocateUninitializedArray<uint>(DistTableSize, pinned: true);
        Span<byte> codeLengths = stackalloc byte[288];
        codeLengths.Slice(0, 144).Fill(8);
        codeLengths.Slice(144, 112).Fill(9);
        codeLengths.Slice(256, 24).Fill(7);
        codeLengths.Slice(280, 8).Fill(8);
        BuildTable(codeLengths, litLen, LitLenTableBits, true);
        codeLengths.Slice(0, 32).Fill(5);
        BuildTable(codeLengths.Slice(0, 32), dist, DistTableBits, false);
        fixedDist = dist;
        fixedLitLen = litLen;
    }

    private void BuildPrecode(ReadOnlySpan<byte> codeLengths)
    {
        Span<int> counts = stackalloc int[8];
        counts.Clear();
        foreach (var length in codeLengths)
            counts[length]++;
        counts[0] = 0;

        int left = 1;
        int used = 0;
        Span<int> nextCode = stackalloc int[8];
        int code = 0;
        for (int bits = 1; bits <= 7; bits++)
        {
            code = (code + counts[bits - 1]) << 1;
            nextCode[bits] = code;
            left = (left << 1) - counts[bits];
            used += counts[bits];
            if (left < 0)
                Fail("too many codes of one length");
        }
        // a set of codes with holes is only let through when it is a single code of one bit
        if (left > 0 && !(used == 1 && counts[1] == 1))
            Fail("an incomplete set of codes");

        Array.Clear(precode);
        for (int symbol = 0; symbol < 19; symbol++)
        {
            int length = codeLengths[symbol];
            if (length == 0)
                continue;
            int reversed = ReverseBits(nextCode[length]++, length);
            for (int i = reversed; i < 128; i += 1 << length)
                precode[i] = (ushort)((symbol << 8) | length);
        }
    }

    private static uint MakeLitLenEntry(int symbol, int bits)
    {
        if (symbol < 256)
            return LitFlag | ((uint)symbol << 16) | (uint)bits;
        if (symbol == 256)
            return ExceptionFlag | EndOfBlockFlag | (uint)bits;
        if (symbol > 285)
            return ExceptionFlag | InvalidFlag;
        return ((uint)LengthBase[symbol - 257] << 16) | ((uint)LengthExtra[symbol - 257] << 8) | (uint)bits;
    }

    private static uint MakeDistEntry(int symbol, int bits)
    {
        if (symbol > 29)
            return DistExceptionFlag | DistInvalidFlag;
        return ((uint)DistBase[symbol] << 15) | ((uint)DistExtra[symbol] << 8) | (uint)bits;
    }

    private static int ReverseBits(int code, int length)
    {
        // all 16 bits are turned around by swapping halves, then the code is moved back down
        uint v = (uint)code;
        v = ((v >> 1) & 0x5555) | ((v & 0x5555) << 1);
        v = ((v >> 2) & 0x3333) | ((v & 0x3333) << 2);
        v = ((v >> 4) & 0x0F0F) | ((v & 0x0F0F) << 4);
        v = ((v >> 8) & 0x00FF) | ((v & 0x00FF) << 8);
        return (int)(v >> (16 - length));
    }

    /// <summary>Builds a decoding table from the length of the code of each symbol: the first level is indexed by
    /// the next "tableBits" bits of the data, longer codes go through a subtable.</summary>
    private void BuildTable(ReadOnlySpan<byte> codeLengths, uint[] table, int tableBits, bool litLen)
    {
        Span<int> counts = stackalloc int[16];
        counts.Clear();
        foreach (var length in codeLengths)
            counts[length]++;
        counts[0] = 0;

        Span<int> offsets = stackalloc int[16];
        Span<int> nextCode = stackalloc int[16];
        int left = 1, used = 0, code = 0;
        for (int bits = 1; bits <= 15; bits++)
        {
            code = (code + counts[bits - 1]) << 1;
            nextCode[bits] = code;
            offsets[bits] = used;
            left = (left << 1) - counts[bits];
            used += counts[bits];
            if (left < 0)
                Fail("too many codes of one length");
        }

        uint invalid = litLen ? ExceptionFlag | InvalidFlag : DistExceptionFlag | DistInvalidFlag;
        int mainSize = 1 << tableBits;
        bool incomplete = left > 0;
        if (incomplete)
        {
            // A set of codes with holes is let through only when it has one code of one bit, or (for distances)
            // no code at all: a block of literals only. The holes are marked, so reading one is an error.
            if (!(used == 0 && !litLen) && !(used == 1 && counts[1] == 1))
                Fail("an incomplete set of codes");
            table.AsSpan(0, mainSize).Fill(invalid);
        }

        var order = sorted;
        for (int symbol = 0; symbol < codeLengths.Length; symbol++)
        {
            int length = codeLengths[symbol];
            if (length != 0)
                order[offsets[length]++] = (ushort)symbol;
        }

        // the codes which fit in the first level
        int position = 0;
        for (; position < used; position++)
        {
            int symbol = order[position];
            int length = codeLengths[symbol];
            if (length > tableBits)
                break;
            uint entry = litLen ? MakeLitLenEntry(symbol, length) : MakeDistEntry(symbol, length);
            int reversed = ReverseBits(nextCode[length]++, length);
            for (int i = reversed; i < mainSize; i += 1 << length)
                table[i] = entry;
        }

        if (position == used)
            return;

        // The longer codes: a subtable for each start of "tableBits" bits, as big as its longest code needs.
        var longest = prefixMax.AsSpan(0, mainSize);
        longest.Clear();
        Span<int> savedCode = stackalloc int[16];
        nextCode.CopyTo(savedCode);
        for (int i = position; i < used; i++)
        {
            int length = codeLengths[order[i]];
            int prefix = ReverseBits(nextCode[length]++, length) & (mainSize - 1);
            if (length > longest[prefix])
                longest[prefix] = (byte)length;
        }

        int next = mainSize;
        savedCode.CopyTo(nextCode);
        for (int i = position; i < used; i++)
        {
            int symbol = order[i];
            int length = codeLengths[symbol];
            int reversed = ReverseBits(nextCode[length]++, length);
            int prefix = reversed & (mainSize - 1);
            int subBits = (longest[prefix] & 0x7F) - tableBits;
            uint link = table[prefix];
            // the link of this start is made when its first code comes
            if ((longest[prefix] & 0x80) == 0)
            {
                link = (litLen ? ExceptionFlag | SubtableFlag : DistExceptionFlag) | ((uint)next << 8) | (uint)subBits;
                table[prefix] = link;
                longest[prefix] |= 0x80;
                if (incomplete)
                    table.AsSpan(next, 1 << subBits).Fill(invalid);
                next += 1 << subBits;
            }

            int start = (int)((link >> 8) & 0xFFFF);
            uint entry = litLen ? MakeLitLenEntry(symbol, length - tableBits) : MakeDistEntry(symbol, length - tableBits);
            for (int j = reversed >> tableBits; j < 1 << subBits; j += 1 << (length - tableBits))
                table[start + j] = entry;
        }
    }
}
