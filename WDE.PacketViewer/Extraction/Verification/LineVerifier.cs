using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using static WDE.PacketViewer.Extraction.Verification.VerificationLimits;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Compares what the creature says, and when it runs for help.</summary>
internal sealed class LineVerifier(CreatureComparison comparison, CastTimes times)
{
    private const int Always = CombatSpell.Always;
    /// <summary>Percent points.</summary>
    private const int ChanceTolerance = 30;

    private readonly ScriptedCreature script = comparison.Script;
    private readonly CombatRecord fights = comparison.Fights;
    private readonly IDbcSpellService spells = comparison.Spells;

    public void Verify()
    {
        foreach (var line in script.Lines)
            VerifyLine(comparison.Part(line.Place, $"says {ScriptDescriptions.OneOf(line.Texts.Take(ShownTexts))}" + (line.When is { } moment ? $" {CombatLine.NameOf(moment)}" : "")), line);
        AddMissing();
        VerifyFlight();
    }

    private void VerifyLine(CheckedPart part, ScriptedLine line)
    {
        if (TwinOf(line) is { } twin)
            part.Differ($"Event {twin.Place.Index} says it at the same moment, so it would be said twice");
        else if (line.When is { } when && fights.Lines.FirstOrDefault(l => l.When == when && HasOneOf(l, line.Texts)) is { } seen)
            VerifyChance(part, line, seen);
        else if (line.RepeatInFights is { } repeat && fights.Lines.FirstOrDefault(l => l.When == CombatCast.Timed && HasOneOf(l, line.Texts)) is { Timer: { } timer })
            VerifyRepeat(part with { What = $"{part.What} every {repeat} in fights" }, line, repeat, timer.Pauses);
        else if (line.When is { } then && fights.SaidAt.Any(s => s.When == then && IsOneOf(line.Texts, s.Text)))
            part.CantTell("It was said then, but it can be the line of another moment as well");
        else if (line.Hit is { } hit && fights.LinesOfHits is { } answers && answers.Line.Texts.Any(said => IsOneOf(line.Texts, said)))
            VerifyHit(part, hit, answers);
        else if (fights.UnclearLines > 0 && !fights.Said.Keys.Any(said => IsOneOf(line.Texts, said)))
            part.CantTell($"Not heard, but it said {fights.UnclearLines} lines in a language which the player does not understand");
        else if (line.Health is { } health)
            VerifyHealth(part with { What = $"{part.What} {health}" }, line, health);
        else if (fights.Said.Where(s => IsOneOf(line.Texts, s.Key)).Sum(s => s.Value) is > 0 and var count)
            if (line.When is not { } scripted)
                VerifyMoment(part, line, count);
            else if (Math.Max(count, OccasionsOf(scripted)) >= EnoughOccasions)
                part.Differ($"Said {count} times, but at other moments");
            else
                part.CantTell($"Said {count} times at another moment, too few to tell: see sniff_events");
        else if (line.When is { } at)
            part.Unseen(line.Chance, OccasionsOf(at), at switch { CombatCast.Death => "deaths", CombatCast.Spawn => "spawns", _ => "fights" });
        else
            part.CantTell("Not heard, and nothing tells if it had to be");
    }

    /// <returns>the event before it which always says the same at the same moment, null = none</returns>
    private ScriptedLine? TwinOf(ScriptedLine line)
    {
        bool IsAlways(ScriptedLine l) => l.Chance == Always && l is { Place.Part: ScriptPart.Event, Texts.Count: 1 } && !script.LimitedEvents.Contains(l.Place.Index);
        return line.When == null || !IsAlways(line) ? null
            : script.Lines.TakeWhile(l => l != line).FirstOrDefault(l => l.When == line.When && IsAlways(l) && l.Place != line.Place && SceneText.Same(l.Texts[0], line.Texts[0]));
    }

    private void VerifyHit(CheckedPart part, uint hit, HitLines seen)
    {
        if (seen.AllBefore.Contains(hit))
            part.Confirm();
        else if (seen.IsSure)
            part.Differ($"It comes when {spells.Named(seen.To)} hits it, and not {spells.Named(hit)}", seen.Packets);
        else
            part.CantTell($"Said {seen.Count} times, each time after a hit of {spells.Named(seen.To)}, too few to tell");
    }

