using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Compares what the script of a creature does on its own with what the creatures did in the sniffs. The fights of
/// a sniff are short and few, so what was not seen is only a mistake when it had to be seen.</summary>
public sealed class CreatureVerifier
{
    /// <summary>With less occasions nothing can be told.</summary>
    private const int EnoughOccasions = 3;
    /// <summary>One long fight alone is not enough: in it the creature can be unable to cast.</summary>
    private const int MaxOccasionsInFight = EnoughOccasions - 1;
    /// <summary>A creature which casts from there is always in the range.</summary>
    private const int LongRange = 30;
    /// <summary>What happens at the beginning of a fight comes in this time.</summary>
    private const int AggroMs = 2500;
    private const int AtOnceMs = 100;
    private const int HealthTolerance = 5;
    /// <summary>One hit rarely takes so much, in percent.</summary>
    private const int MuchHealth = 20;
    private const int EnoughHealth = 2;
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
        known.UnionWith(fights.SpawnSpells);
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

    // ---- spells of fights --------------------------------------------------------------------------------

    private void VerifyCasts()
    {
        foreach (var casts in script.Casts.GroupBy(c => c.Spell).Select(c => c.ToList()))
            for (int i = 0; i < casts.Count; ++i)
                if (TwinOf(casts, i) is { } twin)
                    VerifyTwin(casts[i], twin);
                else
                    VerifyCast(casts[i], casts.Count == 1);

        var scripted = script.Casts.Select(c => c.Spell).Concat(script.CastsElsewhere).Concat(script.Ambient.Where(a => a.AlsoInFights).Select(a => a.Action.Spell)).ToHashSet();
        // a spell which a scripted one casts
        scripted.UnionWith(scripted.SelectMany(spells.TriggeredSpells).ToList());
        foreach (var (spell, seen) in fights.Spells)
            if (!scripted.Contains(spell))
                missing.Add(new MissingInScript { What = $"casts {spells.Named(spell)} in fights", Spell = spell, Seen = TimesOf(seen), Packets = Shown(fights.PacketsOf(spell)) });
        foreach (var death in fights.DeathSpells.Because(DeathSpellReason.KillsCreature))
            if (scripted.Contains(death.Spell))
                continue;
            else if (spells.IsSuicide(death.Spell))
                missing.Add(new MissingInScript { What = $"casts {spells.Named(death.Spell)}, which kills it", Spell = death.Spell, Packets = Shown(death.Packets) });
            else
                script.Notes.Add($"Not in the script: {spells.Named(death.Spell)} came with {death.Deaths} of {fights.Deaths} deaths (packet {death.Packets[0]}). The spell itself kills nobody, so it belongs to the event which does");
        foreach (var death in fights.UsualSpellsOfMany.Where(d => !scripted.Contains(d.Spell)))
            script.Notes.Add($"{spells.Named(death.Spell)} came with {death.Deaths} of {fights.Deaths} deaths, and the script lacks it. Other creatures cast it in their death, too: look if their scripts do it");
        foreach (var death in fights.DeathSpells.Because(DeathSpellReason.Death))
            if (!scripted.Contains(death.Spell))
                missing.Add(new MissingInScript { What = $"casts {spells.Named(death.Spell)} when it dies", Spell = death.Spell, Packets = Shown(death.Packets) });
    }

    /// <param name="casts">of one spell</param>
    /// <param name="index">of the cast</param>
    /// <returns>an earlier event which always does the same. null = there is none, or the sniff has the spell in pairs</returns>
    private ScriptedCast? TwinOf(List<ScriptedCast> casts, int index)
    {
        var cast = casts[index];
        return cast.How is not { Cast: not CombatCast.Death } || fights.Spells.TryGetValue(cast.Spell, out var seen) && seen.IsTwice ? null
            : casts.Take(index).FirstOrDefault(c => c.How == cast.How && c.Chance == cast.Chance && script.AlwaysRunTogether(c.Place, cast.Place));
    }

    private void VerifyTwin(ScriptedCast cast, ScriptedCast twin)
    {
        var what = $"{Describe(cast)} {spells.Named(cast.Spell)}";
        var same = $"{twin.Place.Part} {twin.Place.Index} does the same";
        if (fights.Spells.TryGetValue(cast.Spell, out var seen) && seen.Twice > 0)
            Check(cast.Place, what, VerificationResult.CantTell, $"{same}. It was cast twice in one moment, but only {seen.Twice} of {seen.OnSelf + seen.OnOthers} times", packets: fights.PacketsOf(cast.Spell));
        else
            Check(cast.Place, what, VerificationResult.Differs, $"{same}, so it would be cast twice");
    }

