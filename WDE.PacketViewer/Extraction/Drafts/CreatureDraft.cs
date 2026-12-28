using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json.Serialization;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The script of a creature from sniffs: a new one, or the one which is there with corrections.</summary>
public sealed record CreatureDraft
{
    /// <summary>In a change: what comes after it was in the script until now.</summary>
    public const string Before = ". Before: ";
    /// <summary>In a change, after the old part of the script: what is wrong with it.</summary>
    public const string Because = ". Why: ";

    public required uint Entry { get; init; }
    public string? Name { get; init; }
    public required ExtractionConfidence Confidence { get; init; }
    [Description("Where the script is from which was changed. None = the script is new")]
    public required ScriptOrigin Existing { get; init; }
    [Description("The score of the script which is there, see sniff_verify_creature")]
    public int? ScoreBefore { get; init; }
    [Description("What was changed, or what the events of a new script do: events are counted from 0")]
    public required IReadOnlyList<string> Changes { get; init; }
    [Description("Whole scripts for the named tools, in this order. Empty = the script which is there has problems, but they have to be changed by hand: see the notes. Omitted with onlySummary")]
    public required IReadOnlyList<SniffScriptDraft>? Drafts { get; init; }
    [Description("The check of the draft against the sniffs it was made from: what is still wrong or missing, and what they can't prove (CantTell, Plausible, or Confirmed with a why). Look these parts up before you use the draft, the score does not count them")]
    public required CreatureVerification Verification { get; init; }
    public required IReadOnlyList<string> Notes { get; init; }
    /// <summary>The same in short: only which spells and lines.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> ShortChanges { get; init; } = [];
    /// <summary>The core never runs a script of the database for it.</summary>
    [JsonIgnore]
    public bool HasServerScript { get; init; }
    /// <summary>Some of the creatures in the sniffs.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> SniffGuids { get; init; } = [];
    [JsonIgnore]
    public IReadOnlyList<int> Packets { get; init; } = [];
}

/// <param name="Entry">of the creature</param>
/// <param name="Why">it has no draft</param>
/// <param name="Notes">what was seen, null = nothing to tell</param>
public sealed record CreatureWithoutDraft(uint Entry, string Why, IReadOnlyList<string>? Notes);

/// <param name="Creatures">the ones whose scripts can be made better, the summons of players are the last ones</param>
/// <param name="Without">the ones which were asked for and have no draft</param>
public readonly record struct CreatureDrafts(IReadOnlyList<CreatureDraft> Creatures, IReadOnlyList<CreatureWithoutDraft> Without);
