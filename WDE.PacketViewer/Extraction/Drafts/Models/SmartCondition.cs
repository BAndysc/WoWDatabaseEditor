using System.Text.Json;

namespace WDE.PacketViewer.Extraction.Drafts.Models;

/// <summary>What has to be true for an event of a script, on the one who causes it.</summary>
/// <param name="Type">as in the conditions table</param>
/// <param name="Value1">of the type</param>
public sealed record SmartCondition(SmartConditionType Type, long Value1)
{
    /// <summary>The player has the quest and has not done all of it.</summary>
    public static SmartCondition HasQuest(uint quest) => new(SmartConditionType.QuestTaken, quest);

    /// <summary>Drafts keep the conditions of existing scripts as they are, so all of them are json.</summary>
    public JsonElement ToJson() => DraftJson.ToElement(this);
}

/// <summary>The condition types which drafts use, the same on all cores with SmartScripts.</summary>
public enum SmartConditionType
{
    QuestTaken = 9
}