    private void VerifyCast(ScriptedCast cast, bool isOnlyOne)
    {
        var what = $"{Describe(cast)} {spells.Named(cast.Spell)}";
        if (spells.SpellCount > 0 && !spells.Exists(cast.Spell))
        {
            // (such a spell can be known to the server only)
            if (fights.Auras.Contains(cast.Spell) || fights.AllCasts.Contains(cast.Spell))
                Check(cast.Place, what, VerificationResult.CantTell, $"The client data has no such spell, but the sniff has {(fights.AllCasts.Contains(cast.Spell) ? "its cast" : "its aura on the creature")}", packets: fights.AllCasts.Of(cast.Spell));
            else
                Check(cast.Place, what, VerificationResult.Differs, "The client data has no such spell: the number is wrong, or only the server knows it");
            return;
        }
        if (cast.How is { Cast: CombatCast.Range } && spells.GetSpellRange(cast.Spell) is { Max: > 0 } reach && (cast.How.RangeMin >= reach.Max || cast.How.RangeMax <= reach.Min))
        {
            Check(cast.Place, what, VerificationResult.Differs, $"The spell reaches from {reach.Min:0.#} to {reach.Max:0.#} yd: it would always fail", packets: fights.AllCasts.Of(cast.Spell));
            return;
        }
        if (cast.How is { Cast: CombatCast.Death })
        {
            VerifyDeathCast(cast, what);
            return;
        }
        if (cast.Answers is { } answers && ReactionOf(cast.Spell) is { } known)
        {
            if (answers.Hit != known.To && ambient?.WasHitBy(answers.Hit) == true)
            {
                Check(cast.Place, what, VerificationResult.CantTell, $"{spells.Named(answers.Hit)} hit it, but the cast came {known.After} after {spells.Named(known.To)} ({known.Count} times): find out with sniff_events which one it is", packets: fights.AllCasts.Of(cast.Spell));
                return;
            }
            var problem = WrongAnswer(answers, known);
            Check(cast.Place, what, problem == null ? VerificationResult.Confirmed : VerificationResult.Differs, problem, new SeenTimes { Count = known.Count, First = known.After }, fights.AllCasts.Of(cast.Spell));
            return;
        }
        if (!fights.Spells.TryGetValue(cast.Spell, out var seen))
        {
            if (fights.DeathSpellOf(cast.Spell, DeathSpellReason.Death) is { } death)
                Check(cast.Place, what, VerificationResult.Differs, "It was cast only in the moment of the death", packets: death.Packets);
            else if (fights.DeathSpellOf(cast.Spell, DeathSpellReason.Unclear) is { } unclear)
                Check(cast.Place, what, VerificationResult.CantTell, "It was cast only in the moment of a death, too few times to tell why", packets: unclear.Packets);
            else if (cast.How == null && fights.AllCasts.TryGet(cast.Spell, out var casts))
                Check(cast.Place, what, VerificationResult.Confirmed, packets: casts);
            else if (fights.DeathSpellOf(cast.Spell, DeathSpellReason.KillsCreature) is { } killing)
                Check(cast.Place, what, cast.How == null ? VerificationResult.Confirmed : VerificationResult.Differs, cast.How == null ? null : "It was cast only when it killed the creature", packets: killing.Packets);
            else if (fights.FarewellSpells.Contains(cast.Spell))
                Check(cast.Place, what, VerificationResult.Differs, "It was cast only right before the creature despawned or died", packets: fights.PacketsOf(cast.Spell));
            else if (fights.Reactions.TryGetValue(cast.Spell, out var reaction))
                Check(cast.Place, what, VerificationResult.Differs, $"It always came {reaction.After} after {spells.Named(reaction.To)} of {reaction.Caster} hit it ({reaction.Count} times): an event of that hit casts it", packets: fights.PacketsOf(cast.Spell));
            else if (fights.SpawnSpells.Contains(cast.Spell))
                Check(cast.Place, what, VerificationResult.Differs, "It was cast only when the creature spawned", packets: fights.PacketsOf(cast.Spell));
            else if (fights.SpellsOfAnyTime.Contains(cast.Spell) && fights.AllCasts.TryGet(cast.Spell, out var ofAnyTime))
                Check(cast.Place, what, VerificationResult.CantTell, "It was cast outside of fights as often as in them, so rather something else makes it cast", packets: ofAnyTime);
            else if (!fights.AllCasts.Contains(cast.Spell) && SameNamed(cast.Spell) is { } other)
            {
                // (the right spell can be for somebody else, too)
                var wrongTarget = spells.SpellCount > 0 && fights.Spells.TryGetValue(other, out var seenOther) ? WrongTarget(cast, seenOther) : null;
                Check(cast.Place, what, VerificationResult.Differs, $"Never cast, but another spell with this name was: {other}{(wrongTarget != null ? $". {wrongTarget}" : "")}", packets: fights.PacketsOf(other),
                    faults: ScriptFaults.Moment | ScriptFaults.Action | (wrongTarget != null ? ScriptFaults.Target : ScriptFaults.None), rightSpell: other);
            }
            else if (fights.CastByPlayer.Contains(cast.Spell))
                Check(cast.Place, what, VerificationResult.CantTell, "Cast by the player who controls the creature");
            else if (cast.How != null && fights.FollowingSpells.TryGetValue(cast.Spell, out var first))
                Check(cast.Place, what, VerificationResult.CantTell, $"It always comes at once after {spells.Named(first)}: that spell casts it, or both belong to one event");
            else if (cast.How is { Target: CombatTarget.RandomEnemyButVictim })
                Check(cast.Place, what, VerificationResult.CantTell, "Not seen, but it needs a second enemy, and nothing tells if there was one");
            else if (cast.How != null && VerifyEffect(cast.Place, what, cast.Spell))
                return;
            else if (Occasions(cast) is var occasions and >= EnoughOccasions && cast.Chance == Always)
                Check(cast.Place, what, VerificationResult.NotSeen, $"It had to be cast at least {occasions} times in {fights.Fights.Count(f => Occasions(cast, f) > 0)} fights, but never was");
            else
                Check(cast.Place, what, VerificationResult.CantTell, WhyUnseen(cast, Occasions(cast)) +
                    (fights.AllCasts.Contains(cast.Spell) ? ". It was cast outside of fights" : ""));
            return;
        }

        if (!isOnlyOne && cast.How is { Cast: CombatCast.LowHealth } low && seen.Health.Count > 0 && seen.Health.Min() > low.HealthPct + HealthTolerance)
        {
            Check(cast.Place, what, VerificationResult.CantTell, $"It was never cast below {seen.Health.Min():0}% health: the casts belong to the other events with the spell", packets: fights.PacketsOf(cast.Spell));
            return;
        }

        List<CastProblem> problems = cast.InPhase is { } inPhase ? [.. TargetProblems(cast with { How = inPhase }, seen), .. TooFastInPhase(inPhase, seen, isOnlyOne)]
            : [.. TargetProblems(cast, seen), .. TimeProblems(cast, seen, isOnlyOne)];
        if (!isOnlyOne && WhyTooMany(cast) is { } tooMany)
            problems.Add(new CastProblem(ScriptFaults.Moment, tooMany));
        if (problems.Count == 0 && cast is { Chance: Always, How: { RepeatMax: > 0 } timer } && seen.Repeat.Count == 0 && TimerComparison.IsOver(seen.LongestWithout, timer.RepeatMax))
        {
            Check(cast.Place, what, VerificationResult.CantTell, $"{(seen.First.Count > 0 ? "The first cast is right" : "The beginnings of the fights with the cast were not seen")}, but the next one had to come after {timer.RepeatMax / 1000f:0.#} s, and a fight went on for {seen.LongestWithout / 1000f:0.#} s without it: rather the repeat time is longer",
                TimesOf(seen), fights.PacketsOf(cast.Spell));
            return;
        }
        if (problems.Count == 0 && isOnlyOne && WhyLate(cast, seen) is { } late)
        {
            Check(cast.Place, what, VerificationResult.CantTell, late, TimesOf(seen), fights.PacketsOf(cast.Spell));
            return;
        }
        if (problems.Count == 0 && cast is { Chance: Always, How: { RepeatMax: > 0 } endless } && seen.Stops(endless.RepeatMax))
        {
            Check(cast.Place, what, VerificationResult.Confirmed, $"But it stopped: a fight went on for {seen.LongestWithout / 1000f:0.#} s after its last cast. Rather it belongs to a phase of the fight, or to a condition", TimesOf(seen), fights.PacketsOf(cast.Spell));
            return;
        }
        if (problems.Count == 0 && cast is { Chance: Always, InPhase: null, How.Cast: CombatCast.Timed } && seen.First.Count == 0 && seen.Repeat.Count == 0)
        {
            Check(cast.Place, what, VerificationResult.CantTell, "It was cast in fights, but no fight showed how long after its beginning, or two casts: the times are not compared", TimesOf(seen), fights.PacketsOf(cast.Spell));
            return;
        }
        var guess = cast.InPhase != null ? "It was cast in fights. The event has a phase: only the target and the shortest pauses are compared, not when the phase begins" : cast.How == null ? "It was cast in fights, but when the script casts it is not compared" : problems.Count == 0 && cast.How is { RepeatMax: > 0 } && seen.Repeat.Count == 0 ? "The first cast. No fight had a second one, so nothing tells if the repeat time is right" : null;
        Check(cast.Place, what, problems.Count > 0 ? VerificationResult.Differs : cast.How == null ? VerificationResult.CantTell : VerificationResult.Confirmed, problems.Count == 0 ? guess ?? TooWide(cast, seen, isOnlyOne) : string.Join("; ", problems.Select(p => p.Text)),
            TimesOf(seen), fights.PacketsOf(cast.Spell), problems.Aggregate(ScriptFaults.None, (all, problem) => all | problem.Fault));
    }

    /// <summary>Every time came later than the timer, but they are too few for a mistake: the creature can have been busy.</summary>
    /// <returns>null = at least one time fits</returns>
    private static string? WhyLate(ScriptedCast cast, CombatObservation seen)
    {
        if (cast is not { Chance: Always, How: { Cast: CombatCast.Timed } how })
            return null;
        if (seen.First.Count > 0 && seen.First.All(ms => TimerComparison.IsOver(ms, how.FirstMax)))
            return Late("first cast", seen.First, new TimeRange(how.FirstMin, how.FirstMax));
        return how.RepeatMax > 0 && seen.Repeat.Count > 0 && seen.Repeat.All(ms => TimerComparison.IsOver(ms, how.RepeatMax)) ? Late("next cast", seen.Repeat, new TimeRange(how.RepeatMin, how.RepeatMax)) : null;

        static string Late(string which, IReadOnlyCollection<int> times, TimeRange timer) =>
            $"The {which} came only after {TimeRange.Of(times)} ({times.Count} seen), the timer says {timer}. Too few to tell if the timer is wrong or the creature was busy: more sniffs can tell it";
    }