    private void VerifyChance(CheckedPart part, ScriptedLine line, CombatLine seen)
    {
        var occasions = seen.Occasions > 0 ? seen.Occasions : OccasionsOf(seen.When);
        // the chances of all events with the lines
        var chance = Math.Min(Always, script.Lines.Where(l => l.When == line.When && l.Texts.Any(t => TextsOf(seen).Any(s => SceneText.Same(t, s)))).Sum(l => l.Chance));
        if (occasions >= EnoughOccasions && !seen.CanHaveChance(chance, ChanceTolerance))
            part.Differ($"Said in about {seen.Chance}% of the {occasions} cases, the script says it in {chance}%", faults: ScriptFaults.Chance);
        else
            part.Confirm(Math.Abs(chance - seen.Chance) <= ChanceTolerance ? null
                : $"But it was said in about {seen.Chance}% of the {occasions} cases, the script says it in {chance}%: " +
                    (occasions < EnoughOccasions ? "they are too few to tell the chance" : $"{seen.UnclearTimes} of the lines came when it was killed at once, they can be of the death"));
    }

    private void VerifyRepeat(CheckedPart part, ScriptedLine line, TimeRange timer, IReadOnlyCollection<int> pauses)
    {
        if (line.Chance == Always && times.Compare(pauses, timer) is { } wrong)
            part.Differ(wrong, faults: ScriptFaults.Repeat);
        else
            part.Confirm();
    }

