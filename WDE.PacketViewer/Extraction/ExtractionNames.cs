using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Services;

namespace WDE.PacketViewer.Extraction;

/// <summary>Names of things in titles and notes: "Fireball (133)", or "spell 133" when the client data does not have it.</summary>
public static class ExtractionNames
{
    public static string Named(this IDbcSpellService spells, uint spell) =>
        spells.SpellCount > 0 && spells.Exists(spell) && spells.GetName(spell) is { Length: > 0 } name ? $"{name} ({spell})" : $"spell {spell}";

    /// <returns>e.g. "ONESHOT_TALK (1)", without the name only the number</returns>
    public static string Named(this IParameterFactory parameters, string parameter, uint value) =>
        parameters.Factory(parameter).Items is { } options && options.TryGetValue(value, out var option) && option.Name.Length > 0 ? $"{option.Name} ({value})" : value.ToString();

    /// <returns>e.g. "quest Kobold Camp Cleanup (7)", without the name "quest 7"</returns>
    public static async Task<string> NamedQuest(this IDatabaseProvider database, uint quest) =>
        await database.GetQuestTemplate(quest) is { Name: { Length: > 0 } name } ? $"quest {name} ({quest})" : $"quest {quest}";

    /// <summary>The number first, e.g. "133 Fireball".</summary>
    /// <param name="spells">has the names</param>
    /// <param name="spell">null = not known</param>
    public static string NumberAndName(this ISpellService spells, uint? spell) =>
        spell is not { } id ? "?" : spells.Exists(id) ? $"{id} {spells.GetName(id)}" : id.ToString();
}