    /// <returns>false = the spell was no effect of another one, or was cast without it, too</returns>
    private bool VerifyEffect(ScriptPlace place, string what, uint spell)
    {
        if (fights.AllCasts.Contains(spell) || !fights.TriggeredCasts.TryGet(spell, out var effects))
            return false;
        var cause = CauseOf(spell);
        var why = $"It was cast {effects.Count} times, but always as the effect of {(cause is { } known ? spells.Named(known) : "an aura or of another spell")}: that one belongs to the script";
        if (cause is { } right && fights.Spells.ContainsKey(right))
            Check(place, what, VerificationResult.Differs, why, packets: effects, faults: ScriptFaults.Action | ScriptFaults.Target, rightSpell: right);
        else
            Check(place, what, VerificationResult.NotSeen, why, packets: effects);
        return true;
    }

    /// <returns>null = nothing is strange with its times</returns>
    private static string? TooWide(ScriptedCast cast, CombatObservation seen, bool isOnlyOne)
    {
        if (!isOnlyOne || cast.How is not { Cast: not CombatCast.Death } how)
            return null;
        if (how.Cast == CombatCast.LowHealth && seen.Health.Count >= EnoughHealth && seen.Health.Max() is var highest && highest < how.HealthPct - MuchHealth)
            return $"But it was never cast above {highest:0}% health, the event comes at {how.HealthPct}%: rather too early, unless the hits were that hard";
        if (how.Cast == CombatCast.Timed && new TimeRange(how.FirstMin, how.FirstMax) is var first && TimerComparison.IsRatherShorter(seen.First, first))
            return Hint("first cast", seen.First, first);
        return how.RepeatMax > 0 && new TimeRange(how.RepeatMin, how.RepeatMax) is var repeat && TimerComparison.IsRatherShorter(seen.Repeat, repeat) ? Hint("next casts", seen.Repeat, repeat) : null;

        static string Hint(string what, IReadOnlyCollection<int> times, TimeRange timer) =>
            $"But the timer of the {what} ({timer}) is rather too wide: seen only after {TimeRange.Of(times)}. Short fights do not show later ones";
    }

    /// <summary>The spell of the creature which makes it cast the other one, null = not known.</summary>
    private uint? CauseOf(uint effect)
    {
        if (fights.Causes.TryGetValue(effect, out var known))
            return known;
        foreach (var spell in fights.AllCasts.Spells)
            if (spells.TriggeredSpells(spell).Contains(effect))
                return spell;
        return null;
    }

    /// <summary>What was cast in fights and has the name of the spell, but is not in the script.</summary>
    private uint? SameNamed(uint spell)
    {
        // (without the data of the client all spells have the same name)
        if (spells.SpellCount == 0 || spells.GetName(spell) is not { Length: > 0 } name)
            return null;
        foreach (var other in fights.Spells.Keys)
            if (other != spell && spells.GetName(other) == name && !script.Casts.Any(c => c.Spell == other))
                return other;
        return null;
    }

    /// <summary>When it is cast, without the spell: "after 2 - 5 s, every 10 s, casts".</summary>
    public static string Describe(ScriptedCast cast) => cast.How switch
    {
        null when cast.Answers is { } answer => $"{(answer.IsAtOnce ? "when" : $"{answer.After} after")} the spell {answer.Hit} hits it casts",
        null => "casts",
        { Cast: CombatCast.Timed } how => $"after {new TimeRange(how.FirstMin, how.FirstMax)}{Repeats(how)} casts",
        { Cast: CombatCast.Aggro } => "at the beginning of the fight casts",
        { Cast: CombatCast.Death } => "when it dies casts",
        { Cast: CombatCast.LowHealth } how => $"{(how.HealthMinPct > 0 ? $"from {how.HealthMinPct} to" : "below")} {how.HealthPct}% health{Repeats(how)} casts",
        { Cast: CombatCast.Range } how => $"from {how.RangeMin} - {how.RangeMax} yd{Repeats(how)} casts",
        { Cast: CombatCast.HurtFriend } how => $"for a hurt friend{Repeats(how)} casts",
        { } how => $"for a friend without the aura{Repeats(how)} casts"
    };

    private static string Repeats(CombatSpell how) => how.RepeatMax > 0 ? $", every {new TimeRange(how.RepeatMin, how.RepeatMax)}," : "";

    private void VerifyDeathCast(ScriptedCast cast, string what)
    {
        if ((fights.DeathSpellOf(cast.Spell, DeathSpellReason.Death) ?? fights.DeathSpellOf(cast.Spell, DeathSpellReason.OfMany)) is { } death)
        {
            if (cast.Chance is > 0 and < Always && TimerComparison.IsTooOften(death.Deaths, fights.Deaths, cast.Chance))
            {
                Check(cast.Place, what, VerificationResult.Differs, $"It was cast in {death.Deaths} of {fights.Deaths} deaths, the script does it in {cast.Chance}%", packets: death.Packets, faults: ScriptFaults.Chance);
                return;
            }
            var isTwice = script.Casts.Count(c => c.Spell == cast.Spell && c.Chance == Always && c.How is { Cast: CombatCast.Death } && script.IsAlwaysCast(c)) > 1;
            Check(cast.Place, what, isTwice ? VerificationResult.Differs : VerificationResult.Confirmed, isTwice ? "Several events cast it at the death, it was cast once" : null, packets: death.Packets);
        }
        else if (fights.DeathSpellOf(cast.Spell, DeathSpellReason.Unclear) is { } unclear)
            Check(cast.Place, what, VerificationResult.Confirmed, "It was cast in the moment of a death, too few times to tell that the death is the reason", packets: unclear.Packets);
        else if (fights.FarewellSpells.Contains(cast.Spell))
            Check(cast.Place, what, VerificationResult.CantTell, "It was cast only right before the creature died or despawned: nothing tells if the death makes it cast, or the end of its event", packets: fights.PacketsOf(cast.Spell));
        else if (fights.Spells.TryGetValue(cast.Spell, out var seen))
            Check(cast.Place, what, VerificationResult.Differs, "It was cast in the middle of fights", TimesOf(seen), fights.PacketsOf(cast.Spell));
        else
            Unseen(cast.Place, what, cast.Chance, fights.Deaths, "deaths");
    }

    private string WhyUnseen(ScriptedCast cast, int occasions) => cast.How switch
    {
        null => "Not seen, and nothing tells if it had to be",
        { Cast: CombatCast.LowHealth } when fights.Deaths > 0 => $"Not seen in {fights.Deaths} fights to the death: it had so little health then, but the last hit can have taken a lot",
        _ when occasions > 0 => $"Not seen. The timers wanted it at least {(occasions == 1 ? "once" : $"{occasions} times")}, but {(cast.Chance != Always ? "it has a chance" : "that is too few to tell")}",
        _ => "Not seen, the fights were too short or too few for it"
    };

    /// <summary>How many times the spell had to be cast, a few of each fight.</summary>
    private int Occasions(ScriptedCast cast) => fights.Fights.Sum(f => Math.Min(MaxOccasionsInFight, Occasions(cast, f)));

    private int Occasions(ScriptedCast cast, Fight fight) => !script.RunsIn(cast.Place, fight.Mode) ? 0 : cast.How switch
    {
        { Cast: CombatCast.Timed } how when FirstMaxOf(how, fight) is { } first => TimerComparison.CountOf(fight.EndMs - fight.SeenFromMs, first, how.RepeatMax),
        { Cast: CombatCast.Range, RangeMin: 0, RangeMax: >= LongRange, RepeatMax: > 0 } how => TimerComparison.CountOf(fight.EndMs - fight.SeenFromMs, how.RepeatMax, how.RepeatMax),
        { Cast: CombatCast.Aggro } => fight.StartMs is { } start && fight.EndMs - start > AggroMs ? 1 : 0,
        _ => 0
    };

