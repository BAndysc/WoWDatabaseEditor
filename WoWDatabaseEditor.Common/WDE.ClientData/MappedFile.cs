using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;

namespace WDE.ClientData;

/// <summary>
/// A read-only memory mapping of a client data file. The bytes live in the OS page cache, not on the GC heap: a
/// 30 MB SpellEffect.db2 costs no managed memory, and only the pages actually read are touched.
/// </summary>
internal sealed unsafe class MappedFile : IDisposable
{
    private readonly MemoryMappedFile? file;
    private readonly MemoryMappedViewAccessor? view;
    private byte* pointer;

    public readonly long Length;
    public byte* Data => pointer;

    private System.Runtime.InteropServices.GCHandle bytes;

    /// <summary>The same view of a file which is already in memory (read from an archive): the bytes are held in place
    /// for as long as this lives.</summary>
    public MappedFile(byte[] content)
    {
        Length = content.Length;
        if (Length == 0)
            return;
        bytes = System.Runtime.InteropServices.GCHandle.Alloc(content, System.Runtime.InteropServices.GCHandleType.Pinned);
        pointer = (byte*)bytes.AddrOfPinnedObject();
    }

    public MappedFile(string path)
    {
        Length = new FileInfo(path).Length;
        if (Length == 0)
            return;
        file = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        view = file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
        pointer += view.PointerOffset;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint U32(long offset) => Unsafe.ReadUnaligned<uint>(pointer + offset);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int I32(long offset) => Unsafe.ReadUnaligned<int>(pointer + offset);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ushort U16(long offset) => Unsafe.ReadUnaligned<ushort>(pointer + offset);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ulong U64(long offset) => Unsafe.ReadUnaligned<ulong>(pointer + offset);

    /// <summary>Reads <paramref name="bits"/> (1..64) bits starting at the absolute bit position, little endian.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ulong Bits(long bitPosition, int bits)
    {
        long byteOffset = bitPosition >> 3;
        int shift = (int)(bitPosition & 7);
        ulong value;
        if (byteOffset + 8 <= Length)
            value = Unsafe.ReadUnaligned<ulong>(pointer + byteOffset) >> shift;
        else
            value = SlowRead(byteOffset) >> shift;
        if (shift + bits > 64)
            value |= (ulong)(byteOffset + 8 < Length ? pointer[byteOffset + 8] : (byte)0) << (64 - shift);
        return bits >= 64 ? value : value & ((1UL << bits) - 1);
    }

    private ulong SlowRead(long byteOffset)
    {
        ulong value = 0;
        for (int i = 0; i < 8 && byteOffset + i < Length; ++i)
            value |= (ulong)pointer[byteOffset + i] << (8 * i);
        return value;
    }

    /// <summary>A null terminated UTF-8 string starting at the offset (null when the offset is outside the file).</summary>
    public string? CString(long offset)
    {
        if (offset < 0 || offset >= Length)
            return null;
        var start = pointer + offset;
        var span = new ReadOnlySpan<byte>(start, (int)Math.Min(int.MaxValue, Length - offset));
        var end = span.IndexOf((byte)0);
        if (end < 0)
            end = span.Length;
        return end == 0 ? "" : System.Text.Encoding.UTF8.GetString(start, end);
    }

    /// <summary>The UTF-8 bytes of the null terminated string at the offset (empty outside the file) - no allocation.</summary>
    public ReadOnlySpan<byte> CStringSpan(long offset)
    {
        if (offset < 0 || offset >= Length)
            return ReadOnlySpan<byte>.Empty;
        var span = new ReadOnlySpan<byte>(pointer + offset, (int)Math.Min(int.MaxValue, Length - offset));
        var end = span.IndexOf((byte)0);
        return end < 0 ? span : span.Slice(0, end);
    }

    /// <summary>Length of the null terminated string at the offset, without the terminator.</summary>
    public int CStringLength(long offset)
    {
        var span = new ReadOnlySpan<byte>(pointer + offset, (int)Math.Min(int.MaxValue, Length - offset));
        var end = span.IndexOf((byte)0);
        return end < 0 ? span.Length : end;
    }

    public void Dispose()
    {
        if (bytes.IsAllocated)
        {
            bytes.Free();
            pointer = null;
        }
        if (view != null && pointer != null)
        {
            view.SafeMemoryMappedViewHandle.ReleasePointer();
            pointer = null;
        }
        view?.Dispose();
        file?.Dispose();
    }
}
