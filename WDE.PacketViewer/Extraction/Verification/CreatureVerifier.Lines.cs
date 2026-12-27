using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Extraction.Verification;

/// <content>What it says, and when it runs for help.</content>
public sealed partial class CreatureVerifier
{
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
        if (fights.Lines.FirstOrDefault(l => l.When != CombatCast.Timed && (l.Times == 0 || l.Times * 2 > times) && TextsOf(l).Any(t => IsOneOf(line.Texts, t))) is { } known && !script.Lines.Any(l => l.When == known.When && l.Texts.Any(t => IsOneOf(line.Texts, t))))
            Check(line.Place, what, times >= EnoughOccasions ? VerificationResult.Differs : VerificationResult.CantTell, $"Said {(known.Times > 0 && known.Times < times ? $"{known.Times} of {times}" : times)} times {CombatLine.NameOf(known.When)}, the script says it at another moment");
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
}