    /// <summary>The timers of several events with the same spell run at the same time.</summary>
    /// <returns>null = the casts are enough for all of them, or it is the first event</returns>
    private string? WhyTooMany(ScriptedCast cast)
    {
        var together = script.Casts.Where(c => c.Spell == cast.Spell && c is { Chance: Always, How: { Cast: CombatCast.Timed, RepeatMax: > 0 } } && script.IsAlwaysCast(c)).ToList();
        if (together.IndexOf(cast) < 1)
            return null;
        int wanted = fights.Fights.Sum(fight => together.Sum(c => Casts(c.How!, fight))), seen = fights.Fights.Sum(fight => fight.Casts.Sum(c => c.Spell != cast.Spell ? 0 : c.IsTwice ? 2 : 1));
        return wanted >= 2 * EnoughOccasions && seen * 3 <= wanted * 2
            ? $"The events {string.Join(", ", together.Select(c => c.Place.Index))} cast it together about {wanted} times in these fights, it was cast {seen} times: one of them is enough" : null;

        static int Casts(CombatSpell how, Fight fight) =>
            FirstMaxOf(how, fight) is { } first && fight.EndMs - fight.SeenFromMs - first is >= 0 and var rest ? 1 + (int)(rest / how.RepeatMax) : 0;
    }

    /// <summary>Until the first cast which had to be seen. In a fight which was seen from the middle it is any of them.</summary>
    /// <returns>null = it can be over already</returns>
    private static int? FirstMaxOf(CombatSpell how, Fight fight) => fight.StartMs != null ? how.FirstMax : how.RepeatMax > 0 ? Math.Max(how.FirstMax, how.RepeatMax) : null;

    private readonly record struct CastProblem(ScriptFaults Fault, string Text);

    private IEnumerable<CastProblem> TargetProblems(ScriptedCast cast, CombatObservation seen)
    {
        // without the data nothing tells if the spell hits what is around the caster
        if (spells.SpellCount == 0)
            yield break;
        if (WrongTarget(cast, seen) is { } wrong)
            yield return new CastProblem(ScriptFaults.Target, wrong);
        if (cast.OnCreature is > 0 and var named && seen.OnCreatures * 2 > seen.OnSelf + seen.OnOthers && fights.TargetEntries.TryGetValue(cast.Spell, out var hit) && !hit.Contains(named))
            yield return new CastProblem(ScriptFaults.Target, $"The script casts it on {named}, it was cast on {string.Join(", ", hit.Take(ShownTargets))}");
        if (cast.IsOnPlayers && seen.OnCreatures * 2 > seen.OnSelf + seen.OnOthers)
            yield return new CastProblem(ScriptFaults.Target, $"The script casts it on players only, it was cast on creatures {seen.OnCreatures} of {seen.OnOthers + seen.OnSelf} times");
        if (cast.How is not { } how)
            yield break;
        if (how.IsByTarget)
            yield return new CastProblem(ScriptFaults.CastFlags, "The script lets the target cast it (cast flag), the creature cast it itself");
        if (how.IsTriggered && seen.WithBar > 0)
            yield return new CastProblem(ScriptFaults.CastFlags, $"The script casts it at once (cast flag triggered), {seen.WithBar} casts had a cast time");
        if (how.NeedsNoAura && seen.OverOwnAura >= EnoughOverAura)
            yield return new CastProblem(ScriptFaults.CastFlags, $"The script waits until the target does not have the aura any more (cast flag), it was cast {seen.OverOwnAura} times on a target which had it");
        if (how is { OnlyPlayers: true, Target.IsRandom: true } && seen.OnCreatures > 0)
            yield return new CastProblem(ScriptFaults.CastFlags, $"The script casts it on players only (cast flag), it was cast on creatures {seen.OnCreatures} of {seen.OnOthers + seen.OnSelf} times");
    }

    /// <returns>null = nothing is wrong with it</returns>
    private static string? WrongTarget(ScriptedCast cast, CombatObservation seen)
    {
        if (cast.How is { Target: CombatTarget.Nobody })
            return "The cast has no target, or one which the event does not have: the server casts nothing";
        if (cast.How is not { } how || !cast.TargetIsKnown || seen.IsAroundCaster)
            return null;
        if (how.Cast is CombatCast.HurtFriend or CombatCast.FriendWithoutBuff)
            return how.Target switch
            {
                CombatTarget.Friend => null,
                CombatTarget.Self => seen.SurelyOnOthers > 0 ? $"The event finds a friend, but the script casts it on itself. It was cast on others {seen.OnOthers} of {seen.OnOthers + seen.OnSelf} times: the target has to be the one of the event" : null,
                _ => "The event finds a friend, but the script casts it on its enemy: the target has to be the one of the event"
            };
        if (how.Target == CombatTarget.Friend)
            return seen.IsShot ? "The script casts it on a friend, but it is for enemies" : null;
        if (how.Target == CombatTarget.Self && seen.SurelyOnOthers > seen.OnSelf + seen.WithoutTarget)
            return $"The script casts it on itself, it was cast on others {seen.SurelyOnOthers} of {seen.OnOthers + seen.OnSelf} times";
        if (how.Target is CombatTarget.Victim or CombatTarget.RandomEnemy or CombatTarget.RandomEnemyButVictim && (seen.IsHeal || seen.IsForFriends) && seen.OnOthers > 0)
            return "The script casts it on its enemy, but it is for friends";
        if (how.Target == CombatTarget.Victim && seen.IsOnRandomEnemy)
            return $"The script casts it on the one with the most threat, it was cast on another enemy than its victim {seen.OnOtherEnemy} of {seen.OnOtherEnemy + seen.OnVictim} times";
        if (how.Target.IsRandom && seen.IsOnlyOnVictim)
            return $"The script casts it on a random enemy, it was cast on its victim {seen.OnVictim} of {seen.OnVictim} times, though others fought with it in {seen.OnVictimOfSeveral} of them";
        if (how.Target == CombatTarget.RandomEnemyButVictim && !seen.IsOnRandomEnemy && seen.OnVictim >= EnoughOccasions)
            return $"The script never casts it on the one with the most threat, it was cast on its victim {seen.OnVictim} of {seen.OnOtherEnemy + seen.OnVictim} times";
        return how.Target != CombatTarget.Self && seen.OnSelf > seen.OnOthers ? $"It was cast on itself {seen.OnSelf} of {seen.OnOthers + seen.OnSelf} times" : null;
    }

    /// <summary>The timer runs only in the phase: it can be later than its times, but never faster.</summary>
    private static IEnumerable<CastProblem> TooFastInPhase(CombatSpell how, CombatObservation seen, bool isOnlyOne)
    {
        if (!isOnlyOne || how.Cast != CombatCast.Timed)
            yield break;
        if (seen.First.Count > 0 && seen.First.Count(first => TimerComparison.IsEarly(first, how.FirstMin)) * 2 > seen.First.Count)
            yield return new CastProblem(ScriptFaults.FirstTime, $"The first cast came after {TimeRange.Of(seen.First)}, sooner than the timer of its phase can be");
        if (how.RepeatMax > 0 && seen.Repeat.Count > 0 && seen.Repeat.Count(pause => TimerComparison.IsEarly(pause, how.RepeatMin)) * 2 > seen.Repeat.Count)
            yield return new CastProblem(ScriptFaults.Repeat, $"The next casts came after {TimeRange.Of(seen.Repeat)}, sooner than the timer of its phase can be");
    }