    private void VerifyHealth(CheckedPart part, ScriptedLine line, HealthRange health)
    {
        var seen = fights.Fights.SelectMany(f => f.Lines.Where(l => l.HealthPct != null && IsOneOf(line.Texts, l.Text!)).Select(l => HealthAt(f, l.TimeMs, l.HealthPct!.Value))).ToList();
        if (seen.Count == 0)
            // who dies had less health before, but one hit can take a lot
            part.Unseen(health.Min > 0 ? 0 : line.Chance, fights.Fights.Count(f => f.Health.Any(h => h.Pct > 0 && h.Pct <= health.Max)), "fights in which it lived with so little health");
        else if (seen.Where(h => !IsInside(h)).ToList() is { Count: > 0 } others)
            part.Differ($"Said at {string.Join(", ", others.Take(ShownHealth).Select(h => $"{h:0}"))}% health");
        else if (line.Chance == Always && FightsWithLessHealthBefore(line, health.Max) is { Count: > 0 } silent && silent.Count * 2 > seen.Count)
            part.Differ($"It had {string.Join(", ", silent.Take(ShownHealth).Select(h => $"{h:0.#}"))}% health and went on with the fight without it, it says it at {string.Join(", ", seen.Take(ShownHealth).Select(h => $"{h:0.#}"))}%",
                faults: ScriptFaults.Moment);
        else
            part.Confirm();

        // the one which can have started the event, else the one of the line
        float HealthAt(Fight fight, long timeMs, float atLine) => IsInside(atLine) ? atLine
            : fight.Health.Where(h => h.Pct > 0 && timeMs - h.TimeMs is >= 0 and <= HealedBeforeMs && IsInside(h.Pct)).Select(h => h.Pct).DefaultIfEmpty(atLine).Last();

        bool IsInside(float pct) => pct >= health.Min - HealthTolerance && pct <= health.Max + HealthTolerance;
    }

    /// <summary>The script looks at the health that soon.</summary>
    private const int NoticesHealthMs = 1000;
    /// <summary>The same event can heal the creature first, and a line can come after the cast.</summary>
    private const int HealedBeforeMs = 3000;

    /// <summary>The least health with which it still fought and did not say the line, for each fight in which the event had to come before.</summary>
    private List<float> FightsWithLessHealthBefore(ScriptedLine line, int max)
    {
        var found = new List<float>();
        foreach (var fight in fights.Fights)
        {
            var until = (fight.Lines.Find(l => IsOneOf(line.Texts, l.Text!))?.TimeMs ?? fight.EndMs) - NoticesHealthMs;
            var least = fight.Health.Where(h => h.Pct > 0 && h.TimeMs <= until).Select(h => h.Pct).DefaultIfEmpty(Always).Min();
            if (least < max - HealthTolerance)
                found.Add(least);
        }
        return found;
    }

    /// <summary>The event of the script is none which tells when a line has to come: its spell, or the moment in the sniff can.</summary>
    private void VerifyMoment(CheckedPart part, ScriptedLine line, int count)
    {
        var spellsOfEvent = script.Casts.Where(c => c.Place == line.Place).Select(c => c.Spell).ToHashSet();
        foreach (var spell in spellsOfEvent)
            if (fights.SpellLines.OfSpells[spell].SelectMany(l => l.Texts).Any(t => IsOneOf(line.Texts, t)))
            {
                var casts = fights.PacketsOf(spell).Count();
                part.Confirm(count < casts ? $"Said {count} times with {spells.Named(spell)}, which was cast {casts} times: if it is no accident, it needs an event of its own" : null);
                return;
            }
        if (fights.SpellLines.Before is { } before && spellsOfEvent.Contains(before.Spell) && before.Line.Texts.Any(t => IsOneOf(line.Texts, t)))
        {
            part.Confirm($"It has to come {before.After} after the beginning of the cast of {spells.Named(before.Spell)}");
            return;
        }
        if (spellsOfEvent.Count > 0 && fights.SpellLines.OfSpells.FirstOrDefault(l => l.SelectMany(said => said.Texts).Any(t => IsOneOf(line.Texts, t))) is { } ofOther)
        {
            part.Differ($"It says it when it casts {spells.Named(ofOther.Key)}, and not with {spells.Named(spellsOfEvent)}");
            return;
        }

        var known = fights.Lines.FirstOrDefault(l => l.When != CombatCast.Timed && (l.Times == 0 || l.Times * 2 > count) && HasOneOf(l, line.Texts));
        if (known == null || script.Lines.Any(l => l.When == known.When && l.Texts.Any(t => IsOneOf(line.Texts, t))))
        {
            part.CantTell($"Said {count} times. When it is said is not compared, see sniff_events");
            return;
        }
        var why = $"Said {(known.Times > 0 && known.Times < count ? $"{known.Times} of {count}" : count)} times {CombatLine.NameOf(known.When)}, the script says it at another moment";
        if (count >= EnoughOccasions)
            part.Differ(why);
        else
            part.CantTell(why);
    }

    // ---- not in the script -------------------------------------------------------------------------

    private void AddMissing()
    {
        // (an action takes only some of many random lines)
        foreach (var line in fights.Lines.Where(l => l.Line.Text != null && !(l.When == CombatCast.Timed && TextsOf(l).Any(script.Says))))
            foreach (var text in TextsOf(line).Where(IsMissing))
                comparison.AddMissing(new MissingInScript { What = $"a line {CombatLine.NameOf(line.When)}", Text = text });
        if (fights.LinesOfHits is { } known && known.Line.Texts.Any(script.Says))
            foreach (var text in known.Line.Texts.Where(IsMissing))
                comparison.AddMissing(new MissingInScript { What = $"a line when {spells.Named(known.To)} hits it", Text = text, IsOfLines = true }, known.Packets);
        else if (fights.LinesOfHits is { } answers && answers.Line.Texts.All(IsMissing))
            comparison.AddMissing(new MissingInScript
            {
                What = $"says {ScriptDescriptions.OneOf(answers.Line.Texts)} at once when {spells.Named(answers.To)} hits it", Seen = new SeenTimes { Count = answers.Count }, IsOfLines = true
            }, answers.Packets);
        foreach (var lines in fights.SpellLines.OfSpells)
            foreach (var text in lines.SelectMany(line => line.Texts).Where(IsMissing))
                comparison.AddMissing(new MissingInScript { What = $"a line when it casts {spells.Named(lines.Key)}", Spell = lines.Key, Text = text }, fights.PacketsOf(lines.Key));
    }

    private bool IsMissing(string text) => !script.Says(text) && !IsOfOtherScript(text);

    /// <summary>Then the script of the creature does not lack it.</summary>
    private bool IsOfOtherScript(string text)
    {
        if (!script.LinesOfOthers.TryGetValue(text, out var other))
            return false;
        comparison.AddNote($"'{text}' is not in the script, but {other} says it");
        return true;
    }

    // ---- help --------------------------------------------------------------------------------------

    private void VerifyFlight()
    {
        var seen = fights.Lines.FirstOrDefault(l => l.When == CombatCast.LowHealth);
        foreach (var flight in script.Flights)
        {
            var part = comparison.Part(flight.Place, flight.HealthPct > 0 ? $"runs for help below {flight.HealthPct}% health" : "runs for help");
            if (seen == null)
                part.CantTell("Not seen: newer clients get no message about it, and a creature which is killed fast has no time for it");
            else if (flight.HealthPct == 0)
                part.CantTell($"It ran at {seen.HealthPct}% health, but the event which does it is not one of the health");
            else if (Math.Abs(seen.HealthPct - flight.HealthPct) > 2 * HealthTolerance)
                part.Differ($"It ran at {seen.HealthPct}% health");
            else
                part.Confirm();
        }
        if (seen != null && script.Flights.Count == 0)
            comparison.AddMissing(new MissingInScript { What = $"runs for help below {seen.HealthPct}% health", Text = CombatTalk.FleeText });
    }

    // ---- texts -------------------------------------------------------------------------------------

    private static IEnumerable<string> TextsOf(CombatLine line) => line.Line.Texts;

    private static bool HasOneOf(CombatLine line, IReadOnlyList<string> texts) => TextsOf(line).Any(t => IsOneOf(texts, t));

    private static bool IsOneOf(IReadOnlyList<string> texts, string sniffed) => texts.Any(t => SceneText.Same(t, sniffed));

    private int OccasionsOf(CombatCast when) => when switch { CombatCast.Death => fights.Deaths, CombatCast.Spawn => fights.Spawns, _ => fights.Fights.Count };
}
