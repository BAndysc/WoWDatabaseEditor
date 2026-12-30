using System.Collections.Frozen;
using WDE.Common.Database;
using WDE.Common.Services;

namespace WDE.MapSpawns.Models;

/// <summary>The auras which a creature of the database always has.</summary>
/// <param name="Spells">which put them on</param>
/// <param name="LiesDead">it only looks dead, by an aura or by its flags</param>
public readonly record struct CreatureAuras(IReadOnlyList<uint> Spells, bool LiesDead)
{
    public static readonly CreatureAuras None = new([], false);

    /// <summary>"Permanent Feign Death" and the like: only dummies for the client, the servers have scripts for them.</summary>
    private static readonly FrozenSet<uint> ScriptedFeignDeaths = FrozenSet.Create<uint>(
    [
        28559, 28728, 29266, 31261, 35356, 35357, 36545, 37493, 42520, 42557,
        51329, 52593, 55795, 57626, 57685, 58768, 58806, 58951, 64461, 65985,
        66419, 70112, 70592, 70628, 70630, 71598, 74490, 75511, 80636, 80661,
        82436, 84386, 85267, 86378, 87259, 88435, 96733, 119073, 122263, 130966,
        131041, 135252, 138767, 141502, 145362, 145363, 146007, 146587, 151020, 153277,
        155184, 159474, 162084, 162323, 169471, 192921, 193842, 201326, 231580, 265448,
        299698, 325988, 371491,
    ]);

    /// <param name="spells">the client data</param>
    /// <param name="template">of the creature</param>
    /// <param name="addon">with the auras, null = it has none</param>
    public static CreatureAuras Of(ISpellService spells, ICreatureTemplate template, IBaseCreatureAddon? addon)
    {
        var auras = Parse(addon?.Auras);
        var liesDead = template.UnitFlags2.HasFlag(GameDefines.UnitFlags2.FeignDeath) || auras.Any(spell => FeignsDeath(spells, spell));
        return auras.Count == 0 && !liesDead ? None : new CreatureAuras(auras, liesDead);
    }

    /// <summary>The spells, with spaces between them.</summary>
    public static IReadOnlyList<uint> Parse(string? auras)
    {
        if (string.IsNullOrWhiteSpace(auras))
            return [];
        var spells = new List<uint>();
        foreach (var part in auras.AsSpan().SplitAny(' ', ','))
            if (uint.TryParse(auras.AsSpan(part), out var spell) && spell != 0 && !spells.Contains(spell))
                spells.Add(spell);
        return spells;
    }

    private static bool FeignsDeath(ISpellService spells, uint spell)
    {
        if (ScriptedFeignDeaths.Contains(spell))
            return true;
        if (!spells.Exists(spell))
            return false;
        for (int i = 0, count = spells.GetSpellEffectsCount(spell); i < count; ++i)
            if (spells.GetSpellAuraType(spell, i) == SpellAuraType.FeignDeath)
                return true;
        return false;
    }
}
