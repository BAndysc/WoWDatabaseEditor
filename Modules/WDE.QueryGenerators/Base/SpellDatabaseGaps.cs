using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Services;
using WDE.Module.Attributes;

namespace WDE.QueryGenerators.Base;

/// <summary>Some spells do nothing on a server without rows of the database: whom they hit or where they go is not in the client.</summary>
[AutoRegister]
[SingleInstance]
public class SpellDatabaseGaps(IDbcSpellService spells, IEnumerable<ISpellTargetProvider> targets, IEnumerable<ISpellPlaceProvider> places)
{
    private readonly ISpellTargetProvider? targets = targets.FirstOrDefault();
    private readonly ISpellPlaceProvider? places = places.FirstOrDefault();

    /// <returns>what the database lacks for the spell, for a reader</returns>
    public async Task<IReadOnlyList<string>> Find(uint spell)
    {
        var gaps = new List<string>();
        if (!spells.Exists(spell))
            return gaps;
        List<int> nearby = [], fixedPlaces = [];
        for (int i = 0, count = spells.GetSpellEffectsCount(spell); i < count; ++i)
        {
            var (a, b) = spells.GetSpellEffectTargetType(spell, i);
            if (a.IsNearbyEntry() || b.IsNearbyEntry())
                nearby.Add(i);
            if (a == SpellTarget.DestDb || b == SpellTarget.DestDb)
                fixedPlaces.Add(i);
        }
        if (nearby.Count > 0 && targets != null && !(targets.TakesFocusObjects && spells.GetSpellFocus(spell) > 0) && (await targets.GetTargets(spell)).IsEmpty)
            gaps.Add($"{Effects(nearby)} for the closest creature or object of an entry which the database has to tell, and it does not: without implicit target conditions (spell_script_target on CMaNGOS) the cast fails, unless a script of the core finds the target");
        if (fixedPlaces.Count > 0 && places != null && (await places.GetPlaces(spell)).Count == 0)
            gaps.Add($"{Effects(fixedPlaces)} for a place of spell_target_position, and the spell has none there: the server doesn't know where it goes");
        return gaps;
    }

    private static string Effects(IReadOnlyList<int> indexes) => indexes.Count == 1 ? $"Effect {indexes[0]} looks" : $"Effects {string.Join(", ", indexes)} look";
}
