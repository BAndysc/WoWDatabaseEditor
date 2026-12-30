using System.Text.RegularExpressions;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Texts in packets have placeholders which the client fills.</summary>
public static partial class ChatText
{
    [GeneratedRegex(@"\$g\s*([^:;]*):([^;]*);", RegexOptions.IgnoreCase)]
    private static partial Regex GenderRegex();

    [GeneratedRegex(@"\$n", RegexOptions.IgnoreCase)]
    private static partial Regex PlayerNameRegex();

    // $r and $c are written small, $R and $C as names
    [GeneratedRegex(@"\$([rRcC])")]
    private static partial Regex RaceOrClassRegex();

    private static readonly string?[] Races =
    {
        null, "Human", "Orc", "Dwarf", "Night Elf", "Undead", "Tauren", "Gnome", "Troll", "Goblin", "Blood Elf", "Draenei",
        null, null, null, null, null, null, null, null, null, null, "Worgen", null, "Pandaren", "Pandaren", "Pandaren",
        "Nightborne", "Highmountain Tauren", "Void Elf", "Lightforged Draenei", "Zandalari Troll", "Kul Tiran", null, "Dark Iron Dwarf", "Vulpera",
        "Mag'har Orc", "Mechagnome"
    };

    private static readonly string?[] Classes =
    {
        null, "Warrior", "Paladin", "Hunter", "Rogue", "Priest", "Death Knight", "Shaman", "Mage", "Warlock", "Monk", "Druid",
        "Demon Hunter", "Evoker"
    };

    // what the client draws instead of showing: a picture, a color and its end, a link and its ends
    [GeneratedRegex(@"\|T[^|]*\|t|\|c[0-9a-fA-F]{8}|\|r|\|H[^|]*\|h|\|h", RegexOptions.None)]
    private static partial Regex MarkupRegex();

    /// <summary>Fills the text, the player is who reads it. A race or class of 0 = not known: its placeholder stays.</summary>
    public static string Fill(string text, string speaker, string player, bool isPlayerFemale, int playerRace = 0, int playerClass = 0)
    {
        if (text.Contains('$'))
        {
            text = GenderRegex().Replace(text, m => m.Groups[isPlayerFemale ? 2 : 1].Value.Trim());
            text = PlayerNameRegex().Replace(text, _ => player);
            text = text.Replace("$b", "\n", StringComparison.OrdinalIgnoreCase);
            text = RaceOrClassRegex().Replace(text, m =>
            {
                char kind = m.Groups[1].Value[0];
                var names = kind is 'r' or 'R' ? Races : Classes;
                int id = kind is 'r' or 'R' ? playerRace : playerClass;
                if (id <= 0 || id >= names.Length || names[id] is not { } name)
                    return m.Value;
                return char.IsLower(kind) ? name.ToLowerInvariant() : name;
            });
        }
        if (text.Contains('|'))
            text = MarkupRegex().Replace(text, "").Trim();
        return text.Replace("%s", speaker);
    }
}
