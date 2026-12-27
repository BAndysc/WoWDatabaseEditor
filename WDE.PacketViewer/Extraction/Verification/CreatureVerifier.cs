using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Compares what the script of a creature does on its own with what the creatures did in the sniffs. The fights of
/// a sniff are short and few, so what was not seen is only a mistake when it had to be seen.</summary>
public sealed partial class CreatureVerifier
{
    /// <summary>With less occasions nothing can be told.</summary>
    private const int EnoughOccasions = 3;
    /// <summary>One long fight alone is not enough: in it the creature can be unable to cast.</summary>
    private const int MaxOccasionsInFight = EnoughOccasions - 1;
    /// <summary>A creature which casts from there is always in the range.</summary>
    private const int LongRange = 30;
    /// <summary>What happens at the beginning of a fight comes in this time.</summary>
    private const int AggroMs = 2500;
    /// <summary>What a creature does when it gets an enemy is seen even in a fight which is that short.</summary>
    private const int OpeningMs = 500;
    private const int AtOnceMs = 100;
    private const int HealthTolerance = 5;
    /// <summary>One hit rarely takes so much, in percent.</summary>
    private const int MuchHealth = 20;
    private const int EnoughHealth = 2;
    /// <summary>So many casts, all at less than half of the health: hard hits don't explain that.</summary>
    private const int ManyHealth = 5;
    /// <summary>Percent points.</summary>
    private const int ChanceTolerance = 30;
    private const int Always = CombatSpell.Always;
    /// <summary>Once can be an aura which somebody removed.</summary>
    private const int EnoughOverAura = 2;
    private const int ShownPackets = 5, ShownHealth = 10, ShownTexts = 3;
    /// <summary>So many pauses are needed to call something regular.</summary>
    private const int RegularIntervals = 3;

    private readonly IDbcSpellService spells;
    private readonly CombatRecord fights;
    private readonly AmbientRecord? ambient;
    private readonly ScriptedCreature script;
    private readonly long longestFightMs;
    private readonly List<ScriptCheck> checks = new();
    private readonly List<MissingInScript> missing = new();

    private CreatureVerifier(ScriptedCreature script, CombatRecord fights, AmbientRecord? ambient, IDbcSpellService spells)
    {
        this.script = script;
        this.fights = fights;
        longestFightMs = fights.Fights.Count == 0 ? 0 : fights.Fights.Max(f => f.EndMs - f.SeenFromMs);
        this.ambient = ambient;
        this.spells = spells;
    }

    public static CreatureVerification Verify(ScriptedCreature script, CombatRecord fights, AmbientRecord? ambient, IDbcSpellService spells)
    {
        var verifier = new CreatureVerifier(script.In(fights.Modes), fights, ambient, spells);
        verifier.TellOtherDifficulties();
        verifier.TellSpellsOfOneDifficulty();
        verifier.VerifyCasts();
        verifier.VerifyLines();
        verifier.VerifyFlight();
        verifier.VerifyAmbient();
        verifier.VerifyStarted();
        verifier.VerifyOthers();
        return verifier.Result();
    }

    /// <summary>The events which can't run in the fights of the sniffs are not compared.</summary>
    private void TellOtherDifficulties()
    {
        foreach (var (index, modes) in script.EventModes)
            if (!script.EventsWhichNeverRun.ContainsKey(index))
                if (new ScriptPlace(ScriptPart.Event, index) is var place && !script.RunsIn(place, fights.Modes))
                    if (fights.Modes == DungeonModes.Outside)
                        Check(place, "the event", VerificationResult.Differs, $"It runs only in {modes.Describe()}, but the creature fights in places which are no dungeons: it never runs there");
                    else
                        Check(place, "the event", VerificationResult.CantTell, $"It runs only in {modes.Describe()}, the fights were in {fights.Modes!.Value.Describe()}");
                else if (fights.Modes == null)
                    script.Notes.Add($"Event {index} runs only in {modes.Describe()}: the difficulty of the fights is not known, check on your own that it is right");
    }

