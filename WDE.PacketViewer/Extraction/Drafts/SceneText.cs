using System;
using System.Text.RegularExpressions;

namespace WDE.PacketViewer.Extraction.Drafts;

public static class SceneText
{
    private static readonly Regex Variable = new(@"\$[gG][^;]*;|\$[a-zA-Z]", RegexOptions.Compiled);
    private static readonly Regex PlayerVariable = new(@"\$[gGnNrRcC]", RegexOptions.Compiled);
    // a line break is $b, or a real one
    private static readonly Regex Spaces = new(@"(\s|\$[bB])+", RegexOptions.Compiled);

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

    /// <summary>The line has something of the player to whom it is said: the name, the race, the class or the gender.</summary>
    public static bool HasPlayerVariable(string text) => PlayerVariable.IsMatch(text);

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
