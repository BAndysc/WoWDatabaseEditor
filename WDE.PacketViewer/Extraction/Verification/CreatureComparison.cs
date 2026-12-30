using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>The script of a creature, what the creatures did in the sniffs, and the differences which were found so far.</summary>
internal sealed class CreatureComparison(ScriptedCreature script, CombatRecord fights, AmbientRecord? ambient, IDbcSpellService spells, EmoteNames emotes)
{
    private const int ShownPackets = 5;

    private readonly List<ScriptCheck> checks = new();
    private readonly List<MissingInScript> missing = new();

    public ScriptedCreature Script { get; } = script;
    public CombatRecord Fights { get; } = fights;
    public AmbientRecord? Ambient { get; } = ambient;
    public IDbcSpellService Spells { get; } = spells;
    public EmoteNames Emotes { get; } = emotes;
    /// <summary>A sniff is of a later expansion than the core: creatures can have got other spells in between.</summary>
    public bool HasNewerClient { get; init; }

    /// <summary>Another spell with the same name was seen, but the one of the script can be the right one of the time of the core.</summary>
    public bool CanBeOfItsTime(uint spell) => HasNewerClient && Spells.Exists(spell);

    public static string OtherOfNewerClient(string seen) =>
        $"Never cast, but {seen} with the same name was. The client of the sniff is newer than the core, and later expansions gave creatures other spells: compare both (damage, level) before you replace it";

    public IReadOnlyList<ScriptCheck> Checks => checks;
    public IReadOnlyList<MissingInScript> Missing => missing;

    /// <summary>A part of the script, to tell the result of its comparison.</summary>
    public CheckedPart Part(ScriptPlace place, string what) => new(this, place, what);

    public void Add(ScriptCheck check, IEnumerable<int>? packets)
    {
        if (check is { Result: VerificationResult.NotSeen, Place.Part: ScriptPart.Event } && Script.ConditionalEvents.Contains(check.Place.Index))
            check = check with { Result = VerificationResult.CantTell, Why = $"{check.Why}. But the event has conditions, they can have been false" };
        if (check is { Result: VerificationResult.NotSeen, Place.Part: ScriptPart.Event } or { Result: VerificationResult.Differs, Faults: ScriptFaults.Chance, Place.Part: ScriptPart.Event }
            && Script.SummonEvents.Contains(check.Place.Index))
            check = check with { Result = VerificationResult.CantTell, Why = $"{check.Why}. But the event is only for summoned creatures, and all spawns are counted: see which of them were summoned" };
        // (all of the event is told once)
        if (check.Place.Part != ScriptPart.Event || !Script.EventsWhichNeverRun.ContainsKey(check.Place.Index))
            checks.Add(check with { Packets = Shown(packets) });
    }

    public void AddNeverRun(int eventIndex, DeadEventReason reason) => checks.Add(new ScriptCheck
    {
        Place = new ScriptPlace(ScriptPart.Event, eventIndex), What = "the event",
        Result = VerificationResult.Differs, Faults = reason == DeadEventReason.NoPhases ? ScriptFaults.Moment | ScriptFaults.Phase : ScriptFaults.Moment, Why = reason.Describe(),
        Seen = Script.Casts.Where(c => c.Place == new ScriptPlace(ScriptPart.Event, eventIndex)).Select(c => Fights.Spells.GetValueOrDefault(c.Spell)).FirstOrDefault(s => s != null) is { } seen
            ? CastVerifier.TimesOf(seen) : null
    });

    public void AddMissing(MissingInScript what, IEnumerable<int>? packets = null) => missing.Add(what with { Packets = Shown(packets) });

    public void AddNote(string note) => Script.Notes.Add(note);

    private static IReadOnlyList<int>? Shown(IEnumerable<int>? packets) => packets?.Take(ShownPackets).ToList() is { Count: > 0 } some ? some : null;
}

/// <summary>One thing which the script does. One of the methods tells how it compares with the sniff.</summary>
internal readonly record struct CheckedPart(CreatureComparison Comparison, ScriptPlace Place, string What)
{
    public void Confirm(string? why = null, IEnumerable<int>? packets = null, SeenTimes? seen = null) =>
        Add(VerificationResult.Confirmed, why, packets, seen);

    /// <summary>Nothing is against it, but too little was seen.</summary>
    public void Plausible(string why, IEnumerable<int>? packets = null, SeenTimes? seen = null) =>
        Add(VerificationResult.Plausible, why, packets, seen);

    public void CantTell(string why, IEnumerable<int>? packets = null, SeenTimes? seen = null) =>
        Add(VerificationResult.CantTell, why, packets, seen);

    /// <summary>Another spell was seen, but the one of the script can stay.</summary>
    public void StandsFor(uint seenSpell, string why, IEnumerable<int>? packets = null) => Add(VerificationResult.CantTell, why, packets, null, rightSpell: seenSpell);

    public void NotSeen(string why, IEnumerable<int>? packets = null) => Add(VerificationResult.NotSeen, why, packets, null);

    /// <summary>The faults are what of the script is wrong, the right spell is the one which belongs to it instead.</summary>
    public void Differ(string why, IEnumerable<int>? packets = null, SeenTimes? seen = null, ScriptFaults faults = ScriptFaults.Moment, uint? rightSpell = null) =>
        Add(VerificationResult.Differs, why, packets, seen, faults, rightSpell);

    /// <summary>It was not seen: whether it had to be depends on its chance and the occasions.</summary>
    /// <param name="chance">percent</param>
    /// <param name="occasions">how many times it could have come</param>
    /// <param name="whatOccasions">what they are, e.g. "deaths"</param>
    public void Unseen(int chance, int occasions, string whatOccasions)
    {
        // as often as it would be seen three times
        if (occasions * chance >= VerificationLimits.EnoughOccasions * CombatSpell.Always)
            NotSeen($"Never seen in {occasions} {whatOccasions}");
        else
            CantTell(occasions == 0 ? $"Not seen, there were no {whatOccasions}" : $"Not seen, there were only {occasions} {whatOccasions}");
    }

    private void Add(VerificationResult result, string? why, IEnumerable<int>? packets, SeenTimes? seen, ScriptFaults faults = ScriptFaults.None, uint? rightSpell = null) =>
        Comparison.Add(new ScriptCheck { Place = Place, What = What, Result = result, Why = why, Seen = seen, Faults = faults, RightSpell = rightSpell }, packets);
}