    /// <summary>In easier dungeons the creature can have another spell of the same name.</summary>
    private void TellSpellsOfOneDifficulty()
    {
        if (fights.Modes is not { } modes || modes.Overlaps(DungeonModes.Normal | DungeonModes.Outside))
            return;
        var everywhere = script.Casts.Where(c => c.Place.Part == ScriptPart.Event && !script.EventModes.ContainsKey(c.Place.Index) && fights.AllCasts.Contains(c.Spell)).ToLookup(c => c.Spell, c => c.Place.Index);
        var alone = spells.WithoutNamesake([.. everywhere.Select(c => c.Key)]);
        foreach (var cast in everywhere.Where(c => !alone.Contains(c.Key)))
            script.Notes.Add($"{spells.Named(cast.Key)} was seen only in {modes.Describe()}, but event {string.Join(", ", cast.Distinct())} casts it in all difficulties, and other spells have the same name. " +
                             "Find out which one belongs to the easier dungeon (spell_info), and limit the event when it is another one");
    }

    private const int ShownTargets = 3;

    /// <summary>What it cast, and what is neither in the script nor told somewhere else: too rare for a timer, or a part of a scene.</summary>
    private void TellOtherCasts()
    {
        var known = script.Casts.Select(c => c.Spell).Concat(script.CastsElsewhere).Concat(script.Ambient.Select(a => a.Action.Spell)).ToHashSet();
        known.UnionWith(known.SelectMany(spells.TriggeredSpells).ToList());
        known.UnionWith(missing.Select(m => m.Spell).OfType<uint>());
        known.UnionWith(checks.Select(c => c.RightSpell).OfType<uint>());
        known.UnionWith(fights.DeathSpells.Select(d => d.Spell));
        known.UnionWith(fights.FollowingSpells.Keys);
        known.UnionWith(fights.Reactions.Keys);
        if (ambient != null)
            known.UnionWith(ambient.Answers.Keys);
        known.UnionWith(fights.FarewellSpells);
        known.UnionWith(fights.SpawnSpells.Keys);
        known.UnionWith(fights.UnknownSpells);
        var others = fights.AllCasts.Spells.Where(s => !known.Contains(s)).Select(s => (Spell: s, Packets: fights.AllCasts.Of(s)!)).OrderBy(c => c.Packets[0]).ToList();
        if (others.Count > 0)
            script.Notes.Add($"Also cast, but not in the script: {string.Join(", ", others.Take(ShownCasts).Select(c => $"{spells.Named(c.Spell)} {c.Packets.Count} times (packet {c.Packets[0]})"))}" +
                             $"{(others.Count > ShownCasts ? $" and {others.Count - ShownCasts} more" : "")}. Rather a part of a scene, or an answer to something, than a timer: see sniff_events");
    }

    private const int ShownCasts = 6;

    private CreatureVerification Result()
    {
        TellOtherCasts();
        if (fights.SurrenderNote is { } surrender)
            script.Notes.Add(surrender);
        var confirmed = checks.Count(c => c.Result == VerificationResult.Confirmed);
        var notCompared = checks.Count(c => c.Result == VerificationResult.CantTell);
        var compared = checks.Count - notCompared + missing.Count;
        if (compared > 0 && notCompared >= compared)
            script.Notes.Add($"Only {compared} things could be compared, {notCompared} not (CantTell, each tells why): the score is only about the compared ones");
        return new CreatureVerification
        {
            Confirmed = confirmed, NotCompared = notCompared,
            Origin = script.Origin, Events = script.Events, Fights = fights.Fights.Count, Deaths = fights.Deaths, Score = compared == 0 ? null : confirmed * 100 / compared,
            Checks = checks.OrderBy(c => c.Place.Part).ThenBy(c => c.Place.Index).ToList(), Missing = missing, Notes = script.Notes.Concat(fights.LineNotes).Distinct().ToList()
        };
    }

