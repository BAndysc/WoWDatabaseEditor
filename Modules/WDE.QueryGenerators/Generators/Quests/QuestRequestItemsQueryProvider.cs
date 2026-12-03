using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators.Quests;

[AutoRegister]
[RequiresCore("TrinityMaster", "TrinityCata", "TrinityWrath", "Azeroth")]
public class TrinityQuestRequestItemsQueryProvider : IUpdateQueryProvider<QuestRequestItemsDiff>
{
    public DatabaseTable TableName => DatabaseTable.WorldTable("quest_request_items");

    public IQuery Update(QuestRequestItemsDiff diff)
    {
        var trans = Queries.BeginTransaction(DataDatabaseType.World);
        if (diff.IsNew)
        {
            trans.Table(TableName).Where(row => row.Column<uint>("ID") == diff.Id).Delete();
            trans.Table(TableName).Insert(new
            {
                ID = diff.Id,
                EmoteOnComplete = diff.EmoteOnComplete ?? 0,
                EmoteOnIncomplete = diff.EmoteOnIncomplete ?? 0,
                CompletionText = diff.CompletionText ?? "",
                __comment = diff.Title
            });
            return trans.Close();
        }

        var update = trans.Table(TableName).Where(row => row.Column<uint>("ID") == diff.Id).ToUpdateQuery();
        if (diff.EmoteOnComplete.HasValue)
            update = update.Set("EmoteOnComplete", diff.EmoteOnComplete.Value);
        if (diff.EmoteOnIncomplete.HasValue)
            update = update.Set("EmoteOnIncomplete", diff.EmoteOnIncomplete.Value);
        if (diff.CompletionText != null)
            update = update.Set("CompletionText", diff.CompletionText);
        if (!update.Empty)
            update.Update(diff.Title);
        return trans.Close();
    }
}

/// <summary>CMaNGOS keeps the request items texts in quest_template (no quest_request_items table).</summary>
[AutoRegister]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
public class MangosQuestRequestItemsQueryProvider : IUpdateQueryProvider<QuestRequestItemsDiff>
{
    public DatabaseTable TableName => DatabaseTable.WorldTable("quest_template");

    public IQuery Update(QuestRequestItemsDiff diff)
    {
        var trans = Queries.BeginTransaction(DataDatabaseType.World);
        var update = trans.Table(TableName).Where(row => row.Column<uint>("entry") == diff.Id).ToUpdateQuery();
        if (diff.EmoteOnComplete.HasValue)
            update = update.Set("CompleteEmote", diff.EmoteOnComplete.Value);
        if (diff.EmoteOnIncomplete.HasValue)
            update = update.Set("IncompleteEmote", diff.EmoteOnIncomplete.Value);
        if (diff.CompletionText != null)
            update = update.Set("RequestItemsText", diff.CompletionText);
        if (!update.Empty)
            update.Update(diff.Title);
        return trans.Close();
    }
}
