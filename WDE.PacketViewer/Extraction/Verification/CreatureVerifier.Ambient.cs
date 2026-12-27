using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Extraction.Verification;

/// <content>What it does outside of fights.</content>
public sealed partial class CreatureVerifier
{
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
                else if (!scripted.IsRegular && isAll && TooOftenAgain(seen.Intervals, timer, scripted.Chance) is { } often)
                {
                    problems.Add(often);
                    faults |= ScriptFaults.Chance;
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
                Check(scripted.Place, what, VerificationResult.Differs, $"It comes {answer.Reaction.Describe(spells.Named(answer.Reaction.To))} ({answer.Reaction.Count} times): an event of that hit casts it", packets: fights.AllCasts.Of(action.Spell));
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
                    What = $"casts {spells.Named(spell)} {answer.Reaction.Describe(spells.Named(answer.Reaction.To))}", Spell = spell,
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
            ? $"The script waits for {spells.Named(answer.Hit)}, in the sniff it comes {seen.Describe(spells.Named(seen.To))} ({seen.Count} times)"
        : answer.After.Max < seen.After.Min - ListTolerance || answer.After.Min > seen.After.Max + ListTolerance
            ? $"It comes {seen.Describe(spells.Named(seen.To))} ({seen.Count} times), the script casts it {(answer.IsAtOnce ? "at once" : $"after {answer.After}")}" : null;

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
