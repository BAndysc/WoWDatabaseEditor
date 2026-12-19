using WDE.ClientData;
using WDE.ClientData.Spells;
using WDE.Common.Parameters;
using WDE.Module.Attributes;
using WDE.SpellInfo.Model;

namespace WDE.SpellInfo.Services;

[UniqueProvider]
public interface ISpellInfoService
{
    /// <summary>The spell schema of the configured client data, null without client data.</summary>
    SpellSchema? Schema { get; }

    /// <summary>The spell info document, null when the spell doesn't exist (or there's no client data).</summary>
    SpellInfoDocument? Get(int spellId);

    /// <summary>The spell info page text (SpellWork's layout), null when the spell doesn't exist.</summary>
    SpellText? GetText(int spellId);
}

[AutoRegister]
[SingleInstance]
public class SpellInfoService : ISpellInfoService
{
    private readonly IClientDatabaseProvider databaseProvider;
    private readonly IParameterFactory parameterFactory;
    private readonly object sync = new();
    private bool created;
    private SpellSchema? schema;

    public SpellInfoService(IClientDatabaseProvider databaseProvider, IParameterFactory parameterFactory)
    {
        this.databaseProvider = databaseProvider;
        this.parameterFactory = parameterFactory;
    }

    public SpellSchema? Schema
    {
        get
        {
            lock (sync)
            {
                if (!created)
                {
                    created = true;
                    if (databaseProvider.Database is { } database)
                        schema = SpellSchema.TryCreate(database);
                }
                return schema;
            }
        }
    }

    public SpellInfoDocument? Get(int spellId) => Schema is { } s ? SpellInfoBuilder.Build(s, parameterFactory, spellId) : null;

    public SpellText? GetText(int spellId) => Schema is { } s ? SpellTextWriter.Write(s, parameterFactory, spellId) : null;
}
