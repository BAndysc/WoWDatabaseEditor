using System;
using System.Text.RegularExpressions;

namespace WDE.PacketViewer.Extraction.Drafts;

public static class SceneText
{
    private static readonly Regex Variable = new(@"\$[gG][^;]*;|\$[a-zA-Z]", RegexOptions.Compiled);
    private static readonly Regex PlayerVariable = new(@"\$[gGnNrRcC]", RegexOptions.Compiled);
    // a line break is $b, or a real one
    private static readonly Regex Spaces = new(@"(\s|\$[bB])+", RegexOptions.Compiled);

    private const int LongestInNote = 60;

    /// <summary>The begin of a line is enough to know which one is meant.</summary>
    public static string Shorten(string text) => text.Length > LongestInNote ? text[..LongestInNote] + "..." : text;

    private static string Normalize(string text) => Spaces.Replace(text, " ").Trim();

    /// <summary>The marks which are often wrong in a database. A question is not the same as a shout.</summary>
    private static bool IsMinor(char c) => c is ',' or '.' or '\'' or '"' or '-' or '\u2019' or '\u2026' || char.IsWhiteSpace(c);

    private static bool SameWords(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase))
            return true;
        int i = 0, j = 0, same = 0;
        while (true)
        {
            while (i < a.Length && IsMinor(a[i]))
                i++;
            while (j < b.Length && IsMinor(b[j]))
                j++;
            if (i == a.Length || j == b.Length)
                return i == a.Length && j == b.Length && same > 0;
            if (char.ToUpperInvariant(a[i++]) != char.ToUpperInvariant(b[j++]))
                return false;
            same++;
        }
    }

    /// <summary>In a shorter text one word can change the meaning.</summary>
    private const int LongTextWords = 8;

    /// <summary>A long text of an older or a newer client can have one word more, e.g. "from down there" and "from there".</summary>
    private static bool HasOneWordMore(string longer, string shorter)
    {
        var (all, less) = (longer.Split(' '), shorter.Split(' '));
        if (all.Length != less.Length + 1 || less.Length < LongTextWords)
            return false;
        var same = 0;
        while (same < less.Length && all[same].Equals(less[same], StringComparison.OrdinalIgnoreCase))
            same++;
        return !IsNegation(all[same]) && SameWords(string.Join(' ', all[(same + 1)..]), string.Join(' ', less[same..]));
    }

    /// <summary>The same words of a long text, but another mark, or one with another letter: "man" and "mon".</summary>
    private static bool HasOneWordLike(string one, string other)
    {
        var (first, second) = (one.Split(' '), other.Split(' '));
        if (first.Length != second.Length || first.Length < LongTextWords || one.EndsWith('?') != other.EndsWith('?'))
            return false;
        var different = -1;
        for (int i = 0; i < first.Length; ++i)
        {
            if (WordOf(first[i]).Equals(WordOf(second[i]), StringComparison.OrdinalIgnoreCase))
                continue;
            if (different >= 0)
                return false;
            different = i;
        }
        return different < 0 || IsLike(WordOf(first[different]), WordOf(second[different]));
    }

    private static ReadOnlySpan<char> WordOf(string word) => word.AsSpan().Trim("!?.,'\"-\u2019\u2026");

    /// <summary>One letter is another one. (a number is another number then, and "now" is not "not")</summary>
    private static bool IsLike(ReadOnlySpan<char> one, ReadOnlySpan<char> other)
    {
        const int shortest = 3;
        if (one.Length != other.Length || one.Length < shortest || IsNegation(one.ToString()) || IsNegation(other.ToString()))
            return false;
        var different = 0;
        for (int i = 0; i < one.Length; ++i)
        {
            if (!char.IsLetter(one[i]) && one[i] != other[i])
                return false;
            if (char.ToUpperInvariant(one[i]) != char.ToUpperInvariant(other[i]))
                ++different;
        }
        return different <= 1;
    }

    private static bool IsNegation(string word) => word.ToLowerInvariant() is "not" or "no" or "never" or "don't" or "can't" or "won't";

    /// <summary>The line has something of the player to whom it is said: the name, the race, the class or the gender.</summary>
    public static bool HasPlayerVariable(string text) => PlayerVariable.IsMatch(text);

    /// <summary>The creature says the same, though a client of another time can have one word more or less, or one spelled in another way.</summary>
    public static bool IsSameLine(string? database, string? sniffed) => Same(database, sniffed) || database != null && sniffed != null &&
        Normalize(database) is var known && Normalize(sniffed) is var said && (HasOneWordMore(known, said) || HasOneWordMore(said, known) || HasOneWordLike(known, said));

    /// <summary>The database text can have variables ($n, $c...) where the sniff has the name of the player.</summary>
    public static bool Same(string? database, string? sniffed)
    {
        if (string.IsNullOrWhiteSpace(database) || string.IsNullOrWhiteSpace(sniffed))
            return false;
        database = Normalize(database);
        sniffed = Normalize(sniffed);
        if (SameWords(database, sniffed))
            return true;
        var parts = Variable.Split(database);
        if (parts.Length == 1 || string.Concat(parts).Trim().Length < 5)
            return false;
        var pattern = "^" + string.Join(".+?", Array.ConvertAll(parts, Regex.Escape)) + "$";
        return Regex.IsMatch(sniffed, pattern, RegexOptions.IgnoreCase);
    }
}
