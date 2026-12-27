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

    /// <summary>Cast in the moment the creature dies, the times say nothing.</summary>
    public bool IsOnDeath { get; init; }

    public bool IsOnAggro => !IsOnDeath && FirstMax <= 1000 && RepeatMax == 0;
    public bool IsTimed => !IsOnDeath && !IsOnAggro;
}

/// <summary>Something a creature repeats outside of combat. Times in milliseconds.</summary>
public sealed class AmbientAction
{
    /// <summary>0 = one of the emotes.</summary>
    public required uint Spell { get; init; }
    /// <summary>The most frequent first.</summary>
    public required IReadOnlyList<uint> Emotes { get; init; }
    /// <summary>null = the spell is cast on itself.</summary>
    public required uint? TargetEntry { get; init; }
    public required int RepeatMin { get; init; }
    public required int RepeatMax { get; init; }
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
    /// <summary>The guid of the creature in the sniff, null = one of the entry.</summary>
    public string? Actor { get; init; }
    /// <summary>1, 2... tells the actors of one entry apart.</summary>
    public int Number { get; set; } = 1;
    /// <summary>The spawn of the actor in the database, only when several actors have the entry.</summary>
    public uint? SpawnGuid { get; set; }
    /// <summary>Milliseconds from the start of the scene.</summary>
    public required long Time { get; init; }
    /// <summary>The spell, the sound, the emote (of a line too: 0 = none).</summary>
    public uint Id { get; init; }
    public string? Text { get; init; }
    /// <summary>The sound which is a part of the line, 0 = none.</summary>
    public uint Voice { get; init; }
    public int? ChatType { get; init; }
    public int? Language { get; init; }
    /// <summary>What was said instead of the text in other plays: a random one is said.</summary>
    public List<string>? OtherTexts { get; set; }
    public float[]? Position { get; init; }
    /// <summary>The facing after a move.</summary>
    public float? Orientation { get; init; }
    /// <summary>A move faster than a walk.</summary>
    public bool Runs { get; init; }
    public bool TargetsSelf { get; init; }
    public uint? TargetEntry { get; init; }
    public bool TargetsPlayer { get; init; }
}

/// <summary>How often the scene is played, in milliseconds between the starts.</summary>
public sealed record SceneRepeat(int Min, int Max);

/// <summary>Writes a draft in the script system of the core. The result is the input of its MCP update tool.</summary>
[NonUniqueProvider]
public interface ISniffScriptDraftWriter
{
    SniffScriptDraft Combat(uint entry, IReadOnlyList<CombatSpell> spells);

    SniffScriptDraft Ambient(uint entry, IReadOnlyList<AmbientAction> actions);

    /// <summary>What the actors do, with the pauses between the steps. A scene which repeats is started by a timer, else the
    /// trigger is the one seen in the sniff, or left to the author. What is missing in the draft is added to the notes.</summary>
    Task<IReadOnlyList<SniffScriptDraft>> Scene(uint mainEntry, IReadOnlyList<SceneStep> steps, SceneRepeat? repeat, SceneTrigger? trigger, List<string> notes);
}
