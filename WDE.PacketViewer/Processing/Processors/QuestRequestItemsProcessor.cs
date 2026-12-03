using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.MVVM.Observable;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;
using WowPacketParser.Proto;
using WowPacketParser.Proto.Processing;

namespace WDE.PacketViewer.Processing.Processors;

[AutoRegister]
public class QuestRequestItemsProcessor : PacketProcessor<bool>, IPacketTextDumper
{
    private readonly IDatabaseProvider databaseProvider;
    private readonly IQueryGenerator<QuestRequestItemsDiff> queryGenerator;

    private Dictionary<uint, string> titles = new();
    private Dictionary<uint, string> completionTexts = new();
    private Dictionary<uint, int> emotesCompleted = new();
    private Dictionary<uint, int> emotesNonCompleted = new();

    public QuestRequestItemsProcessor(IDatabaseProvider databaseProvider, IQueryGenerator<QuestRequestItemsDiff> queryGenerator)
    {
        this.databaseProvider = databaseProvider;
        this.queryGenerator = queryGenerator;
    }
    
    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverRequestItems packet)
    {
        completionTexts[packet.QuestId] = packet.CompletionText.ToString() ?? "";
        bool isComplete = packet.StatusFlags.HasFlagFast(PacketQuestStatusFlags.KillCreditComplete) &&
                          packet.StatusFlags.HasFlagFast(PacketQuestStatusFlags.CollectableComplete) &&
                          packet.StatusFlags.HasFlagFast(PacketQuestStatusFlags.QuestStatusUnk8) &&
                          packet.StatusFlags.HasFlagFast(PacketQuestStatusFlags.QuestStatusUnk16) &&
                          packet.StatusFlags.HasFlagFast(PacketQuestStatusFlags.QuestStatusUnk64) &&
                          packet.StatusFlags.HasFlagFast(PacketQuestStatusFlags.QuestStatusUnk128);
        titles[packet.QuestId] = packet.QuestTitle.ToString() ?? "";
        if (isComplete)
            emotesCompleted[packet.QuestId] = packet.EmoteType;
        else
            emotesNonCompleted[packet.QuestId] = packet.EmoteType;
        return base.Process(in basePacket, in packet);
    }

    public async Task<string> Generate()
    {
        var q = Queries.BeginTransaction(DataDatabaseType.World);
        foreach (var id in completionTexts.Keys)
        {
            int? emoteCompleted = emotesCompleted.TryGetValue(id, out int emote) ? emote : null;
            int? emoteNonCompleted = emotesNonCompleted.TryGetValue(id, out int emote2) ? emote2 : null;
            var completionText = completionTexts[id];
            var title = titles[id];

            // null on CMaNGOS: the texts live in quest_template there, the diff then sets every sniffed value
            var existing = await databaseProvider.GetQuestRequestItem(id);
            var diff = existing == null
                ? new QuestRequestItemsDiff
                {
                    Id = id, Title = title, IsNew = true, CompletionText = completionText,
                    EmoteOnComplete = emoteCompleted, EmoteOnIncomplete = emoteNonCompleted
                }
                : new QuestRequestItemsDiff
                {
                    Id = id, Title = title,
                    CompletionText = existing.CompletionText != completionText ? completionText : null,
                    EmoteOnComplete = emoteCompleted.HasValue && existing.EmoteOnComplete != emoteCompleted.Value ? emoteCompleted : null,
                    EmoteOnIncomplete = emoteNonCompleted.HasValue && existing.EmoteOnIncomplete != emoteNonCompleted.Value ? emoteNonCompleted : null,
                };

            var query = queryGenerator.TryUpdate(diff);
            if (query == null)
            {
                q.Comment("Quest request items are not supported by the current core");
                break;
            }
            q.Add(query);
        }

        return q.Close().QueryString;
    }
}
