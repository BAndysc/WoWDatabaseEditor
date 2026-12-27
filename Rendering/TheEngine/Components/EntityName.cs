using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Unicode;
using TheEngine.ECS;

namespace TheEngine.Components;

public struct EntityName : IComponentData
{
    public const int MaxLength = 30;
    private FixedString31 bytes;
    private byte actualLength; // without null terminator

    public static implicit operator EntityName(ReadOnlySpan<byte> array) => FromSpan(array);

    public static implicit operator EntityName(string str) => FromString(str);

    public unsafe ReadOnlySpan<byte> AsSpan()
    {
        fixed (FixedString31* ptr = &bytes)
        {
            // clamp defensively so a stale/corrupted length can't produce an unterminated span
            var len = (int)Math.Min(actualLength, (byte)MaxLength);
            var bytePtr = (byte*)ptr;
            bytePtr[len] = 0;
            return new Span<byte>(bytePtr, len + 1);
        }
    }

    public static unsafe EntityName FromSpan(ReadOnlySpan<byte> str)
    {
        EntityName fixedString = default;
        var ptr = &fixedString.bytes;
        Span<byte> span = new Span<byte>(ptr, 31);
        fixedString.actualLength = (byte)Math.Min(str.Length, 30);
        str.Slice(0, fixedString.actualLength).CopyTo(span);
        fixedString.bytes[fixedString.actualLength] = 0;
        return fixedString;
    }

    public static unsafe EntityName FromString(string str)
    {
        EntityName fixedString = default;
        var ptr = &fixedString.bytes;
        Span<byte> span = new Span<byte>(ptr, 31);
        // a letter can take up to 4 bytes: what doesn't fit is cut between two letters
        Utf8.FromUtf16(str, span.Slice(0, MaxLength), out _, out var written);
        fixedString.actualLength = (byte)written;
        fixedString.bytes[fixedString.actualLength] = 0;
        return fixedString;
    }

    public string DebugToString()
    {
        return Encoding.UTF8.GetString(AsSpan().Slice(0, actualLength));
    }

    [InlineArray(31)]
    private struct FixedString31
    {
        private byte first;
    }
}