    private IEnumerable<CastProblem> TimeProblems(ScriptedCast cast, CombatObservation seen, bool isOnlyOne)
    {
        // several events share the casts
        if (cast.How is not { } how || !isOnlyOne)
            yield break;
        if (TooOften(cast, how) is { } often)
            yield return new CastProblem(ScriptFaults.Chance, often);
        switch (how.Cast)
        {
            case CombatCast.Timed when CompareTimes(seen.First, new TimeRange(how.FirstMin, how.FirstMax)) is { } first:
                yield return new CastProblem(ScriptFaults.FirstTime, $"The first cast: {first}");
                break;
            // (a few late ones alone can be a creature which was stunned)
            case CombatCast.Timed when cast.Chance == Always && seen.First.Count(f => TimerComparison.IsOver(f, how.FirstMax)) is > 0 and var tooLate &&
                                       seen.WholeWithoutMs.Count(ms => TimerComparison.IsOver(ms, how.FirstMax)) is var never && tooLate + never >= EnoughOccasions && tooLate + never > ClearlyMore * (seen.First.Count - tooLate):
                yield return new CastProblem(ScriptFaults.FirstTime, $"{tooLate} of {seen.First.Count} first casts came later, after up to {seen.First.Max() / 1000f:0.#} s, and {never} fights went on long enough without one");
                break;
            case CombatCast.Aggro when seen.FirstSinceEnemy.Count(f => f > AggroMs) is > 0 and var late && late * 2 >= seen.First.Count:
                yield return new CastProblem(ScriptFaults.Moment, $"{late} of {seen.First.Count} first casts came later in the fight, after up to {seen.First.Max() / 1000f:0.#} s: rather a timer");
                break;
            case CombatCast.LowHealth when seen.Health.Count(h => h > how.HealthPct + HealthTolerance) is > 0 and var healthy && healthy * 3 > seen.Health.Count:
                yield return new CastProblem(ScriptFaults.Moment, $"{healthy} of {seen.Health.Count} casts were at more health, up to {seen.Health.Max():0}%");
                break;
            case CombatCast.LowHealth when cast.Chance == Always && seen.FightsWithLessHealthBefore(how.HealthPct) is > 0 and var tooEarly:
                yield return new CastProblem(ScriptFaults.Moment, $"In {tooEarly} fights it had less health long before the first cast, down to {seen.HealthBefore.Min():0}%, and did not cast: the event would come too early. The first casts came at {string.Join(", ", seen.Health.Take(ShownHealth).Select(h => $"{h:0}"))}%");
                break;
        }
        if (how.Cast == CombatCast.LowHealth && how.HealthMinPct > 0 && seen.Health.Count(h => h < how.HealthMinPct - HealthTolerance) is > 0 and var weak && weak * 3 > seen.Health.Count)
            yield return new CastProblem(ScriptFaults.Moment, $"{weak} of {seen.Health.Count} casts were at less health, down to {seen.Health.Min():0}%");
        if (how.RepeatMax > 0)
        {
            // the victim can be too close for the next one, nothing tells where it was
            var isAlwaysDue = cast.Chance == Always && how is not { Cast: CombatCast.Range, RangeMin: > 0 };
            if (CompareTimes(seen.Repeat, new TimeRange(how.RepeatMin, how.RepeatMax)) is { } repeat)
                yield return new CastProblem(ScriptFaults.Repeat, $"The next casts: {repeat}");
            else if (isAlwaysDue && TimerComparison.IsAlwaysMissed(seen.Repeat, how.RepeatMax))
                yield return new CastProblem(ScriptFaults.Repeat, $"The next casts: all {seen.Repeat.Count} came much later, after {TimeRange.Of(seen.Repeat)}");
            else if (seen.Repeat.Count == 0 && isAlwaysDue && TimerComparison.IsNeverRepeated(seen.LongestWithout, how.RepeatMax))
                yield return new CastProblem(ScriptFaults.Repeat, $"No fight had a second cast, one went on for {seen.LongestWithout / 1000f:0.#} s without it");
        }
        else if (seen.Repeat.Count > 0 && !(how.Cast == CombatCast.Aggro && IsAfterNewEnemies(cast.Spell)))
            yield return new CastProblem(ScriptFaults.Repeat, $"The script casts it once, it was cast again after {TimeRange.Of(seen.Repeat)}");
        if (how.Cast == CombatCast.Aggro && cast.Chance == Always)
        {
            var without = seen.WholeWithoutMs.Count(ms => TimerComparison.IsOver(ms, AggroMs));
            if (without >= EnoughOccasions && without > seen.WholeFightsWith)
                yield return new CastProblem(ScriptFaults.Chance, $"Only {seen.WholeFightsWith} of {seen.WholeFightsWith + without} fights had it: it needs a chance or a condition");
        }
        if (how.Cast == CombatCast.Timed && cast.Chance == Always)
        {
            // the end of a fight after the last cast counts, too
            var all = CountOf(fights.Fights, how);
            // creatures which fight each other all the time: the fights seen from their beginning tell more, when there are enough
            var whole = CountOf(fights.Fights.Where(f => f.StartMs != null), how);
            if (all.Without >= EnoughOccasions && all.Without > all.With && !(whole.With >= EnoughOccasions && whole.With >= whole.Without))
                yield return new CastProblem(ScriptFaults.FirstTime | ScriptFaults.Chance, $"{all.Without} fights were long enough for it and had no cast, {all.With} fights had one");
            if (all.WithoutNext >= EnoughOccasions && all.WithoutNext > ClearlyMore * seen.Repeat.Count)
                yield return new CastProblem(ScriptFaults.Repeat, $"{all.WithoutNext} times the fight was long enough for the next cast and it did not come, {seen.Repeat.Count} times it came");
        }
    }

    /// <summary>All casts but the first one of a fight came right after the creature saw another enemy.</summary>
    private bool IsAfterNewEnemies(uint spell) =>
        fights.Fights.All(f => f.Casts.Where(c => c.Spell == spell).Skip(1).All(c => f.Reactions.Any(seenMs => c.TimeMs >= seenMs && c.TimeMs - seenMs <= AggroMs)));

    /// <summary>A fight also goes on without a cast when the creature is stunned, or can't reach its enemy.</summary>
    private const int ClearlyMore = 2;

    /// <param name="With">fights with the cast</param>
    /// <param name="Without">fights which were long enough for the first cast, and had none</param>
    /// <param name="WithoutNext">fights which went on long enough after the last cast</param>
    private readonly record struct FightCounts(int With, int Without, int WithoutNext);

    private static FightCounts CountOf(IEnumerable<Fight> some, CombatSpell how)
    {
        var counts = new FightCounts();
        foreach (var fight in some)
        {
            var isSilent = IsSilent(fight, how);
            if (fight.Casts.Any(c => c.Spell == how.Spell))
                counts = counts with { With = counts.With + 1, WithoutNext = counts.WithoutNext + (isSilent ? 1 : 0) };
            else if (isSilent)
                counts = counts with { Without = counts.Without + 1 };
        }
        return counts;
    }

    private string? CompareTimes(IReadOnlyCollection<int> seen, TimeRange timer) => TimerComparison.Compare(seen, timer) ?? TimerComparison.CompareWidth(seen, timer, longestFightMs);

    /// <returns>null = it can be the chance of the script</returns>
    private string? TooOften(ScriptedCast cast, CombatSpell how)
    {
        if (cast.Chance is <= 0 or >= Always || how.Cast is not (CombatCast.Timed or CombatCast.Aggro))
            return null;
        var until = how.Cast == CombatCast.Aggro ? AggroMs : how.FirstMax + TimerComparison.LateMs;
        var (times, occasions) = (0, 0);
        foreach (var fight in fights.Fights)
        {
            if (fight.StartMs is not { } start)
                continue;
            var isCast = fight.Casts.Any(c => c.Spell == cast.Spell && c.TimeMs - start <= until);
            if (isCast)
                times++;
            if (isCast || fight.EndMs - start > until)
                occasions++;
        }
        return TimerComparison.IsTooOften(times, occasions, cast.Chance) ? $"{times} of {occasions} fights had it at that time, the script casts it in {cast.Chance}%" : null;
    }

