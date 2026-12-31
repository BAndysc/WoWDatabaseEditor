using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using static WDE.PacketViewer.Extraction.Verification.VerificationLimits;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Compares what the creature does again and again outside of fights.</summary>
internal sealed class AmbientVerifier(CreatureComparison comparison)
{
    /// <summary>So many pauses are needed to call something regular.</summary>
    private const int RegularIntervals = 3;
    private const string NoPauses = "No creature was seen doing it twice, so nothing tells if the times are right";

    private readonly ScriptedCreature script = comparison.Script;
    private readonly CombatRecord fights = comparison.Fights;
    private readonly AmbientRecord? ambient = comparison.Ambient;
    private readonly IDbcSpellService spells = comparison.Spells;

    public void Verify()
    {
        foreach (var scripted in script.Ambient)
            VerifyAction(comparison.Part(scripted.Place, scripted.Action.Describe(spells, comparison.Emotes, scripted.AlsoInFights)), scripted);
        foreach (var answer in script.EmotesOfHits)
            VerifyAnswer(comparison.Part(answer.Place, answer.Describe(spells, comparison.Emotes)), answer);
        if (ambient != null)
            AddMissing(ambient);
    }

    private void VerifyAnswer(CheckedPart part, ScriptedEmoteAnswer scripted)
    {
        if (ambient?.EmotesOfHits is not { } seen || !scripted.Emotes.Any(seen.Seen.Emotes.ContainsKey))
            part.CantTell(ambient?.WasHitBy(scripted.Hit) == true ? "The spell hit it, but no emote came in that moment again and again" : "The spell was not seen hitting it");
        else if (seen.To == scripted.Hit)
            part.Confirm($"{seen.Count} of {seen.Hits} hits", seen.Seen.Packets);
        else
            part.Differ($"It plays them when {spells.Named(seen.To)} hits it ({seen.Count} of {seen.Hits} hits)", seen.Seen.Packets, faults: ScriptFaults.Moment);
    }

    // ---- one action --------------------------------------------------------------------------------

    private void VerifyAction(CheckedPart part, ScriptedAmbient scripted)
    {
        var action = scripted.Action;
        var isSpell = action.Kind == AmbientKind.Spell;
        if (scripted.AlsoInFights && isSpell && fights.Spells.TryGetValue(action.Spell, out var inFight))
            part.CantTell("It was cast in fights. The timer of the event runs in and out of them, so its times are not compared", fights.PacketsOf(action.Spell), CastVerifier.TimesOf(inFight));
        else if (ambient?.Actions.TryGetValue(new AmbientKey(action.Kind, action.Spell), out var seen) == true && DoesOneOf(action, seen))
            VerifySeen(part, scripted, seen);
        else if (isSpell && ambient?.EndlessChannels.FirstOrDefault(c => c.Spell == action.Spell) is { } channel)
            VerifyChannel(part, scripted, channel);
        else if (isSpell && ambient?.Answers.TryGetValue(action.Spell, out var answer) == true)
            part.Differ($"It comes {answer.Reaction.Describe(spells.Named(answer.Reaction.To))} ({answer.Reaction.Count} times): an event of that hit casts it", fights.AllCasts.Of(action.Spell));
        // a spell which only triggers something is not observed as an action of its own
        else if (isSpell && fights.AllCasts.TryGet(action.Spell, out var casts))
            VerifyCastsOnly(part, action.Spell, casts);
        else if (isSpell && comparison.CanBeOfItsTime(action.Spell) && SameNamed(action.Spell) is var (newer, times))
            part.StandsFor(newer, CreatureComparison.OtherOfNewerClient(spells.Named(newer)), times.Packets);
        else if (isSpell && SameNamed(action.Spell) is var (other, instead))
            part.Differ($"Never cast, but {spells.Named(other)} with the same name was, {instead.Count} times by {instead.Units.Count.Creatures()} with pauses of {TimeRange.Of(instead.Intervals)}: probably that one is meant", instead.Packets);
        else if (isSpell && fights.BegunCasts.TryGet(action.Spell, out var begun))
            part.Plausible(CastVerifier.OnlyBegun(begun.Count), begun);
        else if (!isSpell || !part.IsOnlyEffect(action.Spell, action.RepeatMin))
            part.Unseen(scripted.IsRegular ? CombatSpell.Always : 0, ambient?.SeenFor.Count(time => TimerComparison.IsOver(time, action.RepeatMax)) ?? 0, "times it was in sight for long enough");
    }

