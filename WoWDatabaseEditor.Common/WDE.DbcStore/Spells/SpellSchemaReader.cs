using System;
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

    public SpellSchemaReader(IClientDatabaseProvider provider)
    {
        schema = new(() => provider.Database is { } database ? SpellSchema.TryCreate(database) : null);
    }

    public TimeSpan? DurationOf(uint spellId) => schema.Value?.DurationMs((int)spellId) switch
    {
        null or 0 => null,
        < 0 => TimeSpan.MaxValue,
        { } duration => TimeSpan.FromMilliseconds(duration)
    };

    public SpellRange? RangeOf(uint spellId) => schema.Value?.RangeOf((int)spellId) is var (min, max) ? new SpellRange(min, max) : null;

    public float? MissileSpeedOf(uint spellId) => (float?)schema.Value?.GetDouble((int)spellId, SpellFields.Speed);
}
