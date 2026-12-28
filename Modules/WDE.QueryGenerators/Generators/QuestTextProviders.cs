using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators;

internal abstract class BaseQuestTextProvider : IQuestTextProvider
{
    private const int MaxEmotes = 4;

    private readonly IMySqlExecutor executor;

    protected BaseQuestTextProvider(IMySqlExecutor executor)
    {
        this.executor = executor;
    }

    protected abstract string TableOf(QuestTextKind kind);
    protected abstract string KeyColumn { get; }
    /// <summary>What the names of the emote columns start with, e.g. OfferReward in OfferRewardEmote1.</summary>
    protected abstract string PrefixOf(QuestTextKind kind);
    protected abstract string TextColumn { get; }
    /// <summary>False: the row is the one of the quest itself, it can only be changed.</summary>
    protected abstract bool HasOwnTable { get; }
    protected virtual string? BuildColumn => null;

    public async Task<QuestTextRow?> Get(QuestTextKind kind, uint quest)
    {
        var prefix = PrefixOf(kind);
        var columns = Enumerable.Range(1, MaxEmotes).SelectMany(i => new[] { $"`{prefix}Emote{i}`", $"`{prefix}EmoteDelay{i}`" });
        if (kind == QuestTextKind.OfferReward)
            columns = columns.Append($"`{TextColumn}`");
        if (BuildColumn != null)
            columns = columns.Append($"`{BuildColumn}`");
        var rows = await executor.ExecuteSelectSql($"SELECT {string.Join(", ", columns)} FROM `{TableOf(kind)}` WHERE `{KeyColumn}` = {quest}");
        if (rows.Rows == 0)
            return null;
        var emotes = new List<QuestTextEmote>();
        for (int i = 0; i < MaxEmotes; ++i)
            if (Convert.ToInt32(rows.Value(0, i * 2)) is var emote and not 0)
                emotes.Add(new QuestTextEmote(emote, Convert.ToUInt32(rows.Value(0, i * 2 + 1))));
        return new QuestTextRow(kind == QuestTextKind.OfferReward ? rows.Value(0, MaxEmotes * 2)?.ToString() : null, emotes)
        {
            Build = BuildColumn != null && !rows.IsNull(0, rows.Columns - 1) ? Convert.ToInt64(rows.Value(0, rows.Columns - 1)) : 0
        };
    }

    public IQuery Update(QuestTextKind kind, uint quest, string? text, IReadOnlyList<QuestTextEmote>? emotes, bool isNew, string? comment)
    {
        var transaction = Queries.BeginTransaction(DataDatabaseType.World);
        var table = transaction.Table(DatabaseTable.WorldTable(TableOf(kind)));
        var row = table.Where(r => r.Column<uint>(KeyColumn) == quest);
        if (isNew && HasOwnTable)
        {
            if (comment != null)
                transaction.Comment(comment);
            row.Delete();
            var values = new Dictionary<string, object?> { [KeyColumn] = quest };
            for (int i = 0; i < MaxEmotes; ++i)
            {
                var (emote, delay) = emotes != null && i < emotes.Count ? emotes[i] : default;
                values[$"{PrefixOf(kind)}Emote{i + 1}"] = emote;
                values[$"{PrefixOf(kind)}EmoteDelay{i + 1}"] = delay;
            }
            if (kind == QuestTextKind.OfferReward)
                values[TextColumn] = text ?? "";
            table.Insert(values);
            return transaction.Close();
        }

        var update = row.ToUpdateQuery();
        if (text != null && kind == QuestTextKind.OfferReward)
            update = update.Set(TextColumn, text);
        for (int i = 0; emotes != null && i < MaxEmotes; ++i)
        {
            var (emote, delay) = i < emotes.Count ? emotes[i] : default;
            update = update.Set($"{PrefixOf(kind)}Emote{i + 1}", emote).Set($"{PrefixOf(kind)}EmoteDelay{i + 1}", delay);
        }
        if (!update.Empty)
            update.Update(comment);
        return transaction.Close();
    }
}

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "TrinityCata", "TrinityMaster", "Azeroth")]
internal class TrinityQuestTextProvider : BaseQuestTextProvider
{
    public TrinityQuestTextProvider(IMySqlExecutor executor) : base(executor) { }

    protected override string TableOf(QuestTextKind kind) => kind == QuestTextKind.Details ? "quest_details" : "quest_offer_reward";
    protected override string KeyColumn => "ID";
    protected override string PrefixOf(QuestTextKind kind) => "";
    protected override string TextColumn => "RewardText";
    protected override string BuildColumn => "VerifiedBuild";
    protected override bool HasOwnTable => true;
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
internal class MangosQuestTextProvider : BaseQuestTextProvider
{
    public MangosQuestTextProvider(IMySqlExecutor executor) : base(executor) { }

    protected override string TableOf(QuestTextKind kind) => "quest_template";
    protected override string KeyColumn => "entry";
    protected override string PrefixOf(QuestTextKind kind) => kind == QuestTextKind.Details ? "Details" : "OfferReward";
    protected override string TextColumn => "OfferRewardText";
    protected override bool HasOwnTable => false;
}
