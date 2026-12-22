using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace TheEngine.ECS;

/// <summary>Text of an unmanaged component, in native memory of a <see cref="Utf8StringArena"/>. The component is its only
/// owner and frees it in its OnRemoved. Don't keep a copy anywhere else: it dangles once the entity is destroyed.</summary>
public unsafe struct Utf8String
{
    internal byte* Data;
    public int Length { get; internal set; }

    /// <summary>valid as long as the component which has the text</summary>
    public readonly ReadOnlySpan<byte> AsSpan() => new(Data, Length);

    public override readonly string ToString() => Encoding.UTF8.GetString(AsSpan());
}

/// <summary>Native memory for texts of components. Freed texts are reused by next ones of a similar length.
/// Like entities, only for the thread of the game loop.</summary>
public sealed unsafe class Utf8StringArena : IDisposable
{
    private const int BlockSize = 64 * 1024;
    private const int MinSizeLog2 = 4; // a free slot has to fit a pointer
    private const int MaxSizeLog2 = 12; // longer texts get their own allocation

    private readonly List<IntPtr> blocks = new();
    // linked lists: a free slot begins with the address of the next one
    private readonly byte*[] freeSlots = new byte*[MaxSizeLog2 + 1];
    private byte* blockPosition;
    private byte* blockEnd;

    /// <summary>Texts which are not freed yet</summary>
    public int Count { get; private set; }

    internal int BlockCount => blocks.Count;

    public Utf8String Allocate(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
            return default;
        var length = Encoding.UTF8.GetByteCount(text);
        var data = AllocateSlot(length);
        Encoding.UTF8.GetBytes(text, new Span<byte>(data, length));
        data[length] = 0; // for native code
        Count++;
        return new Utf8String { Data = data, Length = length };
    }

    public void Free(ref Utf8String text)
    {
        if (text.Data == null)
            return;
        var sizeLog2 = GetSizeLog2(text.Length);
        if (sizeLog2 > MaxSizeLog2)
            NativeMemory.Free(text.Data);
        else
        {
            *(byte**)text.Data = freeSlots[sizeLog2];
            freeSlots[sizeLog2] = text.Data;
        }
        text = default;
        Count--;
    }

    /// <summary>Replaces the text of a component</summary>
    public void Set(ref Utf8String text, ReadOnlySpan<char> value)
    {
        Free(ref text);
        text = Allocate(value);
    }

    private static int GetSizeLog2(int length) => Math.Max(MinSizeLog2, BitOperations.Log2((uint)length) + 1); // with the ending zero

    private byte* AllocateSlot(int length)
    {
        var sizeLog2 = GetSizeLog2(length);
        if (sizeLog2 > MaxSizeLog2)
            return (byte*)NativeMemory.Alloc((nuint)length + 1);

        var slot = freeSlots[sizeLog2];
        if (slot != null)
        {
            freeSlots[sizeLog2] = *(byte**)slot;
            return slot;
        }

        var size = 1 << sizeLog2;
        if (blockEnd - blockPosition < size)
        {
            blockPosition = (byte*)NativeMemory.Alloc(BlockSize);
            blockEnd = blockPosition + BlockSize;
            blocks.Add((IntPtr)blockPosition);
        }
        slot = blockPosition;
        blockPosition += size;
        return slot;
    }

    public void Dispose()
    {
        foreach (var block in blocks)
            NativeMemory.Free((void*)block);
        blocks.Clear();
        Array.Clear(freeSlots);
        blockPosition = blockEnd = null;
    }
}
