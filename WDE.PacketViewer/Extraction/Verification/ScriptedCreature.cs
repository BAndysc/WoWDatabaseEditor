using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Where the script came from.</summary>
public enum ScriptOrigin
{
    /// <summary>There is no script.</summary>
    None,
    Draft,
    /// <summary>The document in the editor, saved or not.</summary>
    OpenDocument,
    Database
}

/// <summary>The part of the script which does something.</summary>
public enum ScriptPart
{
    /// <summary>An event of the script of the creature.</summary>
    Event,
    /// <summary>The spell list of the creature.</summary>
    SpellList
}

/// <summary>Where in the script, the index is from 0.</summary>
public readonly record struct ScriptPlace(ScriptPart Part, int Index);

/// <summary>A spell which the script casts, with the chance in percent. No How = the event tells nothing which a sniff could show,
/// e.g. it is in a phase of the fight. The target is not known when the script chooses it in a way which is not compared.</summary>
public sealed record ScriptedCast(ScriptPlace Place, int Chance, uint Spell, CombatSpell? How, bool TargetIsKnown = true);

/// <summary>One of the texts is said. No When = at another time than the beginning of a fight or a death.</summary>
public sealed record ScriptedLine(ScriptPlace Place, int Chance, CombatCast? When, IReadOnlyList<string> Texts);

/// <summary>It runs for help below the health.</summary>
public sealed record ScriptedFlight(ScriptPlace Place, int HealthPct);

/// <summary>An action repeated outside of fights. Not regular = the timer is in a phase or has a chance: only that it happens is compared.</summary>
public sealed record ScriptedAmbient(ScriptPlace Place, AmbientAction Action, bool IsRegular)
{
    public static AmbientAction Saying(IReadOnlyList<string> texts, int repeatMin, int repeatMax) => new()
    {
        Kind = AmbientKind.Lines, RepeatMin = repeatMin, RepeatMax = repeatMax,
        Line = new SceneStep { Kind = SceneStepKind.Talk, Entry = 0, Time = 0, Text = texts[0], OtherTexts = [.. texts.Skip(1)] }
    };
}

/// <summary>What the script of a creature does on its own: in fights, and again and again outside of them.</summary>
public sealed class ScriptedCreature
{
    public ScriptOrigin Origin { get; init; }
    public int Events { get; init; }
    public List<ScriptedCast> Casts { get; } = new();
    public List<ScriptedLine> Lines { get; } = new();
    public List<ScriptedFlight> Flights { get; } = new();
    public List<ScriptedAmbient> Ambient { get; } = new();
    /// <summary>What is cast by the scripts which this one starts (relays, timed lists), and the auras it has always. When is not compared.</summary>
    public HashSet<uint> CastsElsewhere { get; } = new();
    /// <summary>The emotes of the scripts which this one starts.</summary>
    public HashSet<uint> EmotesElsewhere { get; } = new();
    /// <summary>The texts of the scripts which this one starts.</summary>
    public List<string> LinesElsewhere { get; } = new();
    /// <summary>The events which do something that is not compared. They must not be replaced as a whole.</summary>
    public HashSet<int> EventsWithMore { get; } = new();
    /// <summary>The events which can't do one more thing at the same moment.</summary>
    public HashSet<int> EventsWithoutRoom { get; } = new();
    /// <summary>Neither events nor a spell list.</summary>
    public bool IsEmpty => Events == 0 && Casts.Count == 0;
    /// <summary>The script, or one which it starts, says the line of a sniff at some time.</summary>
    public bool Says(string sniffed) => Lines.SelectMany(l => l.Texts).Concat(LinesElsewhere).Any(text => SceneText.Same(text, sniffed));
    /// <summary>What the reader could not follow.</summary>
    public List<string> Notes { get; } = new();
}
