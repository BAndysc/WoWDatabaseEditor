using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators;

/// <summary>This core gives the npc flag itself to every creature with a spell.</summary>
[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK")]
internal class MangosSpellClickProvider : ISpellClickProvider
{
    private static readonly DatabaseTable Table = DatabaseTable.WorldTable("npc_spellclick_spells");

    private readonly IMySqlExecutor executor;

    public MangosSpellClickProvider(IMySqlExecutor executor)
    {
        this.executor = executor;
    }

    public async Task<IReadOnlyList<(uint Spell, NpcSpellClickFlags Flags)>> GetSpells(uint entry)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT `spell_id`, `cast_flags` FROM `npc_spellclick_spells` WHERE `npc_entry` = {entry}");
        return rows.Select(row => (Convert.ToUInt32(rows.Value(row, 0)), (NpcSpellClickFlags)Convert.ToInt32(rows.Value(row, 1)))).ToList();
    }

    public virtual IQuery Add(uint entry, uint spell, NpcSpellClickFlags flags, string? comment)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        transaction.Table(Table)
            .Where(row => row.Column<uint>("npc_entry") == entry && row.Column<uint>("spell_id") == spell)
            .Delete();
        transaction.Table(Table).Insert(new { npc_entry = entry, spell_id = spell, cast_flags = (uint)flags, __comment = comment });
        return transaction.Close();
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityCata", "TrinityWrath", "Azeroth")]
internal class TrinitySpellClickProvider : MangosSpellClickProvider
{
    public TrinitySpellClickProvider(IMySqlExecutor executor) : base(executor) { }

    public override IQuery Add(uint entry, uint spell, NpcSpellClickFlags flags, string? comment)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        transaction.Add(base.Add(entry, spell, flags, comment));
        transaction.Table(DatabaseTable.WorldTable("creature_template"))
            .Where(row => row.Column<uint>("entry") == entry)
            .ToUpdateQuery()
            .SetOr("npcflag", (uint)GameDefines.NpcFlags.SpellClick)
            .Update(comment);
        return transaction.Close();
    }
}