    /// <summary>With fewer casts it can be anything.</summary>
    private const int EnoughNamesakes = 5;

    /// <summary>What it cast again and again outside of fights and has the name of the spell, but is not in the script.</summary>
    private (uint Spell, AmbientObservation Seen)? SameNamed(uint spell)
    {
        // (without the data of the client all spells have the same name)
        if (ambient == null || spells.SpellCount == 0 || spells.GetName(spell) is not { Length: > 0 } name)
            return null;
        foreach (var (key, seen) in ambient.Actions)
            if (key.Kind == AmbientKind.Spell && key.Spell != spell && seen.Count >= EnoughNamesakes && seen.Intervals.Count > 0 && spells.GetName(key.Spell) == name
                && !script.Casts.Any(c => c.Spell == key.Spell) && !script.Ambient.Exists(a => a.Action.Kind == AmbientKind.Spell && a.Action.Spell == key.Spell))
                return (key.Spell, seen);
        return null;
    }

    private void VerifyChannel(CheckedPart part, ScriptedAmbient scripted, EndlessChannel channel)
    {
        var why = $"{channel.Units.Count} creature(s) keep it up, {channel.Others} others of the entry don't";
        if (scripted.KnowsTarget && scripted.Action.TargetEntry != channel.Target && (channel.Target == null || spells.NeedsTarget(channel.Spell)))
            part.Differ($"{why}. The target was {channel.Target?.ToString() ?? "itself"}", channel.Packets, faults: ScriptFaults.Target);
        else
            part.Confirm(why, channel.Packets);
    }

    private static bool DoesOneOf(AmbientAction action, AmbientObservation seen) => action.Kind switch
    {
        AmbientKind.Spell => true,
        AmbientKind.Emotes => action.Emotes.Any(seen.Emotes.ContainsKey),
        _ => seen.Lines.Keys.Any(line => Says(action, line))
    };

    private static bool Says(AmbientAction action, string line) => action.Line?.Texts.Any(t => SceneText.Same(t, line)) == true;

    private void VerifyCastsOnly(CheckedPart part, uint spell, IReadOnlyList<int> casts)
    {
        var inFights = fights.Fights.SelectMany(f => f.Casts).Where(c => c.Spell == spell).Select(c => c.Packet).ToHashSet();
        if (casts.Where(packet => !inFights.Contains(packet)).ToList() is { Count: > 0 } inPeace)
            part.Plausible($"Cast {inPeace.Count} times, the pauses are not compared", inPeace);
        else if (fights.SpellsBetweenFights.Contains(spell))
            part.Confirm("When a fight is over, or right before one begins without an enemy in sight", casts);
        else if (fights.CommonSpells.Contains(spell))
            part.CantTell("Several creatures cast it in the same moment, again and again: one signal makes all of them cast it", casts);
        else
            part.Differ($"It was cast {casts.Count} times, but only in fights", casts);
    }

    private void VerifySeen(CheckedPart part, ScriptedAmbient scripted, AmbientObservation seen)
    {
        // its other lines and emotes have pauses of their own
        var others = OthersOf(scripted, seen);
        var problems = ProblemsOf(scripted, seen, others == null).ToList();
        var when = new SeenTimes { Count = seen.Count, Repeat = SeenRange.Of(seen.Intervals), RepeatCount = seen.Intervals.Count };
        if (problems.Count > 0)
            part.Differ(string.Join("; ", problems.Select(p => p.Text)), seen.Packets, when, problems.Aggregate(ScriptFaults.None, (all, problem) => all | problem.Fault));
        else if (others == null && scripted.IsRegular && seen.Intervals.Count == 0)
            part.Plausible(NoPauses, seen.Packets, when);
        else if (others == null && scripted.IsRegular && FewPauses(seen.Intervals.Count) is { } few)
            part.Plausible(few, seen.Packets, when);
        else
            part.Confirm(others == null ? null : $"It also {others}, so the pauses are not compared", seen.Packets, when);
    }

