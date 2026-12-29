using System;
using System.Collections.Generic;
using WDE.ClientData;
using WDE.ClientData.Spells;
using WDE.Common.Services;
using WDE.Module.Attributes;

namespace WDE.DbcStore.Spells;

/// <summary>What the loaders of the client versions leave out, read from the client data when somebody asks for it.</summary>
[AutoRegister]
[SingleInstance]
public class SpellSchemaReader
{
    private readonly Lazy<SpellSchema?> schema;
    private readonly Lazy<IReadOnlyList<SpellDifficulty>> difficulties;

    public SpellSchemaReader(IClientDatabaseProvider provider)
    {
        schema = new(() => provider.Database is { } database ? SpellSchema.TryCreate(database) : null);
        difficulties = new(() => ReadDifficulties(provider.Database));
    }

    /// <summary>Only the clients of 3.x and 4.x have them: later a spell keeps its number in all difficulties.</summary>
    public IReadOnlyList<SpellDifficulty> Difficulties => difficulties.Value;

    private static IReadOnlyList<SpellDifficulty> ReadDifficulties(ClientDatabase? database)
    {
        if (database?["SpellDifficulty"] is not { } table || !table.TryGetColumn("DifficultySpellID", out var spells))
            return [];
        var result = new List<SpellDifficulty>(table.Count);
        foreach (var row in table.Rows())
            result.Add(new SpellDifficulty(SpellOf(row, 0), SpellOf(row, 1), SpellOf(row, 2), SpellOf(row, 3)));
        return result;

        // (some of them are negative)
        uint SpellOf(ClientRow row, int difficulty) => (uint)Math.Max(0, row.GetInt(spells, difficulty));
    }

    public TimeSpan? DurationOf(uint spellId) => schema.Value?.DurationMs((int)spellId) is { } duration ? SpellDurations.FromMilliseconds(duration) : null;

    public SpellRange? RangeOf(uint spellId) => schema.Value?.RangeOf((int)spellId) is var (min, max) ? new SpellRange(min, max) : null;

    public float? MissileSpeedOf(uint spellId) => (float?)schema.Value?.GetDouble((int)spellId, SpellFields.Speed);

    public SpellFamily FamilyOf(uint spellId) => (SpellFamily)(schema.Value?.GetLong((int)spellId, SpellFields.SpellClassSet) ?? 0);

    /// <summary>The numbers of its dummy and script effects which are ids of spells.</summary>
    public IReadOnlyList<uint> SpellsOfScriptEffects(uint spellId)
    {
        if (schema.Value is not { } spells)
            return [];
        List<uint>? found = null;
        foreach (var effect in spells.Effects((int)spellId))
        {
            if ((SpellEffectType)effect.GetLong(SpellFields.Effect) is not (SpellEffectType.Dummy or SpellEffectType.ScriptEffect))
                continue;
            // the number which the server rolls begins with the next one, when there is something to roll
            var number = (int)effect.GetDouble(SpellFields.EffectBasePoints) + (effect.GetLong(SpellFields.EffectDieSides) > 0 ? 1 : 0);
            if (number > 0 && number != spellId && spells.Exists(number))
                (found ??= new()).Add((uint)number);
        }
        return found ?? (IReadOnlyList<uint>)[];
    }
}
