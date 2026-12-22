using System.Text.RegularExpressions;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Texts in packets have placeholders which the client fills.</summary>
public static partial class ChatText
{
    [GeneratedRegex(@"\$g\s*([^:;]*):([^;]*);", RegexOptions.IgnoreCase)]
    private static partial Regex GenderRegex();

    [GeneratedRegex(@"\$n", RegexOptions.IgnoreCase)]
    private static partial Regex PlayerNameRegex();

    /// <summary>Fills the text, the player is who reads it.</summary>
    public static string Fill(string text, string speaker, string player, bool isPlayerFemale)
    {
        if (text.Contains('$'))
        {
            text = GenderRegex().Replace(text, m => m.Groups[isPlayerFemale ? 2 : 1].Value.Trim());
            text = PlayerNameRegex().Replace(text, _ => player);
            text = text.Replace("$b", "\n", StringComparison.OrdinalIgnoreCase);
        }
        return text.Replace("%s", speaker);
    }
}