    /// <summary>What it does as well and this event does not. The event can have several actions, and choose one of them.</summary>
    /// <returns>null = nothing</returns>
    private string? OthersOf(ScriptedAmbient scripted, AmbientObservation seen)
    {
        var actions = script.Ambient.Where(a => a.Place == scripted.Place && a.Action.Kind == scripted.Action.Kind).Select(a => a.Action).ToList();
        switch (scripted.Action.Kind)
        {
            case AmbientKind.Lines when seen.Lines.Keys.Where(line => !actions.Exists(a => Says(a, line))).ToList() is { Count: > 0 } lines:
                return $"says {string.Join(", ", lines.Take(ShownTexts).Select(line => $"'{line}'"))}{(lines.Count > ShownTexts ? $" and {lines.Count - ShownTexts} more" : "")}";
            case AmbientKind.Emotes when seen.Emotes.Keys.Where(emote => !actions.Exists(a => a.Emotes.Contains(emote))).ToList() is { Count: > 0 } emotes:
                var unknown = emotes.Where(emote => !IsPlayed(emote)).ToList();
                return $"plays the emotes {comparison.Emotes.Of(emotes)}{(unknown.Count > 0 ? $" (nothing in the script plays {string.Join(", ", unknown)})" : "")}";
            default:
                return null;
        }
    }

    private IEnumerable<CastProblem> ProblemsOf(ScriptedAmbient scripted, AmbientObservation seen, bool isAll)
    {
        var action = scripted.Action;
        if (scripted.IsRegular && seen.AfterDeath is { } after)
            yield return new CastProblem(ScriptFaults.Moment, $"It always came {after} after a creature died ({seen.SinceDeath.Count} of {seen.Count} times): something which happens at the death starts it, and no timer");
        else if (scripted.IsRegular && action.Kind == AmbientKind.Spell && ambient!.SpellsOfArrivals.Contains(action.Spell))
            yield return new CastProblem(ScriptFaults.Moment, "It comes soon after the creature comes to a place, and not on its way: scripts of the points of its path cast it, and no timer");
        else if (isAll && WrongPauses(scripted, seen) is { } wrongPauses)
            yield return wrongPauses;
        if (seen.Count >= EnoughOccasions * action.Emotes.Count && action.Emotes.Where(e => !seen.Emotes.ContainsKey(e)).ToList() is { Count: > 0 } never)
            yield return new CastProblem(ScriptFaults.Action, $"It never played {string.Join(", ", never)}");
        if (WrongOrder(scripted) is { } wrongOrder)
            yield return new CastProblem(ScriptFaults.Moment, wrongOrder);
        if (scripted is { AlsoInFights: true, IsRegular: true } && WhyNotInFights(action) is { } onlyInPeace)
            yield return new CastProblem(ScriptFaults.Moment, onlyInPeace);
        if (scripted.KnowsTarget && WrongTarget(action, seen) is { } wrongTarget)
            yield return new CastProblem(ScriptFaults.Target, wrongTarget);
    }

    private static bool DoesTheSame(AmbientAction action, AmbientAction other) => action.Kind == other.Kind &&
        (action.Kind == AmbientKind.Spell ? action.Spell == other.Spell : action is { Kind: AmbientKind.Emotes, Emotes: [var emote] } && other.Emotes is [var otherEmote] && emote == otherEmote);

    /// <summary>From one time to the next one. A list can do the same several times in one round.</summary>
    private TimeRange PausesOf(ScriptedAmbient scripted)
    {
        var (min, max) = (scripted.Action.RepeatMin, scripted.Action.RepeatMax);
        var times = script.Ambient.Where(a => a.Place == scripted.Place && a.AtMs != null && DoesTheSame(a.Action, scripted.Action))
            .Select(a => a.AtMs!.Value).Order().ToList();
        if (times.Count < 2)
            return new TimeRange(min, max);
        var inRound = times[^1] - times[0];
        var pauses = times.Zip(times.Skip(1), (from, to) => to - from).ToList();
        return new TimeRange(Math.Clamp(min - inRound, 0, pauses.Min()), Math.Max(pauses.Max(), max - inRound));
    }

