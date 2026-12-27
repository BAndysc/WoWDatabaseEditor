using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Extraction.Verification;

/// <content>The spells of fights.</content>
public sealed partial class CreatureVerifier
{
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
        foreach (var (spell, times, isOfScript) in fights.SpawnSpells.Values)
            if (isOfScript && !scripted.Contains(spell))
                missing.Add(new MissingInScript { What = $"casts {spells.Named(spell)} when it spawns ({times} of {fights.Spawns} times)", Spell = spell, Packets = Shown(fights.AllCasts.Of(spell)) });
    }

    /// <param name="casts">of one spell</param>
    /// <param name="index">of the cast</param>
    /// <returns>an earlier event which always does the same. null = there is none, or the sniff has the spell in pairs</returns>
    private ScriptedCast? TwinOf(List<ScriptedCast> casts, int index)
    {
        var cast = casts[index];
        return cast.How is not { Cast: not (CombatCast.Death or CombatCast.Spawn) } || fights.Spells.TryGetValue(cast.Spell, out var seen) && seen.IsTwice ? null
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
        if (cast.How is { Cast: CombatCast.Spawn })
        {
            VerifySpawnCast(cast, what);
            return;
        }
        if (cast.Answers is { } answers && ReactionOf(cast.Spell) is { } known)
        {
            if (answers.Hit != known.To && ambient?.WasHitBy(answers.Hit) == true)
            {
                Check(cast.Place, what, VerificationResult.CantTell, $"{spells.Named(answers.Hit)} hit it, but the cast comes {known.Describe(spells.Named(known.To))} ({known.Count} times): find out with sniff_events which one it is", packets: fights.AllCasts.Of(cast.Spell));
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
                Check(cast.Place, what, VerificationResult.Differs, $"It always comes {reaction.Describe(spells.Named(reaction.To))} ({reaction.Count} times): an event of that hit casts it", packets: fights.PacketsOf(cast.Spell));
            else if (fights.SpawnSpells.ContainsKey(cast.Spell))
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
        if (!isOnlyOne || cast.How is not { Cast: not (CombatCast.Death or CombatCast.Spawn) } how)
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
        { Cast: CombatCast.Spawn } => "when it spawns casts",
        { Cast: CombatCast.LowHealth } how => $"{(how.HealthMinPct > 0 ? $"from {how.HealthMinPct} to" : "below")} {how.HealthPct}% health{Repeats(how)} casts",
        { Cast: CombatCast.Range } how => $"from {how.RangeMin} - {how.RangeMax} yd{Repeats(how)} casts",
        { Cast: CombatCast.HurtFriend } how => $"for a hurt friend{Repeats(how)} casts",
        { } how => $"for a friend without the aura{Repeats(how)} casts"
    };

    private static string Repeats(CombatSpell how) => how.RepeatMax > 0 ? $", every {new TimeRange(how.RepeatMin, how.RepeatMax)}," : "";

    private void VerifySpawnCast(ScriptedCast cast, string what)
    {
        if (fights.SpawnAuras.Contains(cast.Spell))
            Check(cast.Place, what, VerificationResult.Confirmed, "It has the aura right after its spawn", packets: fights.PacketsOf(cast.Spell));
        else if (!fights.AllCasts.TryGet(cast.Spell, out var casts))
            Unseen(cast.Place, what, cast.Chance, fights.Spawns, "spawns");
        else if (fights.SpawnsWith(cast.Spell) > 0)
            Check(cast.Place, what, VerificationResult.Confirmed, packets: casts);
        else if (fights.Spawns >= EnoughSpawns)
            Check(cast.Place, what, VerificationResult.Differs, $"It was cast {casts.Count} times, but never when it spawned ({fights.Spawns} times)", packets: casts);
        else
            Check(cast.Place, what, VerificationResult.CantTell, $"It was cast {casts.Count} times, but its spawn was seen {fights.Spawns} times: too few to tell", packets: casts);
    }

    private const int EnoughSpawns = 3;
    /// <summary>With more deaths a script which always casts can't be right when only some deaths have it.</summary>
    private const int EnoughDeaths = 5;

    private void VerifyDeathCast(ScriptedCast cast, string what)
    {
        if ((fights.DeathSpellOf(cast.Spell, DeathSpellReason.Death) ?? fights.DeathSpellOf(cast.Spell, DeathSpellReason.OfMany)) is { } death)
        {
            if (cast.Chance is > 0 and < Always && TimerComparison.IsTooOften(death.Deaths, fights.Deaths, cast.Chance))
            {
                Check(cast.Place, what, VerificationResult.Differs, $"It was cast in {death.Deaths} of {fights.Deaths} deaths, the script does it in {cast.Chance}%", packets: death.Packets, faults: ScriptFaults.Chance);
                return;
            }
            if (cast.Chance == Always && death.IsOneOfSeveral && fights.Deaths >= EnoughDeaths && death.ChanceIn(fights.Deaths) is < Always and var chance && script.IsAlwaysCast(cast))
            {
                Check(cast.Place, what, VerificationResult.Differs, $"It was cast in {death.Deaths} of {fights.Deaths} deaths, about {chance}%, the others had another spell instead of it", packets: death.Packets, faults: ScriptFaults.Chance);
                return;
            }
            var isTwice = script.Casts.Count(c => c.Spell == cast.Spell && c.Chance == Always && c.How is { Cast: CombatCast.Death } && script.IsAlwaysCast(c)) > 1;
            Check(cast.Place, what, isTwice ? VerificationResult.Differs : VerificationResult.Confirmed, isTwice ? "Several events cast it at the death, it was cast once" : null, packets: death.Packets);
        }
        else if (fights.DeathSpellOf(cast.Spell, DeathSpellReason.Unclear) is { } unclear)
            Check(cast.Place, what, VerificationResult.Confirmed, "It was cast in the moment of a death, too few times to tell that the death is the reason", packets: unclear.Packets);
        else if (fights.DeathSpellOf(cast.Spell, DeathSpellReason.KillsCreature) is { } sometimes)
            Check(cast.Place, what, VerificationResult.CantTell, $"It came with {sometimes.Deaths} of {fights.Deaths} deaths: the script needs a chance, or something else than the death makes it", packets: sometimes.Packets);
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
        { Cast: CombatCast.Aggro } => fight.StartMs is { } start && fight.EndMs - start > OpeningMs ? 1 : 0,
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
            return $"The script casts it on a random enemy, it was cast on its victim {seen.OnVictim} of {seen.OnOtherEnemy + seen.OnVictim} times, though others fought with it in {seen.OnVictimOfSeveral} of them";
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
            case CombatCast.LowHealth when seen.Health.Count >= ManyHealth && seen.Health.Max() is var highest && highest * 2 < how.HealthPct:
                yield return new CastProblem(ScriptFaults.Moment, $"All {seen.Health.Count} casts were at much less health, never above {highest:0}%");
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
            else if (isAlwaysDue && TimerComparison.IsAlwaysLater(seen.Repeat, new TimeRange(how.RepeatMin, how.RepeatMax)))
                yield return new CastProblem(ScriptFaults.Repeat, $"The next casts: not one of {seen.Repeat.Count} came as soon as the timer says, they came after {TimeRange.Of(seen.Repeat)}");
            else if (TooOftenAgain(seen.Repeat, new TimeRange(how.RepeatMin, how.RepeatMax), cast.Chance) is { } again)
                yield return new CastProblem(ScriptFaults.Chance, again);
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

    /// <summary>After a time without luck the timer has to run once more, so the pause is at least two times as long.</summary>
    /// <returns>null = it can be the chance of the script</returns>
    private static string? TooOftenAgain(IReadOnlyCollection<int> pauses, TimeRange timer, int chance)
    {
        if (chance is <= 0 or >= Always || timer.Min <= 0)
            return null;
        var atFirst = pauses.Count(pause => TimerComparison.IsEarly(pause, 2 * timer.Min));
        return TimerComparison.IsTooOften(atFirst, pauses.Count, chance) ? $"{atFirst} of {pauses.Count} pauses are of one timer, so the next one came nearly each time: the script does it in {chance}%" : null;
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
}
