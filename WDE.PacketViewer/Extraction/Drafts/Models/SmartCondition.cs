using System.Text.Json;

namespace WDE.PacketViewer.Extraction.Drafts.Models;

/// <summary>What has to be true for an event of a script, on the one who causes it.</summary>
/// <param name="Type">as in the conditions table</param>
/// <param name="Value1">of the type</param>
public sealed record SmartCondition(SmartConditionType Type, long Value1)
{
    /// <summary>The player has the quest and has not done all of it.</summary>
    public static SmartCondition HasQuest(uint quest) => new(SmartConditionType.QuestTaken, quest);

    /// <summary>The creature with the script has the aura.</summary>
    public static SmartCondition HasAuraItself(uint spell) => new(SmartConditionType.Aura, spell) { Target = SmartConditionTarget.Script };

    public SmartConditionTarget? Target { get; init; }

    /// <summary>Drafts keep the conditions of existing scripts as they are, so all of them are json.</summary>
    public JsonElement ToJson() => DraftJson.ToElement(this);
}

/// <summary>The condition types which drafts use, the same on all cores with SmartScripts.</summary>
public enum SmartConditionType
{
    Aura = 1,
    QuestTaken = 9
}

public enum SmartConditionTarget
{
    Invoker = 0,
    /// <summary>The object with the script.</summary>
    Script = 1
}
