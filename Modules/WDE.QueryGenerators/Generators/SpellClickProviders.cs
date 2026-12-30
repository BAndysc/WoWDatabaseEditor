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

    public virtual IQuery Add(uint entry, uint spell, NpcSpellClickFlags flags, uint? whileOnQuest, string? comment)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        transaction.Table(Table)
            .Where(row => row.Column<uint>("npc_entry") == entry && row.Column<uint>("spell_id") == spell)
            .Delete();
        // (the client may click it from the start of the quest to its end)
        if (whileOnQuest is { } quest)
            transaction.Table(Table).Insert(new { npc_entry = entry, spell_id = spell, quest_start = quest, quest_start_active = 1, quest_end = quest, cast_flags = (uint)flags, __comment = comment });
        else
            InsertRow(transaction, entry, spell, flags, comment);
        return transaction.Close();
    }

    protected static void InsertRow(IMultiQuery query, uint entry, uint spell, NpcSpellClickFlags flags, string? comment) =>
        query.Table(Table).Insert(new { npc_entry = entry, spell_id = spell, cast_flags = (uint)flags, __comment = comment });
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityCata", "TrinityWrath", "Azeroth")]
internal class TrinitySpellClickProvider : MangosSpellClickProvider
{
    private static readonly DatabaseTable Conditions = DatabaseTable.WorldTable("conditions");
    /// <summary>CONDITION_SOURCE_TYPE_SPELL_CLICK_EVENT and CONDITION_QUESTTAKEN</summary>
    private const int SpellClickSource = 18, QuestTaken = 9;

    public TrinitySpellClickProvider(IMySqlExecutor executor) : base(executor) { }

    public override IQuery Add(uint entry, uint spell, NpcSpellClickFlags flags, uint? whileOnQuest, string? comment)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        transaction.Add(base.Add(entry, spell, flags, null, comment));
        transaction.Table(DatabaseTable.WorldTable("creature_template"))
            .Where(row => row.Column<uint>("entry") == entry)
            .ToUpdateQuery()
            .SetOr("npcflag", (uint)GameDefines.NpcFlags.SpellClick)
            .Update(comment);
        if (whileOnQuest is { } quest)
        {
            transaction.Table(Conditions)
                .Where(row => row.Column<int>("SourceTypeOrReferenceId") == SpellClickSource && row.Column<uint>("SourceGroup") == entry && row.Column<uint>("SourceEntry") == spell)
                .Delete();
            transaction.Table(Conditions).Insert(new
            {
                SourceTypeOrReferenceId = SpellClickSource, SourceGroup = entry, SourceEntry = spell, SourceId = 0, ElseGroup = 0, ConditionTypeOrReference = QuestTaken,
                ConditionTarget = 0, ConditionValue1 = quest, ConditionValue2 = 0, ConditionValue3 = 0, NegativeCondition = 0, Comment = $"{comment} - Required quest active for spellclick"
            });
        }
        return transaction.Close();
    }
}