    private static bool IsSilent(Fight fight, CombatSpell how)
    {
        long? last = null;
        foreach (var cast in fight.Casts)
            if (cast.Spell == how.Spell)
                last = cast.TimeMs;
        return last is { } time ? how.RepeatMax > 0 && TimerComparison.IsOver(fight.EndMs - time, how.RepeatMax)
            : FirstMaxOf(how, fight) is { } first && TimerComparison.IsOver(fight.EndMs - fight.SeenFromMs, first);
    }

    /// <summary>It was not seen: whether it had to be depends on its chance and the occasions.</summary>
    private void Unseen(ScriptPlace place, string what, int chance, int occasions, string whatOccasions)
    {
        // as often as it would be seen three times
        if (occasions * chance >= EnoughOccasions * Always)
            Check(place, what, VerificationResult.NotSeen, $"Never seen in {occasions} {whatOccasions}");
        else
            Check(place, what, VerificationResult.CantTell, occasions == 0 ? $"Not seen, there were no {whatOccasions}" : $"Not seen, there were only {occasions} {whatOccasions}");
    }

    // ---- lines -------------------------------------------------------------------------------------------

    private void VerifyLines()
    {
        foreach (var line in script.Lines)
        {
            var what = $"says {string.Join(" or ", line.Texts.Take(ShownTexts).Select(t => $"'{t}'"))}" + (line.When is { } moment ? $" {CombatLine.NameOf(moment)}" : "");
            if (TwinOf(line) is { } twin)
            {
                Check(line.Place, what, VerificationResult.Differs, $"Event {twin.Place.Index} says it at the same moment, so it would be said twice");
                continue;
            }
            var seen = line.When is { } when ? fights.Lines.FirstOrDefault(l => l.When == when && TextsOf(l).Any(t => IsOneOf(line.Texts, t))) : null;
            if (seen != null)
            {
                var occasions = seen.Occasions > 0 ? seen.Occasions : OccasionsOf(seen.When);
                // the chances of all events with the lines
                var chance = Math.Min(Always, script.Lines.Where(l => l.When == line.When && l.Texts.Any(t => TextsOf(seen).Any(s => SceneText.Same(t, s)))).Sum(l => l.Chance));
                if (occasions >= EnoughOccasions && !seen.CanHaveChance(chance, ChanceTolerance))
                    Check(line.Place, what, VerificationResult.Differs, $"Said in about {seen.Chance}% of the {occasions} cases, the script says it in {chance}%", faults: ScriptFaults.Chance);
                else
                    Check(line.Place, what, VerificationResult.Confirmed);
            }
            else if (line.RepeatInFights is { } repeat && fights.Lines.FirstOrDefault(l => l.When == CombatCast.Timed && TextsOf(l).Any(t => IsOneOf(line.Texts, t))) is { Timer: { } timer })
            {
                var wrong = line.Chance == Always ? CompareTimes(timer.Pauses, repeat) : null;
                Check(line.Place, $"{what} every {repeat} in fights", wrong == null ? VerificationResult.Confirmed : VerificationResult.Differs, wrong, faults: wrong == null ? ScriptFaults.None : ScriptFaults.Repeat);
            }
            else if (line.When is { } then && fights.SaidAt.Any(s => s.When == then && IsOneOf(line.Texts, s.Text)))
                Check(line.Place, what, VerificationResult.CantTell, "It was said then, but at other moments as often");
            else if (fights.UnclearLines > 0 && !fights.Said.Keys.Any(said => IsOneOf(line.Texts, said)))
                Check(line.Place, what, VerificationResult.CantTell, $"Not heard, but it said {fights.UnclearLines} lines in a language which the player does not understand");
            else if (line.Health is { } health)
                VerifyHealth(line, $"{what} {health}", health);
            else if (fights.Said.Where(s => IsOneOf(line.Texts, s.Key)).Sum(s => s.Value) is > 0 and var times)
                if (line.When == null)
                    VerifyMoment(line, what, times);
                else if (Math.Max(times, OccasionsOf(line.When.Value)) >= EnoughOccasions)
                    Check(line.Place, what, VerificationResult.Differs, $"Said {times} times, but at other moments");
                else
                    Check(line.Place, what, VerificationResult.CantTell, $"Said {times} times at another moment, too few to tell: see sniff_events");
            else if (line.When is { } at)
                Unseen(line.Place, what, line.Chance, OccasionsOf(at), at switch { CombatCast.Death => "deaths", CombatCast.Spawn => "spawns", _ => "fights" });
            else
                Check(line.Place, what, VerificationResult.CantTell, "Not heard, and nothing tells if it had to be");
        }

        // (an action takes only some of many random lines)
        foreach (var line in fights.Lines.Where(l => l.Line.Text != null && !(l.When == CombatCast.Timed && TextsOf(l).Any(script.Says))))
            foreach (var text in TextsOf(line).Where(t => !script.Says(t) && !IsOfOtherScript(t)))
                missing.Add(new MissingInScript { What = $"a line {CombatLine.NameOf(line.When)}", Text = text });
        foreach (var (spell, texts) in fights.SpellLines.OfSpells.Select(l => (l.Key, l.SelectMany(line => line.Texts))))
            foreach (var text in texts.Where(t => !script.Says(t) && !IsOfOtherScript(t)))
                missing.Add(new MissingInScript { What = $"a line when it casts {spells.Named(spell)}", Spell = spell, Text = text, Packets = Shown(fights.PacketsOf(spell)) });
    }

    /// <returns>the event before it which always says the same at the same moment, null = none</returns>
    private ScriptedLine? TwinOf(ScriptedLine line)
    {
        bool IsAlways(ScriptedLine l) => l.Chance == Always && l is { Place.Part: ScriptPart.Event, Texts.Count: 1 } && !script.LimitedEvents.Contains(l.Place.Index);
        return line.When == null || !IsAlways(line) ? null
            : script.Lines.TakeWhile(l => l != line).FirstOrDefault(l => l.When == line.When && IsAlways(l) && l.Place != line.Place && SceneText.Same(l.Texts[0], line.Texts[0]));
    }

    private void VerifyHealth(ScriptedLine line, string what, HealthRange health)
    {
        var seen = fights.Fights.SelectMany(f => f.Lines).Where(l => l.HealthPct != null && IsOneOf(line.Texts, l.Text!)).Select(l => l.HealthPct!.Value).ToList();
        if (seen.Count == 0)
            // who dies had less health before, but one hit can take a lot
            Unseen(line.Place, what, health.Min > 0 ? 0 : line.Chance, fights.Fights.Count(f => f.Health.Any(h => h.Pct > 0 && h.Pct <= health.Max)), "fights in which it lived with so little health");
        else if (seen.Where(h => h < health.Min - HealthTolerance || h > health.Max + HealthTolerance).ToList() is { Count: > 0 } others)
            Check(line.Place, what, VerificationResult.Differs, $"Said at {string.Join(", ", others.Take(ShownHealth).Select(h => $"{h:0}"))}% health");
        else
            Check(line.Place, what, VerificationResult.Confirmed);
    }

