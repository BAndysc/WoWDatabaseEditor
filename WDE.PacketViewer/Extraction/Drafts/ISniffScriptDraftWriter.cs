using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Module.Attributes;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A spell a creature casts in combat. Times in milliseconds.</summary>
public sealed class CombatSpell
{
    public required uint Spell { get; init; }
    public required bool OnSelf { get; init; }
    public required int FirstMin { get; init; }
    public required int FirstMax { get; init; }
    /// <summary>0 = it was not seen twice in one fight.</summary>
    public required int RepeatMin { get; init; }
    public required int RepeatMax { get; init; }

    public bool IsOnAggro => FirstMax <= 1000 && RepeatMax == 0;
}

public enum SceneStepKind
{
    Talk,
    Emote,
    Sound,
    Cast,
    Move,
    Jump,
    Despawn
}

public sealed class SceneStep
{
    public required SceneStepKind Kind { get; init; }
    public required uint Entry { get; init; }
    /// <summary>Milliseconds from the start of the scene.</summary>
    public required long Time { get; init; }
    public uint Id { get; init; }
    public string? Text { get; init; }
    public float[]? Position { get; init; }
    public bool TargetsSelf { get; init; }
    public uint? TargetEntry { get; init; }
    public bool TargetsPlayer { get; init; }
}

/// <summary>Writes a draft in the script system of the core. The result is the input of its MCP update tool.</summary>
[NonUniqueProvider]
public interface ISniffScriptDraftWriter
{
    SniffScriptDraft Combat(uint entry, IReadOnlyList<CombatSpell> spells);

    /// <summary>What the actors do, with the pauses between the steps. The trigger is left to the author. What is missing
    /// in the draft is added to the notes.</summary>
    Task<IReadOnlyList<SniffScriptDraft>> Scene(uint mainEntry, IReadOnlyList<SceneStep> steps, List<string> notes);
}
