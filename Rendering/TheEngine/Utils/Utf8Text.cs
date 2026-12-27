using System.Runtime.CompilerServices;

namespace TheEngine;

/// <summary>
/// Text of an interpolated string as UTF-8 in a buffer which is used again and again, so that a text which is made
/// every frame (see <see cref="ImGuiEx.Text"/>) allocates nothing. The text is valid until the next one is made on
/// the same thread; one which doesn't fit is cut.
/// </summary>
[InterpolatedStringHandler]
public ref struct Utf8Text
{
    public const int MaxLength = 4096;
    private const int MaxFormattedValue = 128;

    [ThreadStatic] private static byte[]? shared;

    private readonly byte[] buffer;
    private int length;

    public Utf8Text(int literalLength, int formattedCount)
    {
        // one more byte: the end of the text for those who want it to end with a zero
        buffer = shared ??= new byte[MaxLength + 1];
        length = 0;
    }

    /// <summary>The text, without a zero at the end</summary>
    public readonly ReadOnlySpan<byte> AsSpan() => buffer.AsSpan(0, length);

    /// <summary>The text with a zero after it</summary>
    public readonly ReadOnlySpan<byte> AsNullTerminated()
    {
        buffer[length] = 0;
        return buffer.AsSpan(0, length + 1);
    }

    private readonly Span<byte> Free => buffer.AsSpan(length, MaxLength - length);

    public void AppendLiteral(string value) => AppendFormatted(value.AsSpan());

    public void AppendFormatted(string? value) => AppendFormatted(value.AsSpan());

    public void AppendFormatted(scoped ReadOnlySpan<char> value)
    {
        // what doesn't fit is cut, at a whole character
        System.Text.Unicode.Utf8.FromUtf16(value, Free, out _, out int written);
        length += written;
    }

    public void AppendFormatted(scoped ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > 0 && utf8[^1] == 0)
            utf8 = utf8[..^1];
        if (utf8.Length > Free.Length)
            utf8 = utf8[..Free.Length];
        utf8.CopyTo(Free);
        length += utf8.Length;
    }

    // the types which texts are mostly made of have their own methods: a call of them is never a box, also in a build
    // which is not optimized, where the casts in the method for any type below are
    public void AppendFormatted(int value) => AppendUtf8(value, default);
    public void AppendFormatted(int value, string? format) => AppendUtf8(value, format);
    public void AppendFormatted(uint value) => AppendUtf8(value, default);
    public void AppendFormatted(uint value, string? format) => AppendUtf8(value, format);
    public void AppendFormatted(long value) => AppendUtf8(value, default);
    public void AppendFormatted(ulong value) => AppendUtf8(value, default);
    public void AppendFormatted(ulong value, string? format) => AppendUtf8(value, format);
    public void AppendFormatted(float value) => AppendUtf8(value, default);
    public void AppendFormatted(float value, string? format) => AppendUtf8(value, format);
    public void AppendFormatted(double value) => AppendUtf8(value, default);
    public void AppendFormatted(double value, string? format) => AppendUtf8(value, format);
    public void AppendFormatted(TimeSpan value) => AppendUtf8(value, default);
    public void AppendFormatted(TimeSpan value, string? format) => AppendUtf8(value, format);

    private void AppendUtf8<T>(T value, scoped ReadOnlySpan<char> format) where T : IUtf8SpanFormattable
    {
        if (value.TryFormat(Free, out int written, format, null))
            length += written;
    }

    public void AppendFormatted<T>(T value) => AppendFormatted(value, default);

    public void AppendFormatted<T>(T value, string? format) => AppendFormatted(value, format.AsSpan());

    private void AppendFormatted<T>(T value, scoped ReadOnlySpan<char> format)
    {
        // the casts of a value type to the interfaces it has are not boxes: the JIT calls the method of the type
        if (value is IUtf8SpanFormattable)
        {
            if (((IUtf8SpanFormattable)value).TryFormat(Free, out int written, format, null))
                length += written;
            return;
        }

        if (value is ISpanFormattable)
        {
            Span<char> chars = stackalloc char[MaxFormattedValue];
            if (((ISpanFormattable)value).TryFormat(chars, out int written, format, null))
            {
                AppendFormatted(chars[..written]);
                return;
            }
        }

        AppendFormatted(value?.ToString());
    }
}