    /// <summary>The event of the script is none which tells when a line has to come: its spell, or the moment in the sniff can.</summary>
    private void VerifyMoment(ScriptedLine line, string what, int times)
    {
        foreach (var cast in script.Casts.Where(c => c.Place == line.Place))
            if (fights.SpellLines.OfSpells[cast.Spell].SelectMany(l => l.Texts).Any(t => IsOneOf(line.Texts, t)))
            {
                var casts = fights.PacketsOf(cast.Spell).Count();
                Check(line.Place, what, VerificationResult.Confirmed, times < casts ? $"Said {times} times with {spells.Named(cast.Spell)}, which was cast {casts} times: if it is no accident, it needs an event of its own" : null);
                return;
            }
        var spellsOfEvent = script.Casts.Where(c => c.Place == line.Place).Select(c => c.Spell).ToHashSet();
        if (spellsOfEvent.Count > 0 && fights.SpellLines.OfSpells.FirstOrDefault(l => l.SelectMany(said => said.Texts).Any(t => IsOneOf(line.Texts, t))) is { } ofOther)
        {
            Check(line.Place, what, VerificationResult.Differs, $"It says it when it casts {spells.Named(ofOther.Key)}, and not with {string.Join(", ", spellsOfEvent.Select(s => spells.Named(s)))}");
            return;
        }
        if (fights.Lines.FirstOrDefault(l => l.When != CombatCast.Timed && TextsOf(l).Any(t => IsOneOf(line.Texts, t))) is { } known && !script.Lines.Any(l => l.When == known.When && l.Texts.Any(t => IsOneOf(line.Texts, t))))
            Check(line.Place, what, times >= EnoughOccasions ? VerificationResult.Differs : VerificationResult.CantTell, $"Said {times} times {CombatLine.NameOf(known.When)}, the script says it at another moment");
        else
            Check(line.Place, what, VerificationResult.CantTell, $"Said {times} times. When it is said is not compared, see sniff_events");
    }

    /// <summary>Then the script of the creature does not lack it.</summary>
    private bool IsOfOtherScript(string text)
    {
        if (!script.LinesOfOthers.TryGetValue(text, out var other))
            return false;
        script.Notes.Add($"'{text}' is not in the script, but {other} says it");
        return true;
    }

    private static IEnumerable<string> TextsOf(CombatLine line) => line.Line.Texts;

    private static bool IsOneOf(IReadOnlyList<string> texts, string sniffed) => texts.Any(t => SceneText.Same(t, sniffed));

    private int OccasionsOf(CombatCast when) => when switch { CombatCast.Death => fights.Deaths, CombatCast.Spawn => fights.Spawns, _ => fights.Fights.Count };

    private void VerifyFlight()
    {
        var seen = fights.Lines.FirstOrDefault(l => l.When == CombatCast.LowHealth);
        foreach (var flight in script.Flights)
        {
            var what = flight.HealthPct > 0 ? $"runs for help below {flight.HealthPct}% health" : "runs for help";
            if (seen == null)
                Check(flight.Place, what, VerificationResult.CantTell, "Not seen: newer clients get no message about it, and a creature which is killed fast has no time for it");
            else if (flight.HealthPct == 0)
                Check(flight.Place, what, VerificationResult.CantTell, $"It ran at {seen.HealthPct}% health, but the event which does it is not one of the health");
            else if (Math.Abs(seen.HealthPct - flight.HealthPct) > 2 * HealthTolerance)
                Check(flight.Place, what, VerificationResult.Differs, $"It ran at {seen.HealthPct}% health");
            else
                Check(flight.Place, what, VerificationResult.Confirmed);
        }
        if (seen != null && script.Flights.Count == 0)
            missing.Add(new MissingInScript { What = $"runs for help below {seen.HealthPct}% health", Text = CombatTalk.FleeText });
    }

    // ---- the rest ----------------------------------------------------------------------------------------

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

    // ---- outside of combat -------------------------------------------------------------------------------

    /// <returns>null = it can go on in fights, or none was long enough</returns>
    private string? WhyNotInFights(AmbientAction action)
    {
        var longEnough = 0;
        foreach (var fight in fights.Fights)
        {
            if (fight.Casts.Any(c => action.Kind == AmbientKind.Spell && c.Spell == action.Spell) || fight.Emotes.Any(e => action.Emotes.Contains(e.Emote)))
                return null;
            if (TimerComparison.IsOver(fight.EndMs - fight.SeenFromMs, action.RepeatMax))
                longEnough++;
        }
        return longEnough >= EnoughOccasions ? $"The timer of the event runs in fights, too, but it never came in the {longEnough} fights which were long enough for it: use the timer outside of combat" : null;
    }