    private CastProblem? WrongPauses(ScriptedAmbient scripted, AmbientObservation seen)
    {
        var action = scripted.Action;
        var timer = PausesOf(scripted);
        var isOnlyOne = script.Ambient.All(a => a.Place == scripted.Place || a.Action.Kind != action.Kind || a.Action.Spell != action.Spell);
        if (!scripted.IsRegular)
            return TimerComparison.TooOftenAgain(seen.Intervals, timer, scripted.Chance) is { } often ? new CastProblem(ScriptFaults.Chance, often)
                : isOnlyOne && TimerComparison.TooEarly(seen.Intervals, timer) is { } early ? new CastProblem(ScriptFaults.FirstTime | ScriptFaults.Repeat, $"The pauses: {early}") : null;
        if (isOnlyOne && TimerComparison.Compare(seen.Intervals, timer) is { } wrong)
            return new CastProblem(ScriptFaults.FirstTime | ScriptFaults.Repeat, $"The pauses: {wrong}");
        if (isOnlyOne && seen.Intervals.Count == 0 && action.Kind != AmbientKind.Lines && seen.SilentAfter.Count > 0 && TimerComparison.IsNeverRepeated(seen.SilentAfter.Max(), timer.Max))
            return new CastProblem(ScriptFaults.Moment, $"No creature did it twice, one was in sight for {seen.SilentAfter.Max().Seconds()} after it: something starts it, and no timer");
        return seen.Stops ? new CastProblem(ScriptFaults.Moment,
            $"After it creatures were in sight for up to {seen.LongestSilence.Seconds()} without it: something starts it, and no timer") : null;
    }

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
        return longEnough < EnoughOccasions ? null
            : $"The timer of the event runs in fights, too, but it never came in the {longEnough} fights which were long enough for it: use the timer outside of combat";
    }

    /// <summary>The pause between two spells of one list.</summary>
    /// <returns>null = nothing is wrong, or no other spell of the list comes always before this one</returns>
    private string? WrongOrder(ScriptedAmbient scripted)
    {
        if (scripted is not { AtMs: { } at, Action: { Kind: AmbientKind.Spell, Spell: var spell } } || !ambient!.Follows.TryGetValue(AmbientKey.Of(spell), out var follow))
            return null;
        var before = script.Ambient.FirstOrDefault(a => a.Place == scripted.Place && a is { AtMs: not null, Action.Kind: AmbientKind.Spell } && a.Action.Spell == follow.First);
        if (before?.AtMs is not { } atBefore || Math.Abs(at - atBefore - follow.DelayMs) <= ListTolerance)
            return null;
        return $"It always came {follow.DelayMs.Seconds()} after {spells.Named(follow.First)} ({follow.Times} times), " +
               $"the list casts it {Math.Abs(at - atBefore).Seconds()} {(at < atBefore ? "before" : "after")} that";
    }

    private string? WrongTarget(AmbientAction action, AmbientObservation seen)
    {
        if (action.Kind != AmbientKind.Spell)
            return null;
        // (whom it hits there only stood in the way)
        if (seen.ThrownYards is { } yards && spells.NeedsPlace(action.Spell))
            return action.TargetEntry == null ? $"The script casts it on itself, but it landed {yards.Min} - {yards.Max} yd away from the creature" : null;
        if (seen.TargetEntries.Count == 0)
            return null;
        var others = $"it was cast on {string.Join(", ", seen.TargetEntries.OrderByDescending(t => t.Value).Take(ShownTexts).Select(t => t.Key))}";
        if (action.TargetEntry is { } target)
            return seen.TargetEntries.ContainsKey(target) ? null : $"The script casts it on {target}, {others}";
        // many spells find their targets on their own
        return seen.MostFrequentTarget != null && spells.NeedsTarget(action.Spell) ? $"The script casts it on itself, {others}" : null;
    }

    // ---- not in the script -------------------------------------------------------------------------

    private void AddMissing(AmbientRecord record)
    {
        foreach (var answer in record.Answers.Values.Concat(record.AnswersToSeveral))
            if (answer.Reaction.Spell is var spell && answer.IsOfScript(spells) && !IsCast(spell) && !script.CastsOfOthers.ContainsKey(spell))
                comparison.AddMissing(new MissingInScript
                {
                    What = $"casts {spells.Named(spell)} {answer.Reaction.Describe(spells.Named(answer.Reaction.To))}", Spell = spell,
                    Seen = new SeenTimes { Count = answer.Seen.Count, First = SeenRange.Of(answer.Reaction.After) }
                }, answer.Seen.Packets);

        foreach (var (spell, other) in script.CastsOfOthers)
            if (!IsCast(spell))
                comparison.AddNote($"{spells.Named(spell)} is not in the script, but {other} casts it");

        foreach (var (answer, script) in record.AnswersOfCore)
            if (!IsCast(answer.Reaction.Spell))
                comparison.AddNote($"Casts {spells.Named(answer.Reaction.Spell)} {answer.Reaction.Describe(spells.Named(script.Spell))}: that spell has the script {script.Script} in the core, probably that one does it");

        if (record.EmotesOfHits is { } emotes && !emotes.Seen.Emotes.Keys.Any(IsPlayed))
            comparison.AddMissing(new MissingInScript
            {
                What = $"{Describe(AmbientKey.Emotes, emotes.Seen)} at once when {spells.Named(emotes.To)} of another creature hits it", Seen = new SeenTimes { Count = emotes.Count }
            }, emotes.Seen.Packets);

        AddMissingEmotes(record);

        foreach (var channel in record.EndlessChannels)
            if (!channel.IsOfMost || IsCast(channel.Spell))
                continue;
            else if (channel.After is { } before)
                comparison.AddNote($"Channels {spells.Named(channel.Spell)} each time right after it cast {spells.Named(before)} (packet {channel.Packets[0]}): one step does both, e.g. at an end of its path, and no timer");
            else if (channel.Target == null)
                comparison.AddNote($"Keeps up the channel {spells.Named(channel.Spell)} on itself outside of fights (packet {channel.Packets[0]}): an aura of its addon (sniff_extract_candidates of the kind addon tells if it is there), and nothing for its script");
            else
                comparison.AddMissing(new MissingInScript
                {
                    What = $"keeps up the channel {spells.Named(channel.Spell)} on {channel.Target} outside of fights", Spell = channel.Spell,
                    Seen = new SeenTimes { Count = channel.Casts + channel.Sights }
                }, channel.Packets);

        var triggered = record.Actions.Keys.Where(a => a.Kind == AmbientKind.Spell).SelectMany(a => spells.TriggeredSpells(a.Spell)).ToHashSet();
        foreach (var (key, seen) in record.Actions)
        {
            var isBuff = record.BuffDurationOf(key, seen, spells) != null;
            var isRepeated = seen.Intervals.Count >= RegularIntervals && !seen.Stops && record.IsOfEntry(key, seen);
            var once = record.OnceAfterSpawn(key, seen, spells);
            if (!isBuff && !isRepeated && once == null || key.Kind == AmbientKind.Lines && record.LinesOfHits != null || IsKnown(key, seen) || triggered.Contains(key.Spell) && key.Kind == AmbientKind.Spell)
                continue;
            if (key.Kind == AmbientKind.Spell && record.Parts.TryGetValue(key.Spell, out var part))
            {
                comparison.AddNote($"{spells.Named(key.Spell)} comes only in the same moment as {spells.Named(part.First)} ({part.Times} of {seen.Count} times), which is cast alone, too: " +
                                   "the event of that one casts both now and then, so it needs no timer of its own");
                continue;
            }
            if (key.Kind == AmbientKind.Spell && !isBuff && once == null && seen.OnlyRenewsItsAura(spells, key.Spell))
            {
                comparison.AddNote($"Casts {spells.Named(key.Spell)} on itself again and again ({seen.Count} times, packet {seen.Packets[0]}), but the aura has no end: the server only renews it. " +
                                   "It belongs to the auras of the creature (creature_template_addon), and no timer casts it");
                continue;
            }
            // (the ones which no script casts are told together)
            if (key.Kind == AmbientKind.Spell && record.SpellsOfArrivals.Contains(key.Spell))
                continue;
            var when = isBuff ? " on itself, a long buff"
                : once is { } after ? $" once, {after} after its spawn"
                : seen.AnswersPlayers ? $" when a spell of a player hits it ({spells.Named(seen.HitsOfPlayers.Keys)})" : " again and again";
            comparison.AddMissing(new MissingInScript
            {
                What = $"outside of fights {Describe(key, seen)}{when}",
                Spell = key.Kind == AmbientKind.Spell ? key.Spell : null,
                Seen = new SeenTimes { Count = seen.Count, First = once is { } first ? SeenRange.Of(first) : null, Repeat = SeenRange.Of(seen.Intervals) },
                IsOfLines = key.Kind == AmbientKind.Lines
            }, seen.Packets);
        }
    }

    /// <summary>In percent of all emotes: a random one of many can be left out.</summary>
    private const int ManyEmotes = 25;

    /// <summary>The script plays only some of the emotes. When it plays none of them, all are missing.</summary>
    private void AddMissingEmotes(AmbientRecord record)
    {
        if (!record.Actions.TryGetValue(AmbientKey.Emotes, out var seen) || seen.IsNoTimerOfEmotes || seen.Intervals.Count < RegularIntervals || !record.IsOfEntry(AmbientKey.Emotes, seen))
            return;
        // (when some creatures play only one of them, that one is for a script of theirs)
        var all = seen.FindOneGesture() is { } gesture ? gesture.EmotesOfOthers : seen.Emotes;
        var missing = all.Where(e => !IsPlayed(e.Key)).OrderByDescending(e => e.Value).ToList();
        var (count, times) = (missing.Sum(e => e.Value), all.Values.Sum());
        if (missing.Count == all.Count || !Amounts.IsAtLeast(count, times, ManyEmotes))
            return;
        comparison.AddMissing(new MissingInScript
        {
            What = $"outside of fights plays the emotes {comparison.Emotes.Of(missing.Select(e => e.Key))}, too: {count} of the {times} emotes", Seen = new SeenTimes { Count = count }
        }, seen.Packets);
    }

    private bool IsCast(uint spell) => script.AllCasts.Contains(spell);

    private bool IsPlayed(uint emote) => script.EmotesElsewhere.Contains(emote) || script.Ambient.Any(a => a.Action.Emotes.Contains(emote)) || script.EmotesOfHits.Any(a => a.Emotes.Contains(emote));

    private string Describe(AmbientKey key, AmbientObservation seen) => key.Kind switch
    {
        AmbientKind.Spell => $"casts {spells.Named(key.Spell)}",
        AmbientKind.Emotes => $"plays the emotes {comparison.Emotes.Of(seen.Emotes.Keys)}",
        _ => $"says {ScriptDescriptions.OneOf(seen.Lines.Keys)}"
    };

    /// <summary>The script does it, maybe in another way, or it is nothing for a script.</summary>
    private bool IsKnown(AmbientKey key, AmbientObservation seen) =>
        script.Ambient.Any(a => a.Action.Kind == key.Kind && a.Action.Spell == key.Spell) || key.Kind switch
        {
            AmbientKind.Lines => seen.IsScene || seen.Lines.Keys.All(script.LinesOfOthers.ContainsKey),
            AmbientKind.Emotes => seen.IsNoTimerOfEmotes || seen.Emotes.Keys.Any(script.EmotesElsewhere.Contains),
            // (an aura of the script can cast it)
            _ => !spells.Exists(key.Spell) || script.AllCasts.Any(aura => spells.CastsAgainAndAgain(aura, key.Spell)) || script.CastsOfOthers.ContainsKey(key.Spell) || script.CastsElsewhere.Contains(key.Spell) || script.Casts.Any(c => c.Spell == key.Spell && c is { How: null, InPhase: null })
        };
}