    private void Check(ScriptPlace place, string what, VerificationResult result, string? why = null, SeenTimes? seen = null, IEnumerable<int>? packets = null, ScriptFaults faults = ScriptFaults.Moment, uint? rightSpell = null)
    {
        // (all of the event is told once)
        if (place.Part != ScriptPart.Event || !script.EventsWhichNeverRun.ContainsKey(place.Index))
            checks.Add(new ScriptCheck { Place = place, What = what, Result = result, Why = why, Seen = seen, Packets = Shown(packets), Faults = result == VerificationResult.Differs ? faults : ScriptFaults.None, RightSpell = rightSpell });
    }

    private static IReadOnlyList<int>? Shown(IEnumerable<int>? packets) => packets?.Take(ShownPackets).ToList() is { Count: > 0 } some ? some : null;

    private static SeenTimes TimesOf(CombatObservation seen) => new()
    {
        Aims = seen.OnVictim + seen.OnOtherEnemy > 0 ? new SeenAims(seen.OnVictim, seen.OnVictimOfSeveral, seen.OnOtherEnemy) : null,
        Count = seen.OnSelf + seen.OnOthers, First = TimeRange.Of(seen.First), Repeat = TimeRange.Of(seen.Repeat), FirstCount = seen.First.Count, RepeatCount = seen.Repeat.Count,
        HealthPct = seen.Health.Count > 0 ? seen.Health.Take(ShownHealth).Select(h => (int)MathF.Round(h)).ToList() : null
    };

    /// <summary>The scripts which it starts: only whether the sniff has something of them.</summary>
    private void VerifyStarted()
    {
        foreach (var (place, started) in script.Started)
        {
            if (started.IsEmpty)
                continue;
            var (seen, unseen, packets) = (new List<string>(), new List<string>(), new List<int>());
            foreach (var spell in started.Casts)
                if (fights.AllCasts.TryGet(spell, out var casts))
                {
                    seen.Add(spells.Named(spell));
                    packets.AddRange(casts);
                }
                else
                    unseen.Add(spells.Named(spell));
            foreach (var emote in started.Emotes)
                (ambient?.Actions.Any(a => a.Key.Kind == AmbientKind.Emotes && a.Value.Emotes.ContainsKey(emote)) == true ? seen : unseen).Add($"emote {emote}");
            foreach (var text in started.Lines)
                (fights.Said.Keys.Any(said => SceneText.Same(text, said)) ? seen : unseen).Add($"'{text}'");
            Check(place, "starts other scripts", seen.Count > 0 ? VerificationResult.Confirmed : VerificationResult.CantTell,
                (seen.Count > 0 ? $"Seen: {string.Join(", ", seen)}. " : "") + (unseen.Count > 0 ? $"Not seen: {string.Join(", ", unseen)}. " : "") + "The times are not compared, see sniff_verify_scene", packets: packets);
        }
    }

    private void VerifyOthers()
    {
        foreach (var (index, why) in script.EventsWhichNeverRun)
            checks.Add(new ScriptCheck
            {
                Place = new ScriptPlace(ScriptPart.Event, index), What = "the event", Result = VerificationResult.Differs, Faults = ScriptFaults.Moment, Why = why.Describe()
            });
        foreach (var others in script.Others.GroupBy(o => o.Place))
        {
            foreach (var other in others)
                if (other.EndsFightAfterMs is { } end && fights.Fights.Count(f => f.StartMs is { } start && TimerComparison.IsOver(f.EndMs - start, end)) is > 0 and var longer)
                    Check(other.Place, other.Name, VerificationResult.Differs, $"It would end every fight {(end < AtOnceMs ? "at once" : $"after {end / 1000f:0.#} s")}, but {longer} of {fights.Fights.Count} went on");
            if (others.Where(o => o.EndsFightAfterMs == null).Select(o => o.Name).Distinct().ToList() is { Count: > 0 } names)
                Check(others.Key, $"does {string.Join(", ", names)}", VerificationResult.CantTell, "Such actions are not compared");
        }
    }
}
