using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators;

internal abstract class BaseTrinityPhaseAreaProvider : IPhaseAreaProvider
{
    private const int ConditionSourcePhase = 26;
    private const int ConditionQuestState = 47;
    private const int ConditionObjectiveProgress = 48;

    private static readonly DatabaseTable Table = DatabaseTable.WorldTable("phase_area");

    private readonly IMySqlExecutor executor;
    private readonly IDatabaseProvider database;
    private readonly IConditionQueryGenerator conditions;

    protected BaseTrinityPhaseAreaProvider(IMySqlExecutor executor, IDatabaseProvider database, IConditionQueryGenerator conditions)
    {
        this.executor = executor;
        this.database = database;
        this.conditions = conditions;
    }

    public abstract bool HasObjectiveConditions { get; }

    public async Task<IReadOnlyDictionary<uint, List<uint>>> GetAreas(IReadOnlyCollection<uint> phases)
    {
        var result = new Dictionary<uint, List<uint>>();
        if (phases.Count == 0)
            return result;
        var rows = await executor.ExecuteSelectSql($"SELECT `PhaseId`, `AreaId` FROM `phase_area` WHERE `PhaseId` IN ({string.Join(", ", phases)}) ORDER BY `AreaId`");
        foreach (var row in rows)
        {
            var phase = Convert.ToUInt32(rows.Value(row, 0));
            if (!result.TryGetValue(phase, out var areas))
                result[phase] = areas = new List<uint>();
            areas.Add(Convert.ToUInt32(rows.Value(row, 1)));
        }
        return result;
    }

    public Task<IReadOnlyList<IConditionLine>> GetConditions(uint phase) =>
        database.GetConditionsForAsync(IDatabaseProvider.ConditionKeyMask.SourceGroup, new IDatabaseProvider.ConditionKey(ConditionSourcePhase, phase));

    public async Task<IReadOnlyList<PhaseRule>> GetRules()
    {
        var rows = await executor.ExecuteSelectSql("SELECT `AreaId`, `PhaseId` FROM `phase_area` ORDER BY `AreaId`, `PhaseId`");
        var areas = rows.Select(row => (Convert.ToUInt32(rows.Value(row, 0)), Convert.ToUInt32(rows.Value(row, 1)))).ToList();
        var lines = await database.GetConditionsForAsync(IDatabaseProvider.ConditionKeyMask.None, new IDatabaseProvider.ConditionKey(ConditionSourcePhase));

        // conditions with a negative type are rows of their own, with this type as their source
        var references = new Dictionary<int, IReadOnlyList<IConditionLine>>();
        var toLoad = new Queue<int>(lines.Where(l => l.ConditionType < 0).Select(l => l.ConditionType));
        while (toLoad.TryDequeue(out var reference))
        {
            if (references.ContainsKey(reference))
                continue;
            var shared = await database.GetConditionsForAsync(IDatabaseProvider.ConditionKeyMask.None, new IDatabaseProvider.ConditionKey(reference));
            references[reference] = shared;
            foreach (var line in shared)
                if (line.ConditionType < 0)
                    toLoad.Enqueue(line.ConditionType);
        }
        return TrinityPhaseRules.Build(areas, lines, references);
    }

    public IQuery Insert(PhaseAreaUpdate update)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        transaction.Table(Table)
            .Where(row => row.Column<uint>("AreaId") == update.Area && row.Column<uint>("PhaseId") == update.Phase)
            .Delete();
        transaction.Table(Table).Insert(new { AreaId = update.Area, PhaseId = update.Phase, Comment = update.Comment ?? "" });
        transaction.Add(conditions.BuildDeleteQuery(new IDatabaseProvider.ConditionKey(ConditionSourcePhase, update.Phase, (int)update.Area, 0)));
        if (update.Conditions.Count > 0)
            transaction.Add(conditions.BuildInsertQuery(update.Conditions.Select(c => ToLine(update, c)).ToList()));
        return transaction.Close();
    }

    private static IConditionLine ToLine(PhaseAreaUpdate update, PhaseCondition condition)
    {
        bool objective = condition.Objective != 0;
        return new AbstractConditionLine
        {
            SourceType = ConditionSourcePhase,
            SourceGroup = update.Phase,
            SourceEntry = (int)update.Area,
            ConditionType = objective ? ConditionObjectiveProgress : ConditionQuestState,
            ConditionValue1 = objective ? condition.Objective : condition.Quest,
            ConditionValue2 = objective ? 0 : TrinityQuestStatusMask.Of(condition.States),
            ConditionValue3 = objective ? condition.ObjectiveAmount : 0,
            NegativeCondition = condition.Negated ? 1 : 0,
            Comment = condition.Comment
        };
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster")]
internal class TrinityMasterPhaseAreaProvider : BaseTrinityPhaseAreaProvider
{
    public TrinityMasterPhaseAreaProvider(IMySqlExecutor executor, IDatabaseProvider database, IConditionQueryGenerator conditions)
        : base(executor, database, conditions) { }

    public override bool HasObjectiveConditions => true;
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityCata")]
internal class TrinityCataPhaseAreaProvider : BaseTrinityPhaseAreaProvider
{
    public TrinityCataPhaseAreaProvider(IMySqlExecutor executor, IDatabaseProvider database, IConditionQueryGenerator conditions)
        : base(executor, database, conditions) { }

    public override bool HasObjectiveConditions => false;
}
