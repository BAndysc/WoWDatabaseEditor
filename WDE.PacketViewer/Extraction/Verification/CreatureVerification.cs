using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Serialization;

namespace WDE.PacketViewer.Extraction.Verification;

public enum VerificationResult
{
    /// <summary>The sniff shows the same.</summary>
    Confirmed,
    /// <summary>Nothing in the sniff is against it, but it shows too little to tell that it is right.</summary>
    Plausible,
    /// <summary>The sniff shows it in another way.</summary>
    Differs,
    /// <summary>It had to happen in the sniff, but did not.</summary>
    NotSeen,
    /// <summary>The sniff has no occasion in which it would happen.</summary>
    CantTell
}

/// <summary>The parts of an event which can be wrong. The others can stay when it is corrected.</summary>
[Flags]
public enum ScriptFaults
{
    None = 0,
    /// <summary>When it happens: the kind of the event, the health, the range.</summary>
    Moment = 0x1,
    FirstTime = 0x2,
    Repeat = 0x4,
    Chance = 0x8,
    Target = 0x10,
    CastFlags = 0x20,
    /// <summary>What it does.</summary>
    Action = 0x40,
    /// <summary>The creature does it at a bit more health than the event waits for.</summary>
    Health = 0x80,
    /// <summary>It waits for a phase, and nothing sets one.</summary>
    Phase = 0x100
}

public sealed record SeenTimes
{
    public required int Count { get; init; }
    [Description("From the beginning of the fight to the first time, in ms")]
    public SeenRange? First { get; init; }
    [Description("Between two times, in ms")]
    public SeenRange? Repeat { get; init; }
    /// <summary>How many first times and pauses there are.</summary>
    [JsonIgnore]
    public int FirstCount { get; init; }
    [JsonIgnore]
    public int RepeatCount { get; init; }
    /// <summary>In percent, 0 = not known.</summary>
    [JsonIgnore]
    public float HighestHealth { get; init; }
    [Description("The health of the creature then, in percent")]
    public IReadOnlyList<int>? HealthPct { get; init; }
    [Description("On whom it was cast: the victim is the one which the creature hit with its weapon then. Omitted = not known")]
    public SeenAims? Aims { get; init; }
}

/// <param name="OnVictim">as a script does with the target "victim"</param>
/// <param name="OnVictimOfSeveral">the ones of them when others fought with the creature, too</param>
/// <param name="OnSomebodyElse">as a script does with a random target</param>
public sealed record SeenAims(int OnVictim, int OnVictimOfSeveral, int OnSomebodyElse);

public sealed record ScriptCheck
{
    [Description("Which line of the script: Event = events[index] of the script tool, SpellList = the position in the spell list of the creature")]
    public required ScriptPlace Place { get; init; }
    public required string What { get; init; }
    public required VerificationResult Result { get; init; }
    public string? Why { get; init; }
    public SeenTimes? Seen { get; init; }
    [Description("Some packets with it, for sniff_events or packet_list")]
    public IReadOnlyList<int>? Packets { get; init; }
    /// <summary>Another spell with the same name was cast. When nothing differs the one of the script stands for it.</summary>
    [JsonIgnore]
    public uint? RightSpell { get; init; }
    /// <summary>What the sniff has something against, None = nothing.</summary>
    [JsonIgnore]
    public ScriptFaults Faults { get; init; }
    [JsonIgnore]
    public bool HasReservation => Result == VerificationResult.Confirmed && Why != null;
}

/// <summary>The sniff shows it, the script does not do it.</summary>
public sealed record MissingInScript
{
    public required string What { get; init; }
    public uint? Spell { get; init; }
    public string? Text { get; init; }
    public SeenTimes? Seen { get; init; }
    public IReadOnlyList<int>? Packets { get; init; }
    [Description("The scripts of these spawns do it: it is not missing when the creature was one of them (see its place)")]
    public IReadOnlyList<uint>? InScriptsOfSpawns { get; init; }
    /// <summary>All the lines which it says again and again outside of fights.</summary>
    [JsonIgnore]
    public bool IsOfLines { get; init; }
}

public sealed record CreatureVerification
{
    [Description("Where the script is from. None = there is no script")]
    public required ScriptOrigin Origin { get; init; }
    public required int Events { get; init; }
    public required int Fights { get; init; }
    public required int Deaths { get; init; }
    [Description("How much of what could be compared is Confirmed or Plausible, in percent. Omitted = nothing could be compared")]
    public required int? Score { get; init; }
    [Description("How many things the sniff confirms")]
    public required int Confirmed { get; init; }
    [Description("How many things were seen only once or twice, or not when the script does them (see why in the checks): with many of them a high score tells little")]
    public required int Plausible { get; init; }
    [Description("How many of the confirmed ones have a reservation, e.g. too few pauses to know the times (see why in the checks): with many of them a high score tells little")]
    public required int WithReservation { get; init; }
    [Description("How many things of the script were not compared, nobody knows if they are right (CantTell): a high score says nothing about them, look them up with sniff_events")]
    public required int NotCompared { get; init; }
    public required IReadOnlyList<ScriptCheck> Checks { get; init; }
    [Description("What the creature did in the sniff and the script does not do")]
    public required IReadOnlyList<MissingInScript> Missing { get; init; }
    public required IReadOnlyList<string> Notes { get; init; }

    private const int Perfect = 100;

    [JsonIgnore]
    public bool HasProblems => Score is < Perfect;

    /// <summary>What is wrong, what nobody knows, and what is right with a reservation.</summary>
    public CreatureVerification OnlyDoubts() => this with { Checks = [.. Checks.Where(c => c.Result != VerificationResult.Confirmed || c.HasReservation)] };

    /// <summary>What a draft does otherwise than the sniffs it was made from, e.g. because only one cast was seen and the rest of the timer is a guess.</summary>
    /// <param name="places">which were drafted, null = all of them</param>
    public IEnumerable<string> Contradictions(IReadOnlySet<ScriptPlace>? places) => Checks.Where(c => c.Result == VerificationResult.Differs && places?.Contains(c.Place) != false)
        .Select(c => $"The sniff itself speaks against a part of the draft, change it or leave it out: {c.What}. {c.Why}");

    /// <summary>For an overview of many creatures.</summary>
    public CreatureVerification OnlyProblems() => this with { Checks = [.. Checks.Where(c => c.Result is VerificationResult.Differs or VerificationResult.NotSeen)] };
}
