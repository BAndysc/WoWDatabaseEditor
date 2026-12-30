using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.QueryGenerators.Base;
using WDE.SmartScriptEditor.Models;

namespace WDE.SmartScriptEditor.Inspections.Database;

/// <summary>The core tells only the giver and the ender of a quest about it: an event which waits for the quest of somebody else never happens.</summary>
/// <param name="database">with the givers and enders</param>
/// <param name="questRelations">tells the quests of game events, null = the core has none</param>
internal sealed class QuestsInspection(IDatabaseProvider database, IQuestRelationProvider? questRelations)
{
    private const int EventAcceptedQuest = 19, EventRewardQuest = 20;
    private const int QuestParameter = 0;

    public async Task<IReadOnlyList<IInspectionResult>> Inspect(SmartScript script)
    {
        if (OwnerOf(script) is not { } owner)
            return [];
        var problems = new List<IInspectionResult>();
        // (a copy: the user can go on editing while the database answers)
        foreach (var e in script.Events.Where(e => e.Id is EventAcceptedQuest or EventRewardQuest).ToList())
            if (e.GetParameter(QuestParameter).Value is > 0 and <= uint.MaxValue and var quest && await ProblemOf(owner, (uint)quest, e.Id == EventAcceptedQuest) is { } problem)
                problems.Add(new InspectionResult { Severity = DiagnosticSeverity.Warning, Line = e.VirtualLineId, Message = problem });
        return problems;
    }

    private readonly record struct Owner(QuestRelationObjectType Type, uint Entry)
    {
        public override string ToString() => Type == QuestRelationObjectType.Creature ? "creature" : "gameobject";
    }

    /// <summary>null = it has no quests, or a script of a spawn doesn't tell the entry</summary>
    private static Owner? OwnerOf(SmartScript script)
    {
        QuestRelationObjectType? type = script.SourceType switch
        {
            SmartScriptType.Creature => QuestRelationObjectType.Creature,
            SmartScriptType.GameObject => QuestRelationObjectType.GameObject,
            _ => null
        };
        uint? entry = script.EntryOrGuid > 0 ? (uint)script.EntryOrGuid : script.Entry;
        return type is { } owner && entry is { } known ? new Owner(owner, known) : null;
    }

    private async Task<string?> ProblemOf(Owner owner, uint quest, bool isAccepted)
    {
        var others = isAccepted ? await database.GetQuestStarters(quest) : await database.GetQuestEnders(quest);
        if (others.Any(r => r.Type == owner.Type && r.Entry == owner.Entry) || isAccepted && await IsOfGameEvent(owner, quest))
            return null;
        var title = (await database.GetQuestTemplate(quest))?.Name;
        var (does, takes) = isAccepted ? ("give it", "gives") : ("take it back", "takes back");
        var message = $"The event waits for the quest {quest}{(title == null ? ", which does not exist" : $" \"{title}\"")}, but this {owner} does not {does}: the event will never happen.";
        if (title != null && await ReplacementOf(owner, quest, title, isAccepted) is { } replacement)
            return $"{message} It {takes} {replacement} with the same title.";
        return message;
    }

    private async Task<bool> IsOfGameEvent(Owner owner, uint quest) =>
        questRelations != null && (await questRelations.GetEventQuests()).Any(q => q.Quest == quest && q.Type == owner.Type && (q.Starter == null || q.Starter == owner.Entry));

    private async Task<uint?> ReplacementOf(Owner owner, uint quest, string title, bool isAccepted)
    {
        var all = isAccepted ? await database.GetAllQuestStarters() : await database.GetAllQuestEnders();
        return await database.OnlyOneWithTitle(title, (all ?? []).Where(r => r.Type == owner.Type && r.Entry == owner.Entry && r.Quest != quest).Select(r => r.Quest));
    }
}
