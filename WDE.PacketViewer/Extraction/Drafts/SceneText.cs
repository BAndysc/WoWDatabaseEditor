using System;
using System.Text.RegularExpressions;

namespace WDE.PacketViewer.Extraction.Drafts;

public static class SceneText
{
    private static readonly Regex Variable = new(@"\$[gG][^;]*;|\$[a-zA-Z]", RegexOptions.Compiled);
    // a line break is $b, or a real one
    private static readonly Regex Spaces = new(@"(\s|\$[bB])+", RegexOptions.Compiled);

    private static string Normalize(string text) => Spaces.Replace(text, " ").Trim();

    /// <summary>The database text can have variables ($n, $c...) where the sniff has the name of the player.</summary>
    public static bool Same(string? database, string? sniffed)
    {
        if (string.IsNullOrWhiteSpace(database) || string.IsNullOrWhiteSpace(sniffed))
            return false;
        database = Normalize(database);
        sniffed = Normalize(sniffed);
        if (string.Equals(database, sniffed, StringComparison.OrdinalIgnoreCase))
            return true;
        var parts = Variable.Split(database);
        if (parts.Length == 1 || string.Concat(parts).Trim().Length < 5)
            return false;
        var pattern = "^" + string.Join(".+?", Array.ConvertAll(parts, Regex.Escape)) + "$";
        return Regex.IsMatch(sniffed, pattern, RegexOptions.IgnoreCase);
    }
}
