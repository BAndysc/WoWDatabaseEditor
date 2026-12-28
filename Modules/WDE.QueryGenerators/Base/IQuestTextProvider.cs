using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

public enum QuestTextKind
{
    /// <summary>The window in which the quest is offered: only its emotes, the texts are in the template.</summary>
    Details,
    /// <summary>The window in which the reward is taken.</summary>
    OfferReward
}

/// <param name="Emote">which the quest giver plays with the text</param>
/// <param name="DelayMs">from the one before</param>
public readonly record struct QuestTextEmote(int Emote, uint DelayMs);

/// <summary>Text: null in the details. There are up to 4 emotes.</summary>
public sealed record QuestTextRow(string? Text, IReadOnlyList<QuestTextEmote> Emotes)
{
    /// <summary>The build of the client it was seen with, 0 = unknown.</summary>
    public long Build { get; init; }
}

/// <summary>What a quest giver does and says in the windows of a quest.</summary>
[NonUniqueProvider]
public interface IQuestTextProvider
{
    /// <summary>Null = there is no row.</summary>
    Task<QuestTextRow?> Get(QuestTextKind kind, uint quest);
    /// <summary>Writes only what is given: a text or emotes of null stay as they are.</summary>
    IQuery Update(QuestTextKind kind, uint quest, string? text, IReadOnlyList<QuestTextEmote>? emotes, bool isNew, string? comment);
}