    private void VerifyAmbient()
    {
        foreach (var scripted in script.Ambient)
        {
            var action = scripted.Action;
            var key = new AmbientKey(action.Kind, action.Spell);
            var timer = new TimeRange(action.RepeatMin, action.RepeatMax);
            var what = Describe(action, spells, scripted.AlsoInFights);
            if (scripted.AlsoInFights && action.Kind == AmbientKind.Spell && fights.Spells.TryGetValue(action.Spell, out var inFight))
            {
                Check(scripted.Place, what, VerificationResult.CantTell, "It was cast in fights. The timer of the event runs in and out of them, so its times are not compared", TimesOf(inFight), fights.PacketsOf(action.Spell));
                continue;
            }
            if (ambient?.Actions.TryGetValue(key, out var seen) == true && DoesOneOf(action, seen))
            {
                var problems = new List<string>();
                var faults = ScriptFaults.None;
                // its other lines and emotes have pauses of their own
                var isAll = action.Kind switch
                {
                    AmbientKind.Lines => seen.Lines.Keys.All(line => TextsOf(action).Any(t => SceneText.Same(t, line))),
                    AmbientKind.Emotes => seen.Emotes.Keys.All(action.Emotes.Contains),
                    _ => true
                };
                if (scripted.IsRegular && isAll && script.Ambient.Count(a => a.Action.Kind == action.Kind && a.Action.Spell == action.Spell) == 1 && TimerComparison.Compare(seen.Intervals, timer) is { } wrong)
                {
                    problems.Add($"The pauses: {wrong}");
                    faults |= ScriptFaults.FirstTime | ScriptFaults.Repeat;
                }
                else if (scripted.IsRegular && isAll && seen.Stops)
                {
                    problems.Add($"After it creatures were in sight for up to {seen.LongestSilence / 1000f:0.#} s without it: something starts it, and no timer");
                    faults |= ScriptFaults.Moment;
                }
                if (action.Emotes.Where(e => !seen.Emotes.ContainsKey(e)).ToList() is { Count: > 0 } never && seen.Count >= EnoughOccasions * action.Emotes.Count)
                {
                    problems.Add($"It never played {string.Join(", ", never)}");
                    faults |= ScriptFaults.Action;
                }
                if (WrongOrder(scripted) is { } wrongOrder)
                {
                    problems.Add(wrongOrder);
                    faults |= ScriptFaults.Moment;
                }
                if (scripted is { AlsoInFights: true, IsRegular: true } && WhyNotInFights(action) is { } onlyInPeace)
                {
                    problems.Add(onlyInPeace);
                    faults |= ScriptFaults.Moment;
                }
                if (scripted.KnowsTarget && AmbientTargetProblem(action, seen) is { } wrongTarget)
                {
                    problems.Add(wrongTarget);
                    faults |= ScriptFaults.Target;
                }
                Check(scripted.Place, what, problems.Count == 0 ? VerificationResult.Confirmed : VerificationResult.Differs, problems.Count == 0 ? isAll ? null : $"It {(action.Kind == AmbientKind.Lines ? "says other lines" : "plays other emotes")} as well, so the pauses are not compared" : string.Join("; ", problems),
                    new SeenTimes { Count = seen.Count, Repeat = TimeRange.Of(seen.Intervals) }, seen.Packets, faults);
            }
            else if (action.Kind == AmbientKind.Spell && ambient?.Answers.TryGetValue(action.Spell, out var answer) == true)
                Check(scripted.Place, what, VerificationResult.Differs, $"It came {answer.Reaction.After} after {spells.Named(answer.Reaction.To)} of {answer.Reaction.Caster} hit it ({answer.Reaction.Count} times): an event of that hit casts it", packets: fights.AllCasts.Of(action.Spell));
            // a spell which only triggers something is not observed as an action of its own
            else if (action.Kind == AmbientKind.Spell && fights.AllCasts.TryGet(action.Spell, out var casts))
            {
                var inFights = fights.Fights.SelectMany(f => f.Casts).Where(c => c.Spell == action.Spell).Select(c => c.Packet).ToHashSet();
                if (casts.Where(packet => !inFights.Contains(packet)).ToList() is { Count: > 0 } inPeace)
                    Check(scripted.Place, what, VerificationResult.Confirmed, $"Cast {inPeace.Count} times, the pauses are not compared", packets: inPeace);
                else
                    Check(scripted.Place, what, VerificationResult.Differs, $"It was cast {casts.Count} times, but only in fights", packets: casts);
            }
            else if (action.Kind != AmbientKind.Spell || !VerifyEffect(scripted.Place, what, action.Spell))
                Unseen(scripted.Place, what, scripted.IsRegular ? Always : 0, ambient?.SeenFor.Count(time => TimerComparison.IsOver(time, action.RepeatMax)) ?? 0, "times it was in sight for long enough");
        }

        if (ambient == null)
            return;
        foreach (var (spell, answer) in ambient.Answers)
            if (answer.IsOfScript(spells) && !script.Casts.Any(c => c.Spell == spell) && !script.CastsElsewhere.Contains(spell) && !script.Ambient.Any(a => a.Action.Spell == spell))
                missing.Add(new MissingInScript
                {
                    What = $"casts {spells.Named(spell)} {answer.Reaction.After} after {spells.Named(answer.Reaction.To)} hits it", Spell = spell,
                    Seen = new SeenTimes { Count = answer.Seen.Count, First = answer.Reaction.After }, Packets = Shown(answer.Seen.Packets)
                });
        var triggered = ambient.Actions.Keys.Where(a => a.Kind == AmbientKind.Spell).SelectMany(a => spells.TriggeredSpells(a.Spell)).ToHashSet();
        foreach (var (key, seen) in ambient.Actions)
        {
            var isSpell = key.Kind == AmbientKind.Spell;
            var isBuff = isSpell && spells.BuffDurationOf(key.Spell) is { } duration && ambient.IsOwnBuff(seen, duration);
            if ((seen.Intervals.Count < RegularIntervals || seen.Stops) && !isBuff || script.Ambient.Any(a => a.Action.Kind == key.Kind && a.Action.Spell == key.Spell) || key.Kind == AmbientKind.Lines && seen.IsScene ||
                key.Kind == AmbientKind.Emotes && (seen.IsIrregular || seen.Emotes.Keys.Any(script.EmotesElsewhere.Contains)) || !isBuff && !ambient.IsOfEntry(key, seen) ||
                isSpell && (triggered.Contains(key.Spell) || !spells.Exists(key.Spell) || (script.Casts.Any(c => c.Spell == key.Spell && c is { How: null, InPhase: null }) || script.CastsElsewhere.Contains(key.Spell))))
                continue;
            missing.Add(new MissingInScript
            {
                What = "outside of fights " + key.Kind switch
                {
                    AmbientKind.Spell => $"casts {spells.Named(key.Spell)}", AmbientKind.Emotes => $"plays the emotes {string.Join(", ", seen.Emotes.Keys)}", _ => $"says {string.Join(" or ", seen.Lines.Keys.Select(l => $"'{l}'"))}"
                } + (isBuff ? " on itself, a long buff" : " again and again"),
                Spell = isSpell ? key.Spell : null, Seen = new SeenTimes { Count = seen.Count, Repeat = TimeRange.Of(seen.Intervals) }, Packets = Shown(seen.Packets)
            });
        }
    }

    private SpellReaction? ReactionOf(uint spell) => ambient?.Answers.TryGetValue(spell, out var answer) == true ? answer.Reaction : fights.Reactions.TryGetValue(spell, out var reaction) ? reaction : null;

    private string? WrongAnswer(SpellAnswer answer, SpellReaction seen) =>
        answer.Hit != seen.To
            ? $"The script waits for {spells.Named(answer.Hit)}, in the sniff it came {seen.After} after {spells.Named(seen.To)} hit it ({seen.Count} times)"
        : answer.After.Max < seen.After.Min - ListTolerance || answer.After.Min > seen.After.Max + ListTolerance
            ? $"It came {seen.After} after the hit ({seen.Count} times), the script casts it {(answer.IsAtOnce ? "at once" : $"after {answer.After}")}" : null;

    /// <summary>In milliseconds: the pauses of a list are exact.</summary>
    private const int ListTolerance = 1500;

    /// <summary>The pause between two spells of one list.</summary>
    /// <returns>null = nothing is wrong, or no other spell of the list comes always before this one</returns>
    private string? WrongOrder(ScriptedAmbient scripted)
    {
        if (scripted is not { AtMs: { } at, Action: { Kind: AmbientKind.Spell, Spell: var spell } } || !ambient!.Follows.TryGetValue(spell, out var follow))
            return null;
        var before = script.Ambient.FirstOrDefault(a => a.Place == scripted.Place && a is { AtMs: not null, Action.Kind: AmbientKind.Spell } && a.Action.Spell == follow.First);
        return before == null || Math.Abs(at - before.AtMs!.Value - follow.DelayMs) <= ListTolerance ? null
            : $"It always came {follow.DelayMs / 1000f:0.#} s after {spells.Named(follow.First)} ({follow.Times} times), the list casts it {Math.Abs(at - before.AtMs.Value) / 1000f:0.#} s {(at < before.AtMs ? "before" : "after")} that";
    }

    private string? AmbientTargetProblem(AmbientAction action, AmbientObservation seen)
    {
        if (action.Kind != AmbientKind.Spell || seen.TargetEntries.Count == 0)
            return null;
        var others = $"it was cast on {string.Join(", ", seen.TargetEntries.OrderByDescending(t => t.Value).Take(ShownTexts).Select(t => t.Key))}";
        if (action.TargetEntry is { } target)
            return seen.TargetEntries.ContainsKey(target) ? null : $"The script casts it on {target}, {others}";
        // many spells find their targets on their own
        return seen.MostFrequentTarget != null && spells.NeedsTarget(action.Spell) ? $"The script casts it on itself, {others}" : null;
    }

    public static string Describe(AmbientAction action, IDbcSpellService spells, bool alsoInFights = false) => $"{(alsoInFights ? "in and out of fights" : "outside of fights")} every {new TimeRange(action.RepeatMin, action.RepeatMax)} " + action.Kind switch
    {
        AmbientKind.Spell => $"casts {spells.Named(action.Spell)}",
        AmbientKind.Emotes => $"plays the emotes {string.Join(", ", action.Emotes)}",
        _ => $"says {string.Join(" or ", TextsOf(action).Take(ShownTexts).Select(t => $"'{t}'"))}"
    };

    private static IEnumerable<string> TextsOf(AmbientAction action) => action.Line?.Texts ?? [];

    private static bool DoesOneOf(AmbientAction action, AmbientObservation seen) => action.Kind switch
    {
        AmbientKind.Spell => true,
        AmbientKind.Emotes => action.Emotes.Any(seen.Emotes.ContainsKey),
        _ => TextsOf(action).Any(t => seen.Lines.Keys.Any(s => SceneText.Same(t, s)))
    };
}
