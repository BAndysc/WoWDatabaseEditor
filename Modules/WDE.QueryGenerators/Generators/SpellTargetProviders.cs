using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators;

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityCata", "TrinityWrath", "Azeroth")]
internal class TrinitySpellTargetProvider : ISpellTargetProvider
{
    private const int ConditionSourceImplicitTarget = 13;
    private const int ConditionObjectEntryGuid = 31;
    /// <summary>The types of objects in this condition.</summary>
    private const int TypeCreature = 3, TypePlayer = 4, TypeGameObject = 5;

    private readonly IDatabaseProvider database;
    private readonly IConditionQueryGenerator conditions;

    public TrinitySpellTargetProvider(IDatabaseProvider database, IConditionQueryGenerator conditions)
    {
        this.database = database;
        this.conditions = conditions;
    }

    public bool Supports(SpellTargetKind kind) => true;

    public bool SupportsSpawns => true;
    public bool TakesFocusObjects => true;

    public async Task<KnownSpellTargets> GetTargets(uint spell)
    {
        var lines = await LinesOf(spell);
        var targets = lines.Select(TargetOf).OfType<SpellTargetEntry>().ToHashSet();
        return new KnownSpellTargets(targets, lines.Any(l => TargetOf(l) == null));
    }

    public async Task<IQuery> Add(uint spell, uint effectMask, IReadOnlyList<NewSpellTarget> targets, string? comment)
    {
        var existing = await LinesOf(spell);
        // the ones which share an effect must have the same effects
        long group = existing.FirstOrDefault(l => (l.SourceGroup & effectMask) != 0)?.SourceGroup ?? effectMask;
        var firstElse = existing.Where(l => l.SourceGroup == group).Select(l => l.ElseGroup + 1).DefaultIfEmpty(0).Max();
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        if (firstElse == 0)
            transaction.Add(conditions.BuildDeleteQuery(new IDatabaseProvider.ConditionKey(ConditionSourceImplicitTarget, group, (int)spell, 0)));
        transaction.Add(conditions.BuildInsertQuery(targets.Select((target, i) => (IConditionLine)new AbstractConditionLine
        {
            SourceType = ConditionSourceImplicitTarget, SourceGroup = group, SourceEntry = (int)spell, ElseGroup = firstElse + i,
            ConditionType = ConditionObjectEntryGuid, ConditionValue1 = TypeOf(target.Target.Kind), ConditionValue2 = target.Target.Entry, ConditionValue3 = (int)(target.Spawn ?? 0), Comment = comment ?? ""
        }).ToList()));
        return transaction.Close();
    }

    private Task<IReadOnlyList<IConditionLine>> LinesOf(uint spell) => database.GetConditionsForAsync(ConditionSourceImplicitTarget, (int)spell, 0);

    private static int TypeOf(SpellTargetKind kind) => kind switch
    {
        SpellTargetKind.Creature => TypeCreature,
        SpellTargetKind.GameObject => TypeGameObject,
        _ => TypePlayer
    };

    /// <returns>null = it says something else than an entry</returns>
    private static SpellTargetEntry? TargetOf(IConditionLine line) => line is not { ConditionType: ConditionObjectEntryGuid, NegativeCondition: 0 } ? null : line.ConditionValue1 switch
    {
        TypeCreature => new SpellTargetEntry(SpellTargetKind.Creature, (uint)line.ConditionValue2),
        TypeGameObject => new SpellTargetEntry(SpellTargetKind.GameObject, (uint)line.ConditionValue2),
        TypePlayer => new SpellTargetEntry(SpellTargetKind.Player, 0),
        _ => null
    };
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosSpellTargetProvider : ISpellTargetProvider
{
    private enum TargetType
    {
        GameObject = 0,
        Creature = 1,
        DeadCreature = 2
    }

    private static readonly DatabaseTable Table = DatabaseTable.WorldTable("spell_script_target");

    private readonly IMySqlExecutor executor;

    public MangosSpellTargetProvider(IMySqlExecutor executor)
    {
        this.executor = executor;
    }

    public bool Supports(SpellTargetKind kind) => kind != SpellTargetKind.Player;

    public bool SupportsSpawns => false;
    public bool TakesFocusObjects => false;

    public async Task<KnownSpellTargets> GetTargets(uint spell)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT `type`, `targetEntry` FROM `spell_script_target` WHERE `entry` = {spell}");
        var targets = new HashSet<SpellTargetEntry>();
        var hasOther = false;
        foreach (var row in rows)
        {
            var (type, entry) = ((TargetType)Convert.ToInt32(rows.Value(row, 0)), Convert.ToUInt32(rows.Value(row, 1)));
            if (type is TargetType.Creature or TargetType.DeadCreature)
                targets.Add(new SpellTargetEntry(SpellTargetKind.Creature, entry));
            // (without an entry it is the one which the spell focus of the spell names)
            else if (type == TargetType.GameObject && entry != 0)
                targets.Add(new SpellTargetEntry(SpellTargetKind.GameObject, entry));
            else
                hasOther = true;
        }
        return new KnownSpellTargets(targets, hasOther);
    }

    public Task<IQuery> Add(uint spell, uint effectMask, IReadOnlyList<NewSpellTarget> newTargets, string? comment)
    {
        var targets = newTargets.Select(t => t.Target).ToList();
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        foreach (var target in targets)
        {
            var type = (int)(target.Kind == SpellTargetKind.GameObject ? TargetType.GameObject : TargetType.Creature);
            transaction.Table(Table)
                .Where(row => row.Column<uint>("entry") == spell && row.Column<int>("type") == type && row.Column<uint>("targetEntry") == target.Entry)
                .Delete();
        }
        transaction.Table(Table).BulkInsert(targets.Select(target => new
        {
            entry = spell, type = (int)(target.Kind == SpellTargetKind.GameObject ? TargetType.GameObject : TargetType.Creature), targetEntry = target.Entry, inverseEffectMask = 0, __comment = comment
        }));
        return Task.FromResult<IQuery>(transaction.Close());
    }
}